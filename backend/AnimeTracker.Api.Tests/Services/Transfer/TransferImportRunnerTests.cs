using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Artwork;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.IdMapping;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Services.Transfer;
using AnimeTracker.Api.Tests.Services.Search;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static AnimeTracker.Api.Tests.Services.Tmdb.FakeTmdbClient;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;

namespace AnimeTracker.Api.Tests.Services.Transfer;

// TransferImportRunner (device-transfer design.md D4-D13, tasks.md 8.1-8.6):
// prepare (fetch unseen anime, resolve series, pre-check pictures) then apply
// (one transaction, the merge rules). Runs on the in-memory provider with
// TransactionIgnoredWarning suppressed, with fakes for the metadata, series
// and picture-refresh services — same pattern as ExportServiceTests.
public class TransferImportRunnerTests
{
    private static AnimeTrackerDbContext CreateDb(string dbName) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    // Apply opens its own DI scope against the same in-memory database
    // (design.md D11), so its DbContext, IArtworkSelectionService and
    // ITopAnimeSelectionRepository are all resolved fresh rather than reused
    // from prepare's.
    private static IServiceScopeFactory CreateScopeFactory(string dbName, IInterceptor? applyInterceptor = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<AnimeTrackerDbContext>(o =>
        {
            o.UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            if (applyInterceptor is not null)
                o.AddInterceptors(applyInterceptor);
        });
        services.AddScoped<IArtworkSelectionService, ArtworkSelectionService>();
        services.AddScoped<ITopAnimeSelectionRepository, TopAnimeSelectionRepository>();
        services.AddSingleton<IAnimeSearchIndex>(new FakeAnimeSearchIndex());
        // What ArtworkSelectionService needs to check a TMDB choice: the real
        // TMDB artwork service over the same database, with a fake client.
        services.AddSingleton<ITmdbClient>(new FakeTmdbClient());
        services.AddSingleton<TmdbRequestPacer>();
        services.AddSingleton<RefreshGate>();
        services.AddSingleton(Options.Create(new TmdbOptions()));
        services.AddSingleton<ICustomIdMappings>(new FakeCustomIdMappings());
        services.AddScoped<IAnimeIdMappingResolver, AnimeIdMappingResolver>();
        services.AddScoped<ITmdbArtworkService, TmdbArtworkService>();
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    // One TMDB service serves both the runner's own picture checks and its
    // refreshes, as the scope's single instance does in production. Left
    // unset it has no key, so it never fetches, whatever the file asks for.
    private static TransferImportRunner CreateRunner(
        AnimeTrackerDbContext db, string dbName,
        FakeMetadataRefreshService metadata, FakeSeriesService series, FakePictureRefreshService pictures,
        ITmdbArtworkService? tmdb = null, IInterceptor? applyInterceptor = null)
    {
        tmdb ??= new TmdbArtworkService(
            db, new FakeTmdbClient(), new TmdbRequestPacer(), new RefreshGate(), Options.Create(new TmdbOptions()), TestIdMappings.Resolver(db));
        return new(db, CreateScopeFactory(dbName, applyInterceptor), metadata, series,
            new ArtworkSelectionService(db, new FakeAnimeSearchIndex(), tmdb),
            pictures, tmdb, new TopAnimeSelectionRepository(db), new RefreshGate());
    }

    private static TransferImportProgressTracker NewProgress() => new();

    private static TransferFile File(
        TransferRanking? ranking = null,
        List<TransferAnimePicture>? animePictures = null,
        List<TransferSeries>? series = null,
        List<TransferActivity>? activity = null,
        List<Guid>? deletedActivity = null) =>
        new(
            FormatVersion: 1,
            Device: new TransferDevice(Guid.NewGuid(), "Other Device"),
            ExportedAt: DateTimeOffset.UtcNow,
            Ranking: ranking ?? new TransferRanking([], null),
            AnimePictures: animePictures ?? [],
            Series: series ?? [],
            Activity: activity ?? [])
        {
            DeletedActivity = deletedActivity ?? [],
        };

    // --- Fakes (tasks.md 8's own instruction: fakes for metadata, series, picture-refresh) ---

    private sealed class FakeMetadataRefreshService(AnimeTrackerDbContext db) : IMetadataRefreshService
    {
        public HashSet<int> NotFoundIds { get; } = [];
        public HashSet<int> FailingIds { get; } = [];
        public List<int> Calls { get; } = [];

        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) => throw new NotImplementedException();

        public async Task RefreshOneAsync(int animeId, CancellationToken ct = default)
        {
            Calls.Add(animeId);
            if (NotFoundIds.Contains(animeId)) throw new AnimeMetadataNotFoundException(animeId);
            if (FailingIds.Contains(animeId)) throw new HttpRequestException("MyAnimeList unavailable");

            if (!await db.AnimeMetadata.AnyAsync(a => a.Id == animeId, ct))
            {
                db.AnimeMetadata.Add(new AnimeMetadata { Id = animeId, Title = $"Anime {animeId}" });
                await db.SaveChangesAsync(ct);
            }
        }
    }

    private sealed class FakeSeriesService(AnimeTrackerDbContext db) : ISeriesService
    {
        public Task<SetupBuildOutcome> BuildForSetupAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public HashSet<int> Unbuildable { get; } = []; // GetSeriesAsync throws SeriesNotFoundException
        public HashSet<int> BuildFails { get; } = []; // GetSeriesAsync throws a different exception
        public Dictionary<int, Action> BuildActions { get; } = []; // what a successful build stores
        public List<int> BuildCalls { get; } = [];

        public Task<int?> FindSeriesIdAsync(int animeId, CancellationToken ct = default) =>
            db.SeriesMembers.AsNoTracking()
                .Where(m => m.AnimeId == animeId && m.IsPrimary)
                .Select(m => (int?)m.SeriesId)
                .FirstOrDefaultAsync(ct);

        public async Task<SeriesDto> GetSeriesAsync(int animeId, CancellationToken ct = default)
        {
            BuildCalls.Add(animeId);
            if (Unbuildable.Contains(animeId)) throw new SeriesNotFoundException(animeId);
            if (BuildFails.Contains(animeId)) throw new InvalidOperationException("The series could not be built.");
            if (BuildActions.TryGetValue(animeId, out var build))
            {
                build();
                await db.SaveChangesAsync(ct);
            }
            return null!; // never read by the runner
        }

