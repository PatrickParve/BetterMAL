using System.Linq.Expressions;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Import;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Setup;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Tests.Services.Airing;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Search;
using AnimeTracker.Api.Tests.Services.Setup;
using AnimeTracker.Api.Tests.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Mal;

// mal-write-sync "A finished anime that MyAnimeList calls watching is read as Rewatching"
// (fix-log-records-rewatches-and-undo design D9), in every place that reads my list from
// MyAnimeList: first-run setup, the import, reconciliation and its review, and held changes.
public class MalStatusResolutionTests
{
    private const string LongAgo = "2019-05-03";
    private static readonly DateTimeOffset HeldAt = DateTimeOffset.UtcNow.AddDays(-1);

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    // --- The rule ------------------------------------------------------------------------------

    [Theory]
    // `watching`, by what the entry is here: null is one that isn't on my list.
    [InlineData(null, WatchStatus.Watching, true, true, WatchStatus.Rewatching)]
    [InlineData(null, WatchStatus.Watching, true, false, WatchStatus.Watching)]
    [InlineData(null, WatchStatus.Watching, false, true, WatchStatus.Watching)]
    [InlineData(WatchStatus.Completed, WatchStatus.Watching, true, true, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.Completed, WatchStatus.Watching, false, true, WatchStatus.Watching)]
    [InlineData(WatchStatus.OnHold, WatchStatus.Watching, true, true, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.PlanToWatch, WatchStatus.Watching, true, true, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.Watching, WatchStatus.Watching, true, true, WatchStatus.Watching)]
    [InlineData(WatchStatus.Rewatching, WatchStatus.Watching, true, true, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.Rewatching, WatchStatus.Watching, false, false, WatchStatus.Rewatching)]
    // Anything else is what MyAnimeList says.
    [InlineData(null, WatchStatus.Completed, true, true, WatchStatus.Completed)]
    [InlineData(WatchStatus.Rewatching, WatchStatus.Completed, true, true, WatchStatus.Completed)]
    [InlineData(WatchStatus.Watching, WatchStatus.OnHold, true, true, WatchStatus.OnHold)]
    [InlineData(WatchStatus.Rewatching, WatchStatus.Dropped, true, true, WatchStatus.Dropped)]
    [InlineData(WatchStatus.Watching, WatchStatus.PlanToWatch, true, true, WatchStatus.PlanToWatch)]
    public void AStatusIsReadAgainstTheEntryTheFinishDateAndTheAiring(
        WatchStatus? local, WatchStatus remote, bool finished, bool airedInFull, WatchStatus expected)
    {
        Assert.Equal(expected, MalStatusResolution.Resolve(local, remote, finished ? new DateOnly(2019, 5, 3) : null, airedInFull));
    }

    // --- Each place that reads -----------------------------------------------------------------

    // What MyAnimeList has as `watching`: the finish date, the airing status, how many episodes
    // there are and how many have aired, and what that makes of an anime with no status here.
    public static TheoryData<string?, string, int?, int?, WatchStatus> Listed => new()
    {
        { LongAgo, "finished_airing", 12, null, WatchStatus.Rewatching },
        { LongAgo, "currently_airing", 13, 13, WatchStatus.Rewatching }, // still airing, says MyAnimeList
        { LongAgo, "currently_airing", 13, 12, WatchStatus.Watching },
        { LongAgo, "currently_airing", 13, null, WatchStatus.Watching },
        { LongAgo, "currently_airing", 0, 12, WatchStatus.Watching }, // MyAnimeList's unknown total
        { LongAgo, "not_yet_aired", 12, null, WatchStatus.Watching },
        { null, "finished_airing", 12, null, WatchStatus.Watching },
    };

    private static MalUserAnimeListEdge Edge(
        string? finishDate, string airingStatus = "finished_airing", int? episodes = 12, string status = "watching", int id = 1) => new()
    {
        Node = new MalAnimeNode { Id = id, Title = $"Anime {id}", Status = airingStatus, NumEpisodes = episodes },
        ListStatus = new MalListStatus { Status = status, NumEpisodesWatched = 4, FinishDate = finishDate },
    };

    // The stored anime, with its last aired episode and one a week away.
    private static async Task AddAnimeAsync(AnimeTrackerDbContext db, string airingStatus, int? episodes, int? aired, int id = 1)
    {
        var anime = new AnimeMetadata { Id = id, Title = $"Anime {id}", AiringStatus = airingStatus, MalTotalEpisodes = episodes is 0 ? null : episodes };
        anime.ResolveTotalEpisodes();
        db.AnimeMetadata.Add(anime);
        await AddAiredAsync(db, aired, id);
    }

