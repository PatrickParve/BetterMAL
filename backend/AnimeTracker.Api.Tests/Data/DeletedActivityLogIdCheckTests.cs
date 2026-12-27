using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Tests.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Data;

// data-persistence "A new log record never takes a deleted record's identifier"
// (delete-edit-history-logs design D2, tasks.md 1.2): AnimeTrackerDbContext's two
// SaveChanges overrides give a new ActivityLog record whose id is remembered as
// deleted a fresh one, whoever added it. A save that adds no log record runs no
// query on the remembered ids.
public class DeletedActivityLogIdCheckTests
{
    private static DbContextOptions<AnimeTrackerDbContext> Options(string name) =>
        new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(name).Options;

    private static AnimeTrackerDbContext CreateDb(string? name = null) => new(Options(name ?? Guid.NewGuid().ToString()));

    private static ActivityLog Log(
        int animeId, Guid? eventId = null, ActivityChangeType type = ActivityChangeType.EpisodeIncremented,
        string? detail = "Episode 4", int? previous = 3, DateTimeOffset? timestamp = null)
    {
        var log = new ActivityLog
        {
            AnimeId = animeId,
            Timestamp = timestamp ?? new DateTimeOffset(2026, 8, 14, 20, 30, 0, TimeSpan.Zero),
            ChangeType = type,
            ChangeDetail = detail,
            PreviousEpisodesWatched = previous,
        };
        if (eventId is { } id)
            log.EventId = id;
        return log;
    }

    private static async Task RememberAsync(AnimeTrackerDbContext db, params Guid[] ids)
    {
        db.DeletedActivityLogs.AddRange(ids.Select(id => new DeletedActivityLog { EventId = id }));
        await db.SaveChangesAsync();
    }

    private static async Task SeedAnimeAsync(AnimeTrackerDbContext db, params int[] ids)
    {
        db.AnimeMetadata.AddRange(ids.Select(id => new AnimeMetadata { Id = id, Title = $"Anime {id}" }));
        await db.SaveChangesAsync();
    }

    // --- The rule itself ---

    [Fact]
    public async Task ANewRecordWhoseIdIsRememberedIsStoredUnderAnotherIdWithEveryOtherValueUnchanged()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var deleted = Guid.NewGuid();
        await RememberAsync(db, deleted);
        var log = Log(1, deleted, ActivityChangeType.ScoreChanged, "Score 8", previous: null);
        db.ActivityLogs.Add(log);

        await db.SaveChangesAsync();