        public Task<SeriesDto> RebuildSeriesAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakePictureRefreshService(AnimeTrackerDbContext db) : IPictureRefreshService
    {
        public List<(int AnimeId, bool EvenIfFetched)> Calls { get; } = [];

        // Simulates MyAnimeList having (or not having) added the picture by
        // the time of the refresh: the option set a refresh installs for a
        // given anime.
        public Dictionary<int, List<string>> PicturesToInstallOnRefresh { get; } = [];

        public async Task<bool> RefreshOneAsync(int animeId, bool evenIfFetched = false, CancellationToken ct = default)
        {
            Calls.Add((animeId, evenIfFetched));
            var anime = await db.AnimeMetadata.FirstOrDefaultAsync(a => a.Id == animeId, ct);
            if (anime is null) return false;

            if (PicturesToInstallOnRefresh.TryGetValue(animeId, out var urls))
                anime.PictureUrls = urls;
            anime.PicturesSyncedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }

        public Task<int> RefreshSeriesMainLineAsync(int seriesId, int budget, CancellationToken ct = default) => throw new NotImplementedException();
    }

    // --- 8.1: Log ---

    [Fact]
    public async Task NewRecordsAreStoredAndPresentOnesSkipped()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var existing = new ActivityLog { EventId = Guid.NewGuid(), AnimeId = 1, Timestamp = DateTimeOffset.UtcNow.AddDays(-5), ChangeType = ActivityChangeType.Added };
        db.ActivityLogs.Add(existing);
        await db.SaveChangesAsync();
        var newId = Guid.NewGuid();
        var file = File(activity:
        [
            new TransferActivity(existing.EventId, existing.Timestamp, 1, "Added", null, null),
            new TransferActivity(newId, DateTimeOffset.UtcNow, 1, "EpisodeIncremented", null, 3),
        ]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var logs = await db.ActivityLogs.AsNoTracking().ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Contains(logs, l => l.EventId == newId && l.ChangeType == ActivityChangeType.EpisodeIncremented && l.PreviousEpisodesWatched == 3);
    }

    [Fact]
    public async Task ADuplicateWithinTheFileIsSkipped()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        var id = Guid.NewGuid();
        var file = File(activity:
        [
            new TransferActivity(id, DateTimeOffset.UtcNow, 1, "Added", null, null),
            new TransferActivity(id, DateTimeOffset.UtcNow.AddMinutes(1), 1, "EpisodeIncremented", null, 1),
        ]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var log = Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
        Assert.Equal(ActivityChangeType.Added, log.ChangeType); // first occurrence only
    }

    [Fact]
    public async Task NothingIsReTimed()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var storedTime = DateTimeOffset.UtcNow.AddDays(-3);
        var existing = new ActivityLog { EventId = Guid.NewGuid(), AnimeId = 1, Timestamp = storedTime, ChangeType = ActivityChangeType.Added };
        db.ActivityLogs.Add(existing);
        await db.SaveChangesAsync();
        var file = File(activity: [new TransferActivity(existing.EventId, DateTimeOffset.UtcNow, 1, "Added", null, null)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var log = Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
        Assert.Equal(storedTime, log.Timestamp);
    }

    [Fact]
    public async Task ACompletionThenAScoreComposeIntoOneRow()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        var t = DateTimeOffset.UtcNow;
        var file = File(activity:
        [
            new TransferActivity(Guid.NewGuid(), t, 1, "Completed", null, null),
            new TransferActivity(Guid.NewGuid(), t, 1, "ScoreChanged", "Score 9", null),
        ]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var logs = await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.Equal(2, logs.Count);
        var mostRecentFirst = logs.OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id).ToList();
        var merges = ActivityFeedComposer.FindCompletionScoreMerges(mostRecentFirst);
        var completion = logs.Single(l => l.ChangeType == ActivityChangeType.Completed);
        var merge = Assert.Single(merges);
        Assert.Equal(completion.Id, merge.Key);
        Assert.Equal(9, merge.Value.Score);
    }

    [Fact]
    public async Task AnUnknownChangeTypeIsReportedAndTheRestIsStored()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        var t = DateTimeOffset.UtcNow;
        var file = File(activity:
        [
            new TransferActivity(Guid.NewGuid(), t, 1, "SomeFutureChangeType", null, null),
            new TransferActivity(Guid.NewGuid(), t, 1, "Added", null, null),
        ]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
        var failure = Assert.Single(report.Failures);
        Assert.Equal(TransferImportFailureSubject.Anime, failure.Subject);
        Assert.Equal(1, failure.Id);
        Assert.Contains("edit history", failure.What);
        Assert.Contains("1 record", failure.What);
        Assert.Equal(TransferImportFailureKind.EditHistory, failure.Kind);
    }

    [Fact]
    public async Task ARemovalRecordLeavesTheListEntryInPlace()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(activity: [new TransferActivity(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, "Removed", null, null)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.NotNull(await db.UserAnimeEntries.AsNoTracking().FirstOrDefaultAsync(e => e.AnimeId == 1));
        Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
    }

    // --- 8.2: Choices ---

    [Fact]
    public async Task ANewerChoiceWinsCarryingTheFilesTime()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var oldTime = DateTimeOffset.UtcNow.AddDays(-2);
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg",
            PictureUrl = "https://mal/old.jpg", SelectedPictureUrl = "https://mal/old.jpg", SelectedPictureModifiedAt = oldTime,
            PictureUrls = ["https://mal/old.jpg", "https://mal/new.jpg"],
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var newTime = oldTime.AddDays(1);
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/new.jpg", newTime)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/new.jpg", anime.SelectedPictureUrl);
        Assert.Equal(newTime, anime.SelectedPictureModifiedAt);
    }