    private static async Task AddAiredAsync(AnimeTrackerDbContext db, int? aired, int id = 1)
    {
        if (aired is { } last)
            db.EpisodeAirings.AddRange(
                new EpisodeAiring { AnimeId = id, Episode = last, AirsAtUtc = DateTimeOffset.UtcNow.AddHours(-1) },
                new EpisodeAiring { AnimeId = id, Episode = last + 1, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(7) });
        await db.SaveChangesAsync();
    }

    private static UserAnimeEntry Entry(WatchStatus status, bool held = false) => new()
    {
        AnimeId = 1, Status = status, EpisodesWatched = 4, CompletedAt = new DateOnly(2019, 5, 3),
        PendingSync = held, HeldForReviewAt = held ? HeldAt : null,
    };

    private static async Task<WatchStatus> StoredStatusAsync(AnimeTrackerDbContext db) =>
        (await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1)).Status;

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task SetupReadsIt(string? finishDate, string airingStatus, int? episodes, int? aired, WatchStatus expected)
    {
        using var kit = new SetupRunKit();
        kit.Mal.Edges.Add(Edge(finishDate, airingStatus, episodes));
        await using var db = kit.NewDb();
        await AddAiredAsync(db, aired);

        await RunSetupListAsync(kit);

        Assert.Equal(expected, await StoredStatusAsync(db));
        Assert.Empty(await db.ActivityLogs.ToListAsync());
    }

    // A run that is taken up again reads the whole list once more.
    [Theory]
    [InlineData(WatchStatus.Watching, WatchStatus.Watching)]
    [InlineData(WatchStatus.Rewatching, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.Completed, WatchStatus.Rewatching)]
    public async Task SetupReadsItAgainstAnEntryItHasStored(WatchStatus stored, WatchStatus expected)
    {
        using var kit = new SetupRunKit();
        kit.Mal.Edges.Add(Edge(LongAgo));
        await using var db = kit.NewDb();
        db.UserAnimeEntries.Add(Entry(stored));
        await AddAnimeAsync(db, "finished_airing", 12, aired: null);

        await RunSetupListAsync(kit);

        Assert.Equal(expected, await StoredStatusAsync(db));
    }

    private static async Task RunSetupListAsync(SetupRunKit kit)
    {
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new SetupListStep(kit.Context, kit.Trigger, kit.MalHealth, new RetryLadder());
        await using var running = new RunningStep(
            ct => step.RunAsync(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), read, ct));
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task TheImportReadsItOfAnAnimeItFetchesAndOfOneItHas(
        string? finishDate, string airingStatus, int? episodes, int? aired, WatchStatus expected)
    {
        using var fetched = CreateDb();
        using var cached = CreateDb();
        await AddAiredAsync(fetched, aired);
        await AddAnimeAsync(cached, airingStatus, episodes, aired);

        foreach (var db in new[] { fetched, cached })
        {
            await new InitialImportService(
                    new ListClient([Edge(finishDate, airingStatus, episodes)]), db, new ListImportProgress(), ScoreRecorderTestKit.Create(db),
                    new FakeAnimeSearchIndex(), new RecordingNewEntryRefreshTrigger(), NullLogger<InitialImportService>.Instance)
                .RunAsync(CancellationToken.None);

            Assert.Equal(expected, await StoredStatusAsync(db));
            Assert.Empty(await db.ActivityLogs.ToListAsync());
        }
    }

    private static ReconciliationService Reconciliation(AnimeTrackerDbContext db, params MalUserAnimeListEdge[] edges) =>
        new(new ListClient([.. edges]), db, new ReconciliationRunGate(), new FakeAnimeSearchIndex(), new RecordingNewEntryRefreshTrigger(),
            NullLogger<ReconciliationService>.Instance);

    // Accepting an addition creates the entry, which must not stay at the enum's first value.
    [Theory]
    [MemberData(nameof(Listed))]
    public async Task TheReviewShowsAnAdditionByItAndAcceptingAppliesThat(
        string? finishDate, string airingStatus, int? episodes, int? aired, WatchStatus expected)
    {
        using var db = CreateDb();
        await AddAnimeAsync(db, airingStatus, episodes, aired);
        var service = Reconciliation(db, Edge(finishDate, airingStatus, episodes));

        Assert.Equal(1, (await service.RunAsync()).Added);
        Assert.Equal(expected.ToString(), Assert.Single((await service.GetPendingDiffAsync())!.Entries).Status);

        await service.AcceptPendingDiffAsync();
        Assert.Equal(expected, await StoredStatusAsync(db));
        Assert.Empty(await db.ActivityLogs.ToListAsync());
    }

    // My other computer moved it to Rewatching.
    [Theory]
    [InlineData(WatchStatus.Completed)]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task ARewatchBegunElsewhereIsReviewedAndAcceptedAsRewatching(WatchStatus here)
    {
        using var db = CreateDb();
        db.UserAnimeEntries.Add(Entry(here));
        await AddAnimeAsync(db, "finished_airing", 12, aired: null);
        var service = Reconciliation(db, Edge(LongAgo));

        Assert.Equal(1, (await service.RunAsync()).Updated);
        Assert.Equal("Rewatching", Assert.Single((await service.GetPendingDiffAsync())!.Entries).Status);

        await service.AcceptPendingDiffAsync();
        Assert.Equal(WatchStatus.Rewatching, await StoredStatusAsync(db));
        Assert.Empty(await db.ActivityLogs.ToListAsync());
    }

    [Theory]
    [InlineData(WatchStatus.Watching)]
    [InlineData(WatchStatus.Rewatching)]
    public async Task OneThatIsWatchingOrRewatchingHereIsNoDifferenceAndStaysSo(WatchStatus here)
    {
        using var db = CreateDb();
        db.UserAnimeEntries.Add(Entry(here));
        await AddAnimeAsync(db, "finished_airing", 12, aired: null);

        var same = await Reconciliation(db, Edge(LongAgo)).RunAsync();
        Assert.Equal((1, 0), (same.Unchanged, same.Updated));
        Assert.Empty(await db.PendingReconciliationDiffs.ToListAsync());

        // Another field differs, and accepting that changes the field alone.
        var further = Edge(LongAgo);
        further.ListStatus!.NumEpisodesWatched = 6;
        var service = Reconciliation(db, further);
        await service.RunAsync();
        Assert.Equal(here.ToString(), Assert.Single((await service.GetPendingDiffAsync())!.Entries).Status);
        await service.AcceptPendingDiffAsync();
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        Assert.Equal((here, 6), (stored.Status, stored.EpisodesWatched));
    }

    // Reviewed as Rewatching, and Watching here since: both are `watching` there.
    [Fact]
    public async Task AcceptingLooksAtTheEntryAsItIsThen()
    {
        using var db = CreateDb();
        db.UserAnimeEntries.Add(Entry(WatchStatus.Completed));
        await AddAnimeAsync(db, "finished_airing", 12, aired: null);
        var service = Reconciliation(db, Edge(LongAgo));
        await service.RunAsync();
        (await db.UserAnimeEntries.SingleAsync()).Status = WatchStatus.Watching;
        await db.SaveChangesAsync();

        await service.AcceptPendingDiffAsync();

        Assert.Equal(WatchStatus.Watching, await StoredStatusAsync(db));
    }

    private static HeldChangeService HeldChanges(AnimeTrackerDbContext db, string? finishDate, int episodesWatched = 4)
    {
        var mal = new FakeHeldChangeMalClient();
        mal.SetStatus(1, new MalListStatus { Status = "watching", NumEpisodesWatched = episodesWatched, FinishDate = finishDate });
        return HeldChangeServiceTestFactory.Create(db, mal);
    }

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task AHeldChangeShowsItAndDecliningAppliesAndRecordsThat(
        string? finishDate, string airingStatus, int? episodes, int? aired, WatchStatus expected)
    {
        using var db = CreateDb();
        db.UserAnimeEntries.Add(Entry(WatchStatus.Dropped, held: true));
        await AddAnimeAsync(db, airingStatus, episodes, aired);
        var service = HeldChanges(db, finishDate);

        Assert.Equal(expected, Assert.Single(await service.GetHeldAsync()).RemoteValues!.Status);
        await service.DeclineAsync(1);

        Assert.Equal(expected, await StoredStatusAsync(db));
        Assert.Contains($"Dropped -> {expected}", await db.ActivityLogs.Select(l => l.ChangeDetail).ToListAsync());
    }

    [Theory]
    [InlineData(WatchStatus.Watching)]
    [InlineData(WatchStatus.Rewatching)]
    public async Task AHeldChangeOfOneThatIsWatchingOrRewatchingHereKeepsIt(WatchStatus here)
    {
        using var same = CreateDb();
        using var further = CreateDb();
        foreach (var db in new[] { same, further })
        {
            db.UserAnimeEntries.Add(Entry(here, held: true));
            await AddAnimeAsync(db, "finished_airing", 12, aired: null);
        }

        Assert.Empty(await HeldChanges(same, LongAgo).GetHeldAsync()); // MyAnimeList agrees already
        Assert.Equal(here, await StoredStatusAsync(same));
        Assert.Empty(await same.ActivityLogs.ToListAsync());

        var service = HeldChanges(further, LongAgo, episodesWatched: 6);
        Assert.Equal(here, Assert.Single(await service.GetHeldAsync()).RemoteValues!.Status);
        await service.DeclineAsync(1);
        Assert.Equal(here, await StoredStatusAsync(further));
        Assert.Equal(["Episode 6"], await further.ActivityLogs.Select(l => l.ChangeDetail).ToListAsync());
    }

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task AHeldRemovalShowsItAndDecliningRestoresItByThat(
        string? finishDate, string airingStatus, int? episodes, int? aired, WatchStatus expected)
    {
        using var db = CreateDb();
        db.PendingEntryDeletions.Add(new PendingEntryDeletion { AnimeId = 1, RequestedAt = HeldAt, HeldForReviewAt = HeldAt });
        await AddAnimeAsync(db, airingStatus, episodes, aired);
        var service = HeldChanges(db, finishDate);

        Assert.Equal(expected, Assert.Single(await service.GetHeldAsync()).RemoteValues!.Status);
        await service.DeclineAsync(1);

        Assert.Equal(expected, await StoredStatusAsync(db));
        Assert.Equal([$"Added as {expected}"], await db.ActivityLogs.Select(l => l.ChangeDetail).ToListAsync());
    }

    // --- How the airing is looked up -----------------------------------------------------------

    [Fact]
    public async Task TheEpisodesAreReadOnceForTheFewThatNeedThem()
    {
        var queries = new EpisodeQueries();
        using var db = new AnimeTrackerDbContext(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .UseMemoryCache(new MemoryCache(new MemoryCacheOptions { SizeLimit = 0 })) // or a query already compiled isn't seen
            .AddInterceptors(queries)
            .Options);
        MalUserAnimeListEdge[] noneNeeded =
        [
            Edge(LongAgo), Edge(null, "currently_airing", 13, id: 2), Edge(LongAgo, "currently_airing", 13, "completed", id: 3),
            Edge(LongAgo, "currently_airing", 13, "rewatching_v2", id: 4),
        ];

        Assert.Equal([1], await MalAiredInFull.ReadAsync(db, noneNeeded, DateTimeOffset.UtcNow));
        Assert.Equal(0, queries.Count);

        await AddAiredAsync(db, 13, id: 5);
        await AddAiredAsync(db, 12, id: 6);
        await AddAiredAsync(db, 13, id: 7);
        int[] airing = [5, 6, 7];
        var read = await MalAiredInFull.ReadAsync(
            db, [.. noneNeeded, .. airing.Select(id => Edge(LongAgo, "currently_airing", 13, id: id))], DateTimeOffset.UtcNow);

        Assert.Equal([1, 5, 7], read.Order());
        Assert.Equal(1, queries.Count);
    }

    /// <summary>Counts the queries on the stored episodes.</summary>
    private sealed class EpisodeQueries : IQueryExpressionInterceptor
    {
        public int Count { get; private set; }

        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        {
            if (new ExpressionPrinter().PrintExpression(queryExpression).Contains($"DbSet<{nameof(EpisodeAiring)}>"))
                Count++;
            return queryExpression;
        }
    }

    /// <summary>A MyAnimeList that lists these.</summary>
    private sealed class ListClient(List<MalUserAnimeListEdge> edges) : IMalClient
    {
        public Task<List<MalUserAnimeListEdge>> GetFullUserAnimeListAsync(Action<int>? onPageRead = null, CancellationToken ct = default) =>
            Task.FromResult(edges);
        public Task<MalAnimeNode> GetAnimeDetailsAsync(int animeId, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default) =>
            Task.FromResult(edges.First(e => e.Node.Id == animeId).Node);

        public Task<MalPagedResponse<MalAnimeListEdge>> SearchAnimeAsync(string query, int limit = 5, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalAnimeListEdge>> GetSeasonAsync(int year, string season, int limit = 100, int offset = 0, string? sort = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<MalAnimeListEdge>?> GetFullSeasonAsync(int year, string season, string? sort = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalAnimeListEdge>> GetRankingAsync(string rankingType = "all", int limit = 100, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalUserAnimeListEdge>> GetUserAnimeListAsync(string? status = null, int limit = 100, int offset = 0, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalListStatus> UpdateMyListStatusAsync(int animeId, MalListStatusUpdate update, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task DeleteMyListStatusAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalListStatus?> GetMyListStatusAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