        var stored = await db.ActivityLogs.AsNoTracking().SingleAsync();
        Assert.NotEqual(deleted, stored.EventId);
        Assert.NotEqual(Guid.Empty, stored.EventId);
        Assert.Equal(new DateTimeOffset(2026, 8, 14, 20, 30, 0, TimeSpan.Zero), stored.Timestamp);
        Assert.Equal(1, stored.AnimeId);
        Assert.Equal(ActivityChangeType.ScoreChanged, stored.ChangeType);
        Assert.Equal("Score 8", stored.ChangeDetail);
        Assert.Null(stored.PreviousEpisodesWatched);
        // the same object the caller holds now carries the id it was stored under
        Assert.Equal(stored.EventId, log.EventId);
    }

    [Fact]
    public async Task TheSynchronousSaveGivesTheSameGuarantee()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var deleted = Guid.NewGuid();
        db.DeletedActivityLogs.Add(new DeletedActivityLog { EventId = deleted });
        db.SaveChanges();
        db.ActivityLogs.Add(Log(1, deleted, detail: "Episode 9", previous: 8));

        db.SaveChanges();

        var stored = await db.ActivityLogs.AsNoTracking().SingleAsync();
        Assert.NotEqual(deleted, stored.EventId);
        Assert.Equal("Episode 9", stored.ChangeDetail);
        Assert.Equal(8, stored.PreviousEpisodesWatched);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OnlyTheRowsThatMatchChangeWhicheverPlaceTheyHaveInTheSave(int matchingIndex)
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var deleted = Guid.NewGuid();
        await RememberAsync(db, deleted);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        ids[matchingIndex] = deleted;
        db.ActivityLogs.AddRange(ids.Select((id, i) => Log(1, id, detail: $"Episode {i + 1}", previous: i)));

        await db.SaveChangesAsync();

        var stored = (await db.ActivityLogs.AsNoTracking().ToListAsync()).OrderBy(l => l.ChangeDetail).ToList();
        Assert.Equal(3, stored.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal($"Episode {i + 1}", stored[i].ChangeDetail);
            Assert.Equal(i, stored[i].PreviousEpisodesWatched);
            if (i == matchingIndex)
                Assert.NotEqual(deleted, stored[i].EventId);
            else
                Assert.Equal(ids[i], stored[i].EventId);
        }
        Assert.Equal(3, stored.Select(l => l.EventId).Distinct().Count());
    }

    [Fact]
    public async Task EveryRowThatMatchesGetsAnIdOfItsOwn()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var deletedA = Guid.NewGuid();
        var deletedB = Guid.NewGuid();
        await RememberAsync(db, deletedA, deletedB);
        db.ActivityLogs.AddRange(Log(1, deletedA, detail: "Episode 1"), Log(1, deletedB, detail: "Episode 2"));

        await db.SaveChangesAsync();

        var ids = (await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync());
        Assert.Equal(2, ids.Distinct().Count());
        Assert.DoesNotContain(deletedA, ids);
        Assert.DoesNotContain(deletedB, ids);
    }

    [Fact]
    public async Task ARowThatMatchesNothingKeepsItsIdIncludingOneSetExplicitly()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        await RememberAsync(db, Guid.NewGuid());
        var explicitId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var assigned = Log(1, detail: "Episode 5");
        var assignedId = assigned.EventId;
        db.ActivityLogs.AddRange(Log(1, explicitId, detail: "Episode 4"), assigned);

        await db.SaveChangesAsync();

        var stored = await db.ActivityLogs.AsNoTracking().ToListAsync();
        Assert.Contains(stored, l => l.EventId == explicitId && l.ChangeDetail == "Episode 4");
        Assert.Contains(stored, l => l.EventId == assignedId && l.ChangeDetail == "Episode 5");
    }

    [Fact]
    public async Task TheRememberedIdsAreLeftAsTheyWere()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var deleted = Guid.NewGuid();
        await RememberAsync(db, deleted);
        db.ActivityLogs.Add(Log(1, deleted));

        await db.SaveChangesAsync();

        Assert.Equal([deleted], await db.DeletedActivityLogs.AsNoTracking().Select(d => d.EventId).ToListAsync());
    }

    [Fact]
    public async Task ARecordSavedTwiceIsCheckedOnlyWhenItIsAdded()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var log = Log(1);
        db.ActivityLogs.Add(log);
        await db.SaveChangesAsync();
        var storedId = log.EventId;
        await RememberAsync(db, Guid.NewGuid());

        log.ChangeDetail = "Episode 5";
        await db.SaveChangesAsync();

        Assert.Equal(storedId, (await db.ActivityLogs.AsNoTracking().SingleAsync()).EventId);
    }

    // --- A save that adds no log record asks nothing (design D2) ---

    // A context whose model has no DeletedActivityLog: any query on the remembered ids
    // throws, so a save that succeeds on it ran none, and one that adds a log record
    // shows that the check is what asks.
    private sealed class NoRememberedIdsDb(DbContextOptions<AnimeTrackerDbContext> options) : AnimeTrackerDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Ignore<DeletedActivityLog>();
        }
    }

    [Fact]
    public async Task ASaveThatAddsALogRecordAsksForTheRememberedIds()
    {
        // The control for the two tests below: on this context the question has no answer.
        using var db = new NoRememberedIdsDb(Options(Guid.NewGuid().ToString()));
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        await db.SaveChangesAsync();
        db.ActivityLogs.Add(Log(1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task ASaveThatAddsNoLogRecordRunsNoQuery()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            seed.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
            seed.ActivityLogs.Add(Log(1));
            await seed.SaveChangesAsync();
        }
        using var db = new NoRememberedIdsDb(Options(name));
        var tracked = await db.ActivityLogs.SingleAsync();

        db.AnimeMetadata.Add(new AnimeMetadata { Id = 2, Title = "Anime 2" }); // another table
        await db.SaveChangesAsync();
        tracked.ChangeDetail = "Episode 5"; // an edit of a stored log record
        await db.SaveChangesAsync();
        db.ActivityLogs.Remove(tracked); // a deletion of one
        await db.SaveChangesAsync();

        Assert.Empty(await db.ActivityLogs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public void TheSynchronousSaveAddingNoLogRecordRunsNoQueryEither()
    {
        using var db = new NoRememberedIdsDb(Options(Guid.NewGuid().ToString()));
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        db.SaveChanges();
        db.AnimeMetadata.Single().Title = "Anime 1, renamed";
        db.SaveChanges();

        db.ActivityLogs.Add(Log(1));
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges()); // and the one that adds a log record does ask
    }

    // --- Every writer goes through the check (design D2: "every present and future writer") ---

    // Forces what a collision would look like: just before each save, the log records it
    // adds are given ids from `imposed` (the first added record the first id, and so on).
    // The check in the base class is then what has to put them right.
    private sealed class CollidingDb(DbContextOptions<AnimeTrackerDbContext> options, IReadOnlyList<Guid> imposed)
        : AnimeTrackerDbContext(options)
    {
        public int Imposed { get; private set; }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            Impose();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            Impose();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        private void Impose()
        {
            var added = ChangeTracker.Entries<ActivityLog>().Where(e => e.State == EntityState.Added).ToList();
            for (var i = 0; i < added.Count && i < imposed.Count; i++)
            {
                added[i].Entity.EventId = imposed[i];
                Imposed++;
            }
        }
    }

    private static List<Guid> RememberedIds(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

    private static async Task<(CollidingDb Db, List<Guid> Remembered)> CollidingDbAsync()
    {
        var name = Guid.NewGuid().ToString();
        var remembered = RememberedIds(8);
        using (var seed = CreateDb(name))
        {
            seed.DeletedActivityLogs.AddRange(remembered.Select(id => new DeletedActivityLog { EventId = id }));
            await seed.SaveChangesAsync();
        }
        return (new CollidingDb(Options(name), remembered), remembered);
    }

    private static async Task AssertNoStoredRecordHoldsARememberedId(CollidingDb db, List<Guid> remembered)
    {
        Assert.True(db.Imposed > 0, "the collision was never forced, so nothing was proved");
        var stored = await db.ActivityLogs.AsNoTracking().ToListAsync();
        Assert.Equal(db.Imposed, stored.Count);
        Assert.DoesNotContain(stored, l => remembered.Contains(l.EventId));
        Assert.Equal(stored.Count, stored.Select(l => l.EventId).Distinct().Count());
    }

    [Fact]
    public async Task AnEditGoesThroughTheCheck()
    {
        var (db, remembered) = await CollidingDbAsync();
        using var _ = db;
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = 24, AiringStatus = "finished_airing" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Dropped, EpisodesWatched = 5 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new UserAnimeEntryEditService(
            db, new NoSchedule(), new AiredEpisodes(null), new NoRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            new BroadcastLocalTimeConverter(), new NoScopes(), NullLogger<UserAnimeEntryEditService>.Instance);

        // resumes a dropped entry: an episode row and a status row in one save
        await service.UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 7, MyScore = 8 });

        Assert.True(db.Imposed >= 2);
        await AssertNoStoredRecordHoldsARememberedId(db, remembered);
    }

    [Fact]
    public async Task AnAutomaticCompletionGoesThroughTheCheck()
    {
        var (db, remembered) = await CollidingDbAsync();
        using var _ = db;
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12 });
        await db.SaveChangesAsync();
        var entries = await db.UserAnimeEntries.AsNoTracking().Include(e => e.Anime).ToListAsync();
        db.ChangeTracker.Clear();

        await new AiringWatchStatusService(db, new NoSchedule(), new BroadcastLocalTimeConverter(), NullLogger<AiringWatchStatusService>.Instance)
            .SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Completed, (await db.UserAnimeEntries.AsNoTracking().SingleAsync()).Status);
        await AssertNoStoredRecordHoldsARememberedId(db, remembered);
    }

    [Fact]
    public async Task ADeclinedHeldChangeGoesThroughTheCheck()
    {
        var (db, remembered) = await CollidingDbAsync();
        using var _ = db;
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 3,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "completed", NumEpisodesWatched = 12, Score = 9 });

        // declining applies MyAnimeList's values: an episode row, a completion and a score in one save
        var result = await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        Assert.Equal(HeldChangeDecisionOutcome.Applied, result.Outcome);
        Assert.True(db.Imposed >= 3);
        await AssertNoStoredRecordHoldsARememberedId(db, remembered);
    }

    private sealed class NoSchedule : IEntrySyncScheduler
    {
        public void ScheduleSync(int animeId) { }
    }

    private sealed class NoRefreshTrigger : INewEntryRefreshTrigger
    {
        public void Enqueue(int animeId) { }
        public Task<IReadOnlyList<int>> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class NoScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new NotImplementedException();
    }

    private sealed class AiredEpisodes(int? airedSoFar) : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(airedSoFar);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