    [Fact]
    public async Task AnOlderChoiceLoses()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var storedTime = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg",
            SelectedPictureUrl = "https://mal/current.jpg", SelectedPictureModifiedAt = storedTime,
            PictureUrls = ["https://mal/current.jpg", "https://mal/older.jpg"],
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/older.jpg", storedTime.AddDays(-1))]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/current.jpg", anime.SelectedPictureUrl);
        Assert.Equal(storedTime, anime.SelectedPictureModifiedAt);
    }

    [Fact]
    public async Task AnEqualTimeChangesNothing()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var storedTime = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg",
            SelectedPictureUrl = "https://mal/current.jpg", SelectedPictureModifiedAt = storedTime,
            PictureUrls = ["https://mal/current.jpg", "https://mal/other.jpg"],
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/other.jpg", storedTime)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/current.jpg", anime.SelectedPictureUrl);
    }

    [Fact]
    public async Task ANewerClearWins()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var oldTime = DateTimeOffset.UtcNow.AddDays(-2);
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg",
            PictureUrl = "https://mal/chosen.jpg", SelectedPictureUrl = "https://mal/chosen.jpg", SelectedPictureModifiedAt = oldTime,
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var newTime = oldTime.AddDays(1);
        var file = File(animePictures: [new TransferAnimePicture(1, null, newTime)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Null(anime.SelectedPictureUrl);
        Assert.Equal(newTime, anime.SelectedPictureModifiedAt);
        Assert.Equal("https://mal/main.jpg", anime.PictureUrl);
    }

    [Fact]
    public async Task WithNoTimeStoredTheFilesChoiceIsStored()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrls = ["https://mal/main.jpg", "https://mal/alt.jpg"] });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var fileTime = DateTimeOffset.UtcNow.AddDays(-10);
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/alt.jpg", fileTime)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/alt.jpg", anime.SelectedPictureUrl);
        Assert.Equal(fileTime, anime.SelectedPictureModifiedAt);
    }

    [Fact]
    public async Task ASeriesTitleAndPictureAreDecidedIndependently()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var localTitleTime = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Local Title", MalPictureUrl = "https://mal/main.jpg" });
        db.Series.Add(new AnimeTracker.Api.Models.Series
        {
            Id = 1, BuiltAt = DateTimeOffset.UtcNow, SelectedTitle = "Local Title", SelectedTitleModifiedAt = localTitleTime,
        });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        await db.SaveChangesAsync();
        var file = File(series:
        [
            new TransferSeries(1,
                Title: new TransferSeriesChoice("File Title", localTitleTime.AddDays(-1)), // older: loses
                Picture: new TransferSeriesChoice("https://mal/main.jpg", localTitleTime.AddDays(1))), // newer, no stored time: wins
        ]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal("Local Title", series.SelectedTitle);
        Assert.Equal("https://mal/main.jpg", series.SelectedPictureUrl);
    }

    [Fact]
    public async Task AnAbsentBlockIsLeftAlone()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var titleTime = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Local Title" });
        db.Series.Add(new AnimeTracker.Api.Models.Series { Id = 1, BuiltAt = DateTimeOffset.UtcNow, SelectedTitle = "Local Title", SelectedTitleModifiedAt = titleTime });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        await db.SaveChangesAsync();
        var file = File(series: [new TransferSeries(1, Picture: new TransferSeriesChoice(null, DateTimeOffset.UtcNow))]); // no Title block

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal("Local Title", series.SelectedTitle);
        Assert.Equal(titleTime, series.SelectedTitleModifiedAt);
    }

    [Fact]
    public async Task AMovedRootResolvesThroughMembership()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 90, Title = "Root Anime" });
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 100, Title = "New Title" });
        db.Series.Add(new AnimeTracker.Api.Models.Series { Id = 90, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 90, AnimeId = 90, IsMainLine = true, IsPrimary = true, Order = 0 });
        // Anime 100 was the old root; it moved, but still primarily belongs to series 90.
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 90, AnimeId = 100, IsMainLine = true, IsPrimary = true, Order = 1 });
        await db.SaveChangesAsync();
        var file = File(series: [new TransferSeries(100, Title: new TransferSeriesChoice("New Title", DateTimeOffset.UtcNow))]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 90);
        Assert.Equal("New Title", series.SelectedTitle);
    }

    [Fact]
    public async Task TwoFileEntriesOnOneSeriesTheNewestWins()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Title A" });
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 2, Title = "Title B" });
        db.Series.Add(new AnimeTracker.Api.Models.Series { Id = 1, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 2, IsMainLine = true, IsPrimary = false, Order = 1 });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        var t2 = t1.AddDays(1);
        var file = File(series:
        [
            new TransferSeries(1, Title: new TransferSeriesChoice("Title A", t1)),
            new TransferSeries(1, Title: new TransferSeriesChoice("Title B", t2)),
        ]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal("Title B", series.SelectedTitle);
        Assert.Equal(t2, series.SelectedTitleModifiedAt);
    }

    // --- 8.3: Checks and the retry ---

    [Fact]
    public async Task ANeverFetchedSetIsAcceptedAfterItsRefresh()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrl = "https://mal/main.jpg" });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var pictures = new FakePictureRefreshService(db);
        pictures.PicturesToInstallOnRefresh[1] = ["https://mal/new.jpg"];
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/new.jpg", DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Contains((1, true), pictures.Calls);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/new.jpg", anime.SelectedPictureUrl);
    }

    [Fact]
    public async Task ASetFetchedBeforeIsFetchedAgain()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrl = "https://mal/main.jpg",
            PicturesSyncedAt = DateTimeOffset.UtcNow.AddDays(-30), PictureUrls = ["https://mal/old.jpg"],
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var pictures = new FakePictureRefreshService(db);
        pictures.PicturesToInstallOnRefresh[1] = ["https://mal/old.jpg", "https://mal/new.jpg"];
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/new.jpg", DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Contains((1, true), pictures.Calls); // evenIfFetched: true, despite PicturesSyncedAt already set
    }

    [Fact]
    public async Task AChoiceStillRefusedIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrl = "https://mal/main.jpg" });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/never-exists.jpg", DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal("chosen picture", failure.What);
        Assert.Equal(TransferImportFailureKind.ChosenPicture, failure.Kind);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Null(anime.SelectedPictureUrl);
    }

    [Fact]
    public async Task AnAnimeNotInMyListIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrls = ["https://mal/alt.jpg"] });
        await db.SaveChangesAsync(); // no UserAnimeEntry
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/alt.jpg", DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal("chosen picture", failure.What);
        Assert.Equal(TransferImportFailureKind.ChosenPicture, failure.Kind);
        Assert.Contains("not in my list", failure.Reason);
    }

    [Fact]
    public async Task ATitleThatIsNotATrimIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Series Title" });
        db.Series.Add(new AnimeTracker.Api.Models.Series { Id = 1, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        await db.SaveChangesAsync();
        var file = File(series: [new TransferSeries(1, Title: new TransferSeriesChoice("Invented Title", DateTimeOffset.UtcNow))]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal(TransferImportFailureSubject.Series, failure.Subject);
        Assert.Equal("series title", failure.What);
        Assert.Equal(TransferImportFailureKind.SeriesTitle, failure.Kind);
        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Null(series.SelectedTitle);
    }

    [Fact]
    public async Task AClearPassesWithNoCheck()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var oldTime = DateTimeOffset.UtcNow.AddDays(-1);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", SelectedPictureUrl = "https://mal/chosen.jpg", SelectedPictureModifiedAt = oldTime, MalPictureUrl = "https://mal/main.jpg" });
        await db.SaveChangesAsync(); // no UserAnimeEntry: not in my list
        var newTime = oldTime.AddDays(1);
        var file = File(animePictures: [new TransferAnimePicture(1, null, newTime)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Null(anime.SelectedPictureUrl);
        Assert.Equal(newTime, anime.SelectedPictureModifiedAt);
    }

    // --- design.md D14: a refused TMDB choice is refreshed from TMDB, not MyAnimeList ---

    [Fact]
    public async Task ATmdbChoiceIsAcceptedOnceItsSetsAreFetchedAndNoMalRequestIsMade()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, tvId: 1429, season: 3);
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Season(1429, 3), [Image("/s3.jpg", "ja")]);
        var pictures = new FakePictureRefreshService(db);
        var chosen = TmdbImageUrl.Original("/s3.jpg");
        var file = File(animePictures: [new TransferAnimePicture(1, chosen, DateTimeOffset.UtcNow)]);
        var progress = NewProgress();

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures, ArtworkService(db, client))
            .RunAsync(file, progress, CancellationToken.None);

        Assert.Empty(report.Failures);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal(chosen, anime.SelectedPictureUrl);
        Assert.Equal([TmdbSetKey.Tv(1429), TmdbSetKey.Season(1429, 3)], client.Calls);
        Assert.Empty(pictures.Calls); // a TMDB choice is never a reason to ask MyAnimeList
        Assert.Equal((1, 1), (progress.Snapshot.Done, progress.Snapshot.Total)); // the one refresh, counted and finished
    }

    [Fact]
    public async Task ATmdbSetFetchedYesterdayIsFetchedAgainBecauseTheRefreshIsForced()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, tvId: 1429, season: 3);
        db.TmdbTvImageSets.Add(TvSet(1429, Fresh, Poster("/tv.jpg", "ja")));
        db.TmdbSeasonImageSets.Add(SeasonSet(1429, 3, Fresh, Poster("/s3-old.jpg", "ja")));
        await db.SaveChangesAsync();
        // TMDB has added a poster since this device last fetched the season.
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Season(1429, 3), [Image("/s3-old.jpg", "ja"), Image("/s3-new.jpg", "ja")]);
        var chosen = TmdbImageUrl.Original("/s3-new.jpg");
        var file = File(animePictures: [new TransferAnimePicture(1, chosen, DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db), ArtworkService(db, client))
            .RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Contains(TmdbSetKey.Season(1429, 3), client.Calls); // not due for 29 more days, fetched all the same
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal(chosen, anime.SelectedPictureUrl);
    }

    [Fact]
    public async Task ATmdbChoiceWithNoKeyIsReportedAndNotStored()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, tvId: 1429, season: 3);
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Season(1429, 3), [Image("/s3.jpg", "ja")]); // would answer, if asked
        var pictures = new FakePictureRefreshService(db);
        var file = File(animePictures: [new TransferAnimePicture(1, TmdbImageUrl.Original("/s3.jpg"), DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures, ArtworkService(db, client, apiKey: ""))
            .RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal("chosen picture", failure.What);
        Assert.Equal(TransferImportFailureKind.ChosenPicture, failure.Kind);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Null(anime.SelectedPictureUrl);
        Assert.Empty(client.Calls);
        Assert.Empty(pictures.Calls);
    }

    [Fact]
    public async Task AMalChoiceIsStillRefreshedFromMalAndTmdbIsNeverAsked()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, tvId: 1429, season: 3).MalPictureUrl = "https://mal/main.jpg";
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient(); // a key is configured, so TMDB would be asked if the route were wrong
        var pictures = new FakePictureRefreshService(db);
        pictures.PicturesToInstallOnRefresh[1] = ["https://mal/new.jpg"];
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/new.jpg", DateTimeOffset.UtcNow)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures, ArtworkService(db, client))
            .RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Contains((1, true), pictures.Calls);
        Assert.Empty(client.Calls);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal("https://mal/new.jpg", anime.SelectedPictureUrl);
    }

    [Fact]
    public async Task ATmdbSeriesChoiceIsAcceptedOnceTheWholeFranchiseIsFetched()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, tvId: 1429, season: 1);
        AddAnime(db, 2, tvId: 1429, season: 2);
        AddAnime(db, 3, movieIds: [635302]); // a film among the extras
        AddSeries(db, 1, [1, 2], (3, null, 0));
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Movie(635302), [Image("/film.jpg", "ja")]);
        var pictures = new FakePictureRefreshService(db);
        var chosen = TmdbImageUrl.Original("/film.jpg");
        var file = File(series: [new TransferSeries(1, Picture: new TransferSeriesChoice(chosen, DateTimeOffset.UtcNow))]);
        var progress = NewProgress();

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures, ArtworkService(db, client))
            .RunAsync(file, progress, CancellationToken.None);

        Assert.Empty(report.Failures);
        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal(chosen, series.SelectedPictureUrl);
        Assert.Equal(
            [TmdbSetKey.Tv(1429), TmdbSetKey.Season(1429, 1), TmdbSetKey.Season(1429, 2), TmdbSetKey.Movie(635302)],
            client.Calls);
        Assert.Empty(pictures.Calls); // no main-line member is asked for its MyAnimeList set
        Assert.Equal((2, 2), (progress.Snapshot.Done, progress.Snapshot.Total)); // resolving the series, then the one refresh
    }

    [Fact]
    public async Task AnImportFetchesEverySetOfTheFranchiseNotJustTheSeriesPagesBudget()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        // 25 main-line members with a film of their own each: 25 sets, five more
        // than a series page fetches in one visit.
        var members = Enumerable.Range(1, 25).ToArray();
        foreach (var id in members)
            AddAnime(db, id, movieIds: [1000 + id]);
        AddSeries(db, 1, members);
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Movie(1025), [Image("/last.jpg", "ja")]); // the 25th set
        var chosen = TmdbImageUrl.Original("/last.jpg");
        var file = File(series: [new TransferSeries(1, Picture: new TransferSeriesChoice(chosen, DateTimeOffset.UtcNow))]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db), ArtworkService(db, client))
            .RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Equal(25, client.Calls.Count);
        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal(chosen, series.SelectedPictureUrl);
    }

    [Fact]
    public async Task ATmdbSeriesChoiceWithNoKeyIsReportedAndNotStored()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        AddAnime(db, 1, movieIds: [635302]);
        AddSeries(db, 1, [1]);
        await db.SaveChangesAsync();
        var client = new FakeTmdbClient().Serve(TmdbSetKey.Movie(635302), [Image("/film.jpg", "ja")]);
        var pictures = new FakePictureRefreshService(db);
        var file = File(series: [new TransferSeries(1, Picture: new TransferSeriesChoice(TmdbImageUrl.Original("/film.jpg"), DateTimeOffset.UtcNow))]);

        var report = await CreateRunner(db, dbName, new(db), new(db), pictures, ArtworkService(db, client, apiKey: ""))
            .RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal(TransferImportFailureSubject.Series, failure.Subject);
        Assert.Equal("series picture", failure.What);
        Assert.Equal(TransferImportFailureKind.SeriesPicture, failure.Kind);
        var series = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Null(series.SelectedPictureUrl);
        Assert.Empty(client.Calls);
        Assert.Empty(pictures.Calls);
    }

    // --- 8.4: Ranking ---

    [Fact]
    public async Task ANewerRankingReplacesThisOneAndDropsTheMissingAnime()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.AddRange(new AnimeMetadata { Id = 1, Title = "A" }, new AnimeMetadata { Id = 2, Title = "B" }, new AnimeMetadata { Id = 3, Title = "C" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow.AddDays(-1);
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1, 2, 3], t1);
        var t2 = t1.AddDays(1);
        var file = File(ranking: new TransferRanking([3, 4, 1], t2)); // anime 4 is unseen and fetchable

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var order = await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync();
        Assert.Equal([3, 4, 1], order);
        Assert.Equal(t2, await new TopAnimeSelectionRepository(db).GetModifiedAtAsync());
        Assert.Equal([4], report.RankingAdded.Select(a => a.AnimeId));
        Assert.Equal([2], report.RankingRemoved.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task AnOlderRankingIsLeftAlone()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "A" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1], t1);
        var file = File(ranking: new TransferRanking([1], t1.AddDays(-1)));

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal(t1, await new TopAnimeSelectionRepository(db).GetModifiedAtAsync());
    }

    [Fact]
    public async Task ANullRankingTimeLeavesTheRankingUnchanged()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "A" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1], t1);
        var file = File(ranking: new TransferRanking([2, 3], null));

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([1], await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync());
    }

    [Fact]
    public async Task AnEmptiedNewerRankingEmptiesThisOneAndCarriesItsTime()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "A" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1], t1);
        var t2 = t1.AddDays(1);
        var file = File(ranking: new TransferRanking([], t2));

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync());
        Assert.Equal(t2, await new TopAnimeSelectionRepository(db).GetModifiedAtAsync());
    }

    [Fact]
    public async Task AnUnfetchableAnimeLeavesTheRankingAloneAndIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "A" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1], t1);
        var metadata = new FakeMetadataRefreshService(db);
        metadata.NotFoundIds.Add(999);
        var file = File(ranking: new TransferRanking([1, 999], t1.AddDays(1)));

        var report = await CreateRunner(db, dbName, metadata, new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([1], await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync());
        Assert.Equal(t1, await new TopAnimeSelectionRepository(db).GetModifiedAtAsync());
        var failure = Assert.Single(report.Failures, f => f.What == "ranking");
        Assert.Equal(TransferImportFailureKind.Ranking, failure.Kind);
        Assert.Equal(999, failure.Id);
    }

    [Fact]
    public async Task APureReorderListsNothing()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.AddRange(new AnimeMetadata { Id = 1, Title = "A" }, new AnimeMetadata { Id = 2, Title = "B" });
        await db.SaveChangesAsync();
        var t1 = DateTimeOffset.UtcNow;
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1, 2], t1);
        var file = File(ranking: new TransferRanking([2, 1], t1.AddDays(1)));

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.RankingAdded);
        Assert.Empty(report.RankingRemoved);
        Assert.Equal([2, 1], await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync());
    }

    // --- 8.5: Fetching ---

    [Fact]
    public async Task AnUnseenAnimeIsFetchedAndListed()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var file = File(activity: [new TransferActivity(Guid.NewGuid(), DateTimeOffset.UtcNow, 555, "Added", null, null)]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Contains(report.Fetched, a => a.AnimeId == 555);
        Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A404IsReportedAndThatAnimesRecordsAreSkipped()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var metadata = new FakeMetadataRefreshService(db);
        metadata.NotFoundIds.Add(555);
        var file = File(activity: [new TransferActivity(Guid.NewGuid(), DateTimeOffset.UtcNow, 555, "Added", null, null)]);

        var report = await CreateRunner(db, dbName, metadata, new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(await db.ActivityLogs.AsNoTracking().ToListAsync());
        var failure = Assert.Single(report.Failures);
        Assert.Contains("edit history", failure.What);
        Assert.Equal(TransferImportFailureKind.EditHistory, failure.Kind);
        Assert.Contains("MyAnimeList has no anime", failure.Reason);
    }

    [Fact]
    public async Task AnUnbuiltSeriesIsBuilt()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T" });
        await db.SaveChangesAsync();
        var series = new FakeSeriesService(db);
        series.BuildActions[1] = () =>
        {
            db.Series.Add(new AnimeTracker.Api.Models.Series { Id = 1, BuiltAt = DateTimeOffset.UtcNow });
            db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        };
        var file = File(series: [new TransferSeries(1, Title: new TransferSeriesChoice("T", DateTimeOffset.UtcNow))]);

        await CreateRunner(db, dbName, new(db), series, new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Contains(1, series.BuildCalls);
        Assert.NotNull(await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1));
    }

    [Fact]
    public async Task AnUnbuildableSeriesIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T" });
        await db.SaveChangesAsync();
        var series = new FakeSeriesService(db);
        series.Unbuildable.Add(1);
        var file = File(series: [new TransferSeries(1, Title: new TransferSeriesChoice("T", DateTimeOffset.UtcNow))]);

        var report = await CreateRunner(db, dbName, new(db), series, new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var failure = Assert.Single(report.Failures);
        Assert.Equal(TransferImportFailureSubject.Series, failure.Subject);
        Assert.Equal(TransferImportFailureKind.SeriesTitle, failure.Kind);
        Assert.Contains("not part of a series", failure.Reason);
    }

    // --- 8.6: Re-importing and side effects ---

    [Fact]
    public async Task ReImportingTheSameFileChangesNothingAndReportsNothing()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrls = ["https://mal/main.jpg", "https://mal/alt.jpg"] });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/alt.jpg", DateTimeOffset.UtcNow.AddDays(-1))]);
        var runner = CreateRunner(db, dbName, new(db), new(db), new(db));
        await runner.RunAsync(file, NewProgress(), CancellationToken.None);
        var stampAfterFirstRun = (await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1)).SelectedPictureModifiedAt;

        var report = await runner.RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(report.Failures);
        Assert.Empty(report.Fetched);
        Assert.Empty(report.RankingAdded);
        Assert.Empty(report.RankingRemoved);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == 1);
        Assert.Equal(stampAfterFirstRun, anime.SelectedPictureModifiedAt);
    }

    [Fact]
    public async Task NoListEntryIsWrittenAndNoPendingSyncIsSet()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T" });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Watching, EpisodesWatched = 0, PendingSync = false });
        await db.SaveChangesAsync();
        var file = File(activity: [new TransferActivity(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, "EpisodeIncremented", null, 0)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var entry = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(0, entry.EpisodesWatched);
        Assert.False(entry.PendingSync);
    }

    [Fact]
    public async Task TheImportRecordsNoActivityOfItsOwn()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "T", MalPictureUrl = "https://mal/main.jpg", PictureUrls = ["https://mal/main.jpg", "https://mal/alt.jpg"] });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var file = File(animePictures: [new TransferAnimePicture(1, "https://mal/alt.jpg", DateTimeOffset.UtcNow)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(await db.ActivityLogs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task TheDeviceIdIsUnchanged()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var deviceId = Guid.NewGuid();
        db.DeviceIdentities.Add(new DeviceIdentity { DeviceId = deviceId });
        await db.SaveChangesAsync();
        var file = File(activity: [new TransferActivity(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, "Added", null, null)]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal(deviceId, (await db.DeviceIdentities.AsNoTracking().SingleAsync()).DeviceId);
    }

    // --- Deleted log records (delete-edit-history-logs design D5, tasks.md 3.3) ---

    private static async Task<List<ActivityLog>> StoreRecordsAsync(AnimeTrackerDbContext db, int animeId, int count)
    {
        if (!await db.AnimeMetadata.AnyAsync(a => a.Id == animeId))
            db.AnimeMetadata.Add(new AnimeMetadata { Id = animeId, Title = $"Anime {animeId}" });
        var rows = Enumerable.Range(1, count).Select(n => new ActivityLog
        {
            AnimeId = animeId, Timestamp = new DateTimeOffset(2026, 8, 14, 12, n, 0, TimeSpan.Zero),
            ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = $"Episode {n}", PreviousEpisodesWatched = n - 1,
        }).ToList();
        db.ActivityLogs.AddRange(rows);
        await db.SaveChangesAsync();
        return rows;
    }

    private static async Task RememberAsync(AnimeTrackerDbContext db, params Guid[] ids)
    {
        db.DeletedActivityLogs.AddRange(ids.Select(id => new DeletedActivityLog { EventId = id }));
        await db.SaveChangesAsync();
    }

    private static async Task<List<Guid>> RememberedIdsAsync(AnimeTrackerDbContext db) =>
        (await db.DeletedActivityLogs.AsNoTracking().Select(d => d.EventId).ToListAsync()).Order().ToList();

    private static TransferActivity FileRecord(Guid id, int animeId, string detail = "Episode 1") =>
        new(id, new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero), animeId, "EpisodeIncremented", detail, 0);

    private static void AssertNothingReported(TransferImportReport report)
    {
        Assert.Empty(report.Failures);
        Assert.Empty(report.Fetched);
        Assert.Empty(report.RankingAdded);
        Assert.Empty(report.RankingRemoved);
    }

    [Fact]
    public async Task TheFilesDeletionsDeleteTheStoredRecordsAndAreRemembered()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var twelve = await StoreRecordsAsync(db, 1, 12);
        var kept = await StoreRecordsAsync(db, 2, 2);
        var file = File(deletedActivity: twelve.Select(r => r.EventId).ToList());

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal(kept.Select(r => r.EventId).Order(), (await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order());
        Assert.Equal(twelve.Select(r => r.EventId).Order(), await RememberedIdsAsync(db));
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AnIdAlreadyDeletedHereChangesNothingAndTheImportSucceeds()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var kept = await StoreRecordsAsync(db, 1, 1);
        var gone = Guid.NewGuid();
        await RememberAsync(db, gone);
        var file = File(deletedActivity: [gone]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([gone], await RememberedIdsAsync(db)); // remembered once
        Assert.Equal([kept[0].EventId], await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync());
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AnIdNoRecordHereCarriesIsRememberedAndNothingIsReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var kept = await StoreRecordsAsync(db, 1, 1);
        var neverStored = Guid.NewGuid();
        var file = File(deletedActivity: [neverStored]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([neverStored], await RememberedIdsAsync(db));
        Assert.Single(await db.ActivityLogs.AsNoTracking().ToListAsync());
        AssertNothingReported(report);
        Assert.Equal(kept[0].EventId, (await db.ActivityLogs.AsNoTracking().SingleAsync()).EventId);
    }

    [Fact]
    public async Task AFileWithNoDeletionsDeletesNothing()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        await StoreRecordsAsync(db, 1, 3);
        var file = File(); // as an older build exports it: the member reads as an empty list

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal(3, await db.ActivityLogs.CountAsync());
        Assert.Empty(await RememberedIdsAsync(db));
    }

    [Fact]
    public async Task ADeletionAddsNoLogRecordOfItsOwnAndTouchesNoListEntry()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var rows = await StoreRecordsAsync(db, 1, 4);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Watching, EpisodesWatched = 4, PendingSync = false });
        await db.SaveChangesAsync();
        var file = File(deletedActivity: rows.Take(3).Select(r => r.EventId).ToList());

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([rows[3].EventId], await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync());
        var entry = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        Assert.Equal(4, entry.EpisodesWatched);
        Assert.False(entry.PendingSync);
    }

    [Fact]
    public async Task ARememberedRecordIsNotStoredNeitherItsIdNorItsContent()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        var deletedHere = Guid.NewGuid();
        await RememberAsync(db, deletedHere);
        var other = Guid.NewGuid();
        var file = File(activity: [FileRecord(deletedHere, 1, "Episode 5"), FileRecord(other, 1, "Episode 6")]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        var stored = await db.ActivityLogs.AsNoTracking().ToListAsync();
        var kept = Assert.Single(stored); // the rest of the file is applied
        Assert.Equal(other, kept.EventId);
        Assert.DoesNotContain(stored, l => l.EventId == deletedHere); // not its id...
        Assert.DoesNotContain(stored, l => l.ChangeDetail == "Episode 5"); // ...and not its content under a new one
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AFileListingOneIdAsARecordAndAsDeletedStoresNothingForIt()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        var both = Guid.NewGuid();
        var file = File(activity: [FileRecord(both, 1)], deletedActivity: [both]);

        var report = await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(await db.ActivityLogs.AsNoTracking().ToListAsync());
        Assert.Equal([both], await RememberedIdsAsync(db));
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AStoredRecordTheFileListsAsBothARecordAndDeletedIsDeletedAndNotAddedBack()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var stored = await StoreRecordsAsync(db, 1, 1);
        var id = stored[0].EventId;
        var file = File(activity: [FileRecord(id, 1)], deletedActivity: [id]);

        await CreateRunner(db, dbName, new(db), new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(await db.ActivityLogs.AsNoTracking().ToListAsync());
        Assert.Equal([id], await RememberedIdsAsync(db));
    }

    [Fact]
    public async Task AnAnimeOnlyDeletedRecordsNameIsNotFetchedAndNotNamedInTheReport()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var metadata = new FakeMetadataRefreshService(db);
        var rememberedHere = Guid.NewGuid();
        var listedInFile = Guid.NewGuid();
        await RememberAsync(db, rememberedHere);
        var file = File(
            activity: [FileRecord(rememberedHere, 777), FileRecord(listedInFile, 777, "Episode 2")],
            deletedActivity: [listedInFile]);

        var report = await CreateRunner(db, dbName, metadata, new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.DoesNotContain(777, metadata.Calls);
        Assert.Null(await db.AnimeMetadata.AsNoTracking().FirstOrDefaultAsync(a => a.Id == 777));
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AnAnimeAKeptRecordAlsoNamesIsStillFetched()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var metadata = new FakeMetadataRefreshService(db);
        var deleted = Guid.NewGuid();
        var kept = Guid.NewGuid();
        var file = File(
            activity: [FileRecord(deleted, 777), FileRecord(kept, 777, "Episode 2")],
            deletedActivity: [deleted]);

        var report = await CreateRunner(db, dbName, metadata, new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal([777], metadata.Calls);
        Assert.Contains(report.Fetched, a => a.AnimeId == 777);
        Assert.Equal([kept], await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync());
    }

    [Fact]
    public async Task ARememberedRecordOfAnAnimeThatCannotBeFetchedIsNotReported()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var metadata = new FakeMetadataRefreshService(db);
        metadata.NotFoundIds.Add(777);
        var gone = Guid.NewGuid();
        var file = File(activity: [FileRecord(gone, 777)], deletedActivity: [gone]);

        var report = await CreateRunner(db, dbName, metadata, new(db), new(db)).RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Empty(metadata.Calls);
        AssertNothingReported(report);
    }

    [Fact]
    public async Task ImportingTheSameFileTwiceChangesNothingTheSecondTime()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var rows = await StoreRecordsAsync(db, 1, 3);
        var keep = Guid.NewGuid();
        var file = File(
            activity: [FileRecord(keep, 1, "Episode 9"), FileRecord(rows[0].EventId, 1)],
            deletedActivity: [rows[0].EventId, rows[1].EventId, Guid.NewGuid()]);
        var runner = CreateRunner(db, dbName, new(db), new(db), new(db));
        await runner.RunAsync(file, NewProgress(), CancellationToken.None);
        var logsAfterFirst = (await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order().ToList();
        var rememberedAfterFirst = await RememberedIdsAsync(db);

        var report = await runner.RunAsync(file, NewProgress(), CancellationToken.None);

        Assert.Equal(logsAfterFirst, (await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order());
        Assert.Equal(rememberedAfterFirst, await RememberedIdsAsync(db));
        Assert.Equal(3, rememberedAfterFirst.Count);
        AssertNothingReported(report);
    }

    [Fact]
    public async Task AFailureInTheDeletionStepStoresNoRecordAndRemembersNoId()
    {
        // The first save of the apply step is the deletions' own. A failure there leaves
        // everything as it was: nothing deleted, nothing remembered, no record of the file stored.
        // (The in-memory provider cannot roll back an earlier save, so a failure partway through
        // the records is proved on Postgres, tasks.md 4.1.)
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName);
        var rows = await StoreRecordsAsync(db, 1, 2);
        var runner = CreateRunner(db, dbName, new(db), new(db), new(db), applyInterceptor: new FailingSaveInterceptor(failOnSave: 1));
        var file = File(
            activity: [FileRecord(Guid.NewGuid(), 1, "Episode 9")],
            deletedActivity: [rows[0].EventId, Guid.NewGuid()]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(file, NewProgress(), CancellationToken.None));

        using var check = CreateDb(dbName);
        Assert.Equal(rows.Select(r => r.EventId).Order(), (await check.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order());
        Assert.Empty(await RememberedIdsAsync(check));
    }

    // --- Real export bytes between devices (delete-edit-history-logs tasks.md 3.4) ---

    // One device: its own database, holding the same two anime and the shared record, and the real
    // services a device runs, each step through the file's real bytes (ExportService, then
    // TransferFileReader, then the runner), as the Settings page moves a file.
    private sealed class Device : IDisposable
    {
        public static readonly Guid Shared = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        public static readonly Guid SharedToo = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

        private readonly string _dbName = Guid.NewGuid().ToString();
        public AnimeTrackerDbContext Db { get; }
        public Guid OwnRecord { get; } = Guid.NewGuid();

        public Device(bool holdsShared = true)
        {
            Db = CreateDb(_dbName);
            Db.DeviceIdentities.Add(new DeviceIdentity { DeviceId = Guid.NewGuid() });
            Db.AnimeMetadata.AddRange(new AnimeMetadata { Id = 1, Title = "Anime 1" }, new AnimeMetadata { Id = 2, Title = "Anime 2" });
            if (holdsShared)
            {
                Db.ActivityLogs.Add(Log(Shared, 1, "Episode 1", 0));
                Db.ActivityLogs.Add(Log(SharedToo, 1, "Episode 2", 1));
            }
            Db.ActivityLogs.Add(Log(OwnRecord, 2, "Added as Watching", null, ActivityChangeType.Added));
            Db.SaveChanges();
        }

        private static ActivityLog Log(Guid id, int animeId, string detail, int? previous, ActivityChangeType type = ActivityChangeType.EpisodeIncremented) => new()
        {
            EventId = id, AnimeId = animeId, Timestamp = new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero),
            ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous,
        };

        public async Task<byte[]> ExportAsync() =>
            (await new ExportService(Db, new TopAnimeSelectionRepository(Db), new ActivityLogRepository(Db)).ExportAsync(null)).Bytes;

        public async Task<TransferImportReport> ImportAsync(byte[] bytes) =>
            await CreateRunner(Db, _dbName, new(Db), new(Db), new(Db))
                .RunAsync(TransferFileReader.Read(bytes), NewProgress(), CancellationToken.None);

        public Task DeleteAsync(params Guid[] ids) => new ActivityLogDeletionService(Db).DeleteAsync(ids);

        public async Task<List<Guid>> LogIdsAsync() =>
            (await Db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order().ToList();

        // By id, and for the two shared records by content too: a deleted record stored again under a
        // new id (which the context's id check would make of a remembered one) is still the record
        // coming back.
        public async Task<bool> HoldsAsync(Guid id)
        {
            var detail = id == Shared ? "Episode 1" : id == SharedToo ? "Episode 2" : null;
            return await Db.ActivityLogs.AsNoTracking()
                .AnyAsync(l => l.EventId == id || (detail != null && l.AnimeId == 1 && l.ChangeDetail == detail));
        }

        public async Task<bool> RemembersAsync(Guid id) => await Db.DeletedActivityLogs.AsNoTracking().AnyAsync(d => d.EventId == id);

        public void Dispose() => Db.Dispose();
    }

    private static byte[] WithoutDeletedActivity(byte[] bytes)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(bytes)!.AsObject();
        Assert.True(node.Remove("deletedActivity"));
        return System.Text.Encoding.UTF8.GetBytes(node.ToJsonString());
    }

    [Fact]
    public async Task DeletedOnAExportedOnBothImportedOnBothNeitherDeviceHoldsTheRecord()
    {
        using var a = new Device();
        using var b = new Device();
        await a.DeleteAsync(Device.Shared);

        var fromA = await a.ExportAsync();
        var fromB = await b.ExportAsync(); // B has not heard of the deletion, and still carries the record
        await b.ImportAsync(fromA);
        await a.ImportAsync(fromB);

        foreach (var device in new[] { a, b })
        {
            Assert.False(await device.HoldsAsync(Device.Shared));
            Assert.True(await device.RemembersAsync(Device.Shared));
            Assert.True(await device.HoldsAsync(Device.SharedToo)); // nothing else lost
            Assert.True(await device.HoldsAsync(a.OwnRecord));      // and the rest of each file applied
            Assert.True(await device.HoldsAsync(b.OwnRecord));
        }
    }

    [Fact]
    public async Task DeletedOnAThenAToBThenBToACThatHeldTheRecordNoDeviceHoldsIt()
    {
        using var a = new Device();
        using var b = new Device();
        using var c = new Device();
        await a.DeleteAsync(Device.Shared);

        await b.ImportAsync(await a.ExportAsync());
        Assert.False(await b.HoldsAsync(Device.Shared));
        await c.ImportAsync(await b.ExportAsync()); // C only ever hears of it from B's file

        Assert.False(await c.HoldsAsync(Device.Shared));
        Assert.True(await c.RemembersAsync(Device.Shared));
        Assert.True(await c.HoldsAsync(Device.SharedToo));
        // and C's file cannot bring it back to A
        await a.ImportAsync(await c.ExportAsync());
        Assert.False(await a.HoldsAsync(Device.Shared));
    }

    [Fact]
    public async Task DeletedOnBothThenTheFilesSwappedNoDeviceHoldsItAndEachRemembersItOnce()
    {
        using var a = new Device();
        using var b = new Device();
        await a.DeleteAsync(Device.Shared);
        await b.DeleteAsync(Device.Shared);

        var fromA = await a.ExportAsync();
        var fromB = await b.ExportAsync();
        await b.ImportAsync(fromA);
        await a.ImportAsync(fromB);

        foreach (var device in new[] { a, b })
        {
            Assert.False(await device.HoldsAsync(Device.Shared));
            Assert.Equal(1, await device.Db.DeletedActivityLogs.CountAsync(d => d.EventId == Device.Shared));
        }
    }

    [Fact]
    public async Task AnOldFileFromBImportedAfterTheDeletionOnADoesNotBringTheRecordBack()
    {
        using var a = new Device();
        using var b = new Device();
        var oldFileFromB = await b.ExportAsync(); // taken before A deleted anything
        await a.DeleteAsync(Device.Shared);

        await a.ImportAsync(oldFileFromB);

        Assert.False(await a.HoldsAsync(Device.Shared));
        Assert.True(await a.HoldsAsync(Device.SharedToo));
        Assert.True(await a.HoldsAsync(b.OwnRecord)); // the rest of the old file is applied
    }

    [Fact]
    public async Task ImportingTheSameFileTwiceLeavesTheSecondImportNothingToDo()
    {
        using var a = new Device();
        using var b = new Device();
        await a.DeleteAsync(Device.Shared);
        var fromA = await a.ExportAsync();
        await b.ImportAsync(fromA);
        var logsAfterFirst = await b.LogIdsAsync();

        var report = await b.ImportAsync(fromA);

        Assert.Equal(logsAfterFirst, await b.LogIdsAsync());
        Assert.False(await b.HoldsAsync(Device.Shared));
        Assert.Equal(1, await b.Db.DeletedActivityLogs.CountAsync());
        AssertNothingReported(report);
    }

    [Fact]
    public async Task ADeviceThatIgnoredTheDeletionsIsPutRightByALaterFileAndNeverBringsTheRecordBack()
    {
        using var a = new Device();
        using var b = new Device();
        await a.DeleteAsync(Device.Shared);

        await b.ImportAsync(WithoutDeletedActivity(await a.ExportAsync())); // B's build does not know the member
        Assert.True(await b.HoldsAsync(Device.Shared));

        await a.ImportAsync(await b.ExportAsync()); // B's file still carries the record
        Assert.False(await a.HoldsAsync(Device.Shared));

        await b.ImportAsync(await a.ExportAsync()); // B is updated and imports a newer file from A
        Assert.False(await b.HoldsAsync(Device.Shared));
        Assert.True(await b.RemembersAsync(Device.Shared));
    }

    [Fact]
    public async Task ADeviceThatNeverHeldTheRecordLearnsTheDeletionAndKeepsTheRestOfTheFile()
    {
        using var a = new Device();
        using var d = new Device(holdsShared: false);
        await a.DeleteAsync(Device.Shared);

        await d.ImportAsync(await a.ExportAsync());

        Assert.True(await d.RemembersAsync(Device.Shared)); // learned of a record it never stored
        Assert.False(await d.HoldsAsync(Device.Shared));
        Assert.True(await d.HoldsAsync(Device.SharedToo));
        Assert.True(await d.HoldsAsync(a.OwnRecord));
    }

    private sealed class FailingSaveInterceptor(int failOnSave) : SaveChangesInterceptor
    {
        private int _saves;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (++_saves == failOnSave)
                throw new InvalidOperationException("Simulated failure while saving.");
            return ValueTask.FromResult(result);
        }
    }
}
