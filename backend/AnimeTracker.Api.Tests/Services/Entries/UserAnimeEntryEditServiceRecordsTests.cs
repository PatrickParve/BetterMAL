using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Services.Watching;
using AnimeTracker.Api.Tests.Services.AppVersion;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// What an edit writes to the activity log (activity-recording,
// fix-log-records-rewatches-and-undo design D4). Every anime has 12 episodes and has aired in
// full, and it is 21 September 2026. Records are written as their text, with the count before
// them in brackets where they hold one.
public class UserAnimeEntryEditServiceRecordsTests
{
    private const int Total = 12;
    private static readonly DateOnly LongAgo = new(2019, 5, 3);

    private readonly RecordingSyncScheduler _syncs = new();

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private UserAnimeEntryEditService CreateService(AnimeTrackerDbContext db) =>
        new(
            db,
            _syncs,
            new FakeEpisodeScheduleService(),
            new FakeNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            new BroadcastLocalTimeConverter(),
            new FakeServiceScopeFactory(),
            NullLogger<UserAnimeEntryEditService>.Instance,
            new SettableClock(LocalDayKit.JustAfterMidnight));

    private static async Task<AnimeTrackerDbContext> WithEntryAsync(
        WatchStatus status, int episodesWatched, DateOnly? completedAt = null, int rewatchCount = 0, int? myScore = null)
    {
        var db = await WithNoEntryAsync();
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1,
            Status = status,
            EpisodesWatched = episodesWatched,
            CompletedAt = completedAt,
            RewatchCount = rewatchCount,
            MyScore = myScore,
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<AnimeTrackerDbContext> WithNoEntryAsync()
    {
        var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = Total, AiringStatus = "finished_airing" });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<List<ActivityLog>> LogAsync(AnimeTrackerDbContext db) =>
        await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();

    // The edit's records in the order they were stored, all of them at one time.
    private async Task<List<string>> RecordsOfAsync(AnimeTrackerDbContext db, UserAnimeEntryEditRequest request)
    {
        await CreateService(db).UpdateEntryAsync(1, request);

        var log = await LogAsync(db);
        Assert.All(log, l => Assert.Equal((1, LocalDayKit.JustAfterMidnight), (l.AnimeId, l.Timestamp)));
        return log.Select(l => l.PreviousEpisodesWatched is { } previous ? $"{l.ChangeDetail} ({previous})" : l.ChangeDetail!).ToList();
    }

    private static UserAnimeEntryEditRequest Completing(DateOnly? finished) => new() { Status = WatchStatus.Completed, CompletedAt = finished };

    // --- Choosing Completed --------------------------------------------------------------------

    [Fact]
    public async Task CompletedTodayRecordsTheEpisodesItFillsIn()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Completed });

        Assert.Equal(["Episode 12 (5)", "Completed from Watching"], records);
    }

    [Fact]
    public async Task CompletedWithADateRecordsTheDateToo()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5);

        var records = await RecordsOfAsync(db, Completing(new DateOnly(2026, 2, 10)));

        Assert.Equal(["Episode 12 (5)", "Completed from Watching", "Finish date 2026-02-10"], records);
    }

    [Fact]
    public async Task IDontKnowRecordsNoEpisodesAndTheCompletionHoldsTheCount()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5);

        var records = await RecordsOfAsync(db, Completing(null));

        Assert.Equal(["Completed from Watching (5)"], records);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(3)] // lower than before
    public async Task ACountTypedBesideCompletedIsPartOfTheOneRaise(int typed)
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5);
        using var unknown = await WithEntryAsync(WatchStatus.Watching, 5);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Completed, EpisodesWatched = typed });
        var unknownRecords = await RecordsOfAsync(
            unknown, new() { Status = WatchStatus.Completed, EpisodesWatched = typed, CompletedAt = null });

        Assert.Equal(["Episode 12 (5)", "Completed from Watching"], records);
        Assert.Equal(["Completed from Watching (5)"], unknownRecords);
    }

    [Fact]
    public async Task AnAnimeAtItsTotalHasNothingToFillIn()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, Total);
        using var unknown = await WithEntryAsync(WatchStatus.OnHold, Total);

        Assert.Equal(["Completed from OnHold"], await RecordsOfAsync(db, new() { Status = WatchStatus.Completed }));
        Assert.Equal(["Completed from OnHold"], await RecordsOfAsync(unknown, Completing(null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(8)] // typed in the same save
    public async Task AFinishDateFromBeforeCountsThePlannedAnimeByItself(int? typed)
    {
        using var db = await WithEntryAsync(WatchStatus.PlanToWatch, 0, completedAt: LongAgo);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Completed, EpisodesWatched = typed });

        Assert.Equal(["Completed from PlanToWatch (0)"], records);
        Assert.Equal(LongAgo, (await db.UserAnimeEntries.SingleAsync()).CompletedAt);
        await AssertOnlyTheFinishDateCountsItAsync(db);
    }

    [Fact]
    public async Task AFinishDateFromBeforeLeavesTheRestOfAStartedAnimeToTheLog()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5, completedAt: LongAgo);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Completed });

        Assert.Equal(["Episode 12 (5)", "Completed from Watching"], records);
    }

    // Asked about, since it had no finish date before: that date still counts it whole.
    [Fact]
    public async Task APlannedAnimeCompletedWithADateRecordsItsEpisodes()
    {
        using var db = await WithEntryAsync(WatchStatus.PlanToWatch, 0);

        var records = await RecordsOfAsync(db, Completing(LongAgo));

        Assert.Equal(["Episode 12 (0)", "Completed from PlanToWatch", "Finish date 2019-05-03"], records);
        await AssertOnlyTheFinishDateCountsItAsync(db);
    }

    [Fact]
    public async Task ACompletionAndAScoreAreOneEdit()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 11);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Completed, MyScore = 9 });

        Assert.Equal(["Episode 12 (11)", "Completed from Watching", "Score 9"], records);
    }

    // --- The last episode ----------------------------------------------------------------------

    [Theory]
    [InlineData(WatchStatus.Watching, "Completed from Watching")]
    [InlineData(WatchStatus.OnHold, "Completed from OnHold")]
    [InlineData(WatchStatus.PlanToWatch, "Completed from PlanToWatch")]
    [InlineData(WatchStatus.Dropped, "Completed from Dropped")]
    public async Task ACompletionNamesTheStatusBeforeItHoweverItIsReached(WatchStatus before, string completed)
    {
        using var counted = await WithEntryAsync(before, 11);
        using var chosen = await WithEntryAsync(before, 11);

        Assert.Equal(["Episode 12 (11)", completed], await RecordsOfAsync(counted, new() { EpisodesWatched = 12 }));
        Assert.Equal(["Episode 12 (11)", completed], await RecordsOfAsync(chosen, new() { Status = WatchStatus.Completed }));
    }

    [Fact]
    public async Task TheLastEpisodeOfARewatchRecordsTheNewRewatchCount()
    {
        using var db = await WithEntryAsync(WatchStatus.Rewatching, 11, completedAt: LongAgo, rewatchCount: 1);

        var records = await RecordsOfAsync(db, new() { EpisodesWatched = 12 });

        Assert.Equal(["Episode 12 (11)", "Completed from Rewatching", "Rewatch count 2"], records);
    }

    [Fact]
    public async Task ARewatchCountTypedWithTheLastEpisodeIsRecordedOnceAsTyped()
    {
        using var db = await WithEntryAsync(WatchStatus.Rewatching, 11, completedAt: LongAgo, rewatchCount: 1);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Rewatching, EpisodesWatched = 12, RewatchCount = 3 });

        Assert.Equal(["Episode 12 (11)", "Completed from Rewatching", "Rewatch count 3"], records);
    }

    // --- A rewatch ended in the editor ---------------------------------------------------------

    [Theory]
    [InlineData(3)]
    [InlineData(0)] // the finish date is the first watch's, so it doesn't stand for this one
    public async Task ARewatchThatCountsRecordsTheEpisodesItFillsIn(int marked)
    {
        using var ticked = await WithEntryAsync(WatchStatus.Rewatching, marked, completedAt: LongAgo, rewatchCount: 1);
        using var typed = await WithEntryAsync(WatchStatus.Rewatching, marked, completedAt: LongAgo, rewatchCount: 1);
        string[] expected = [$"Episode 12 ({marked})", "Completed from Rewatching", "Rewatch count 2"];

        Assert.Equal(expected, await RecordsOfAsync(ticked, new() { Status = WatchStatus.Completed, CountsAsRewatch = true }));
        Assert.Equal(expected, await RecordsOfAsync(typed, new() { Status = WatchStatus.Completed, CountsAsRewatch = false, RewatchCount = 2 }));
    }

    // For a first watch an empty finish date says that I don't know when. A rewatch is never
    // asked, so there it is only the first watch's date being cleared.
    [Fact]
    public async Task ClearingTheFinishDateWithARewatchKeepsItsEpisodesInTheLog()
    {
        using var rewatching = await WithEntryAsync(WatchStatus.Rewatching, 3, completedAt: LongAgo, rewatchCount: 1);
        using var setAside = await WithEntryAsync(WatchStatus.OnHold, 3, completedAt: LongAgo, rewatchCount: 1);
        using var firstWatch = await WithEntryAsync(WatchStatus.Watching, 3, completedAt: LongAgo);

        Assert.Equal(
            ["Episode 12 (3)", "Completed from Rewatching", "Finish date cleared", "Rewatch count 2"],
            await RecordsOfAsync(rewatching, new() { Status = WatchStatus.Completed, CountsAsRewatch = true, CompletedAt = null }));
        Assert.Equal(
            ["Episode 12 (3)", "Completed from OnHold", "Finish date cleared", "Rewatch count 2"],
            await RecordsOfAsync(setAside, new() { Status = WatchStatus.Completed, RewatchCount = 2, CompletedAt = null }));
        Assert.Equal(["Completed from Watching (3)", "Finish date cleared"], await RecordsOfAsync(firstWatch, Completing(null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(8)] // typed in the same save
    public async Task ARewatchThatDoesntCountRecordsNoneOfThem(int? typed)
    {
        using var db = await WithEntryAsync(WatchStatus.Rewatching, 3, completedAt: LongAgo, rewatchCount: 1);

        var records = await RecordsOfAsync(
            db, new() { Status = WatchStatus.Completed, EpisodesWatched = typed, CountsAsRewatch = false });

        Assert.Equal(["Completed from Rewatching (3)"], records);
        Assert.Equal(1, (await db.UserAnimeEntries.SingleAsync()).RewatchCount);
    }

    // On hold or Dropped with a finish date it is a rewatch too.
    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task ARewatchISetAsideRecordsThemOnlyWhereItCounts(WatchStatus status)
    {
        using var left = await WithEntryAsync(status, 5, completedAt: LongAgo, rewatchCount: 1);
        using var raised = await WithEntryAsync(status, 5, completedAt: LongAgo, rewatchCount: 1);

        Assert.Equal([$"Completed from {status} (5)"], await RecordsOfAsync(left, new() { Status = WatchStatus.Completed }));
        Assert.Equal(
            ["Episode 12 (5)", $"Completed from {status}", "Rewatch count 2"],
            await RecordsOfAsync(raised, new() { Status = WatchStatus.Completed, RewatchCount = 2 }));
    }

    // --- Choosing Rewatching -------------------------------------------------------------------

    [Theory]
    [InlineData(12, 3)]
    [InlineData(0, 3)]
    public async Task ChoosingRewatchingUsesNoCountTypedWithIt(int before, int typed)
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, before, rewatchCount: 1);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Rewatching, EpisodesWatched = typed });

        Assert.Equal(["Completed -> Rewatching"], records);
        var entry = await db.UserAnimeEntries.SingleAsync();
        Assert.Equal((WatchStatus.Rewatching, 0, (DateOnly?)null), (entry.Status, entry.EpisodesWatched, entry.StartedAt));
    }

    // --- Adding an anime -----------------------------------------------------------------------

    [Fact]
    public async Task AddingAsWatchingRecordsTheCountTyped()
    {
        using var chosen = await WithNoEntryAsync();
        using var raised = await WithNoEntryAsync();
        using var atNone = await WithNoEntryAsync();

        Assert.Equal(
            ["Added as Watching", "Episode 5 (0)"],
            await RecordsOfAsync(chosen, new() { Status = WatchStatus.Watching, EpisodesWatched = 5, MyScore = 7, StartedAt = LongAgo }));
        Assert.Equal(["Added as Watching", "Episode 5 (0)"], await RecordsOfAsync(raised, new() { EpisodesWatched = 5 }));
        Assert.Equal(["Added as Watching"], await RecordsOfAsync(atNone, new() { Status = WatchStatus.Watching }));
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    [InlineData(WatchStatus.PlanToWatch)]
    public async Task AddingWithAnyOtherStatusRecordsTheAdditionAlone(WatchStatus status)
    {
        using var db = await WithNoEntryAsync();

        var records = await RecordsOfAsync(db, new() { Status = status, EpisodesWatched = 5 });

        Assert.Equal([$"Added as {status}"], records);
        Assert.Equal(5, (await db.UserAnimeEntries.SingleAsync()).EpisodesWatched);
    }

    [Fact]
    public async Task AddingAsCompletedTodayRecordsItsEpisodes()
    {
        using var chosen = await WithNoEntryAsync();
        using var dated = await WithNoEntryAsync();
        using var typed = await WithNoEntryAsync();
        string[] expected = ["Added as Completed", "Episode 12 (0)"];

        Assert.Equal(expected, await RecordsOfAsync(chosen, new() { Status = WatchStatus.Completed }));
        Assert.Equal(expected, await RecordsOfAsync(dated, Completing(LocalDayKit.Day)));
        Assert.Equal(expected, await RecordsOfAsync(typed, new() { EpisodesWatched = 12 }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the full count typed instead
    public async Task AddingAsCompletedWithAnotherDateOrNoneRecordsTheAdditionAlone(bool typed)
    {
        using var dated = await WithNoEntryAsync();
        using var unknown = await WithNoEntryAsync();
        UserAnimeEntryEditRequest Request(DateOnly? finished) =>
            typed ? new() { EpisodesWatched = 12, CompletedAt = finished } : Completing(finished);

        Assert.Equal(["Added as Completed"], await RecordsOfAsync(dated, Request(LongAgo)));
        Assert.Equal(["Added as Completed"], await RecordsOfAsync(unknown, Request(null)));

        Assert.Equal(LongAgo, (await dated.UserAnimeEntries.SingleAsync()).CompletedAt);
        await AssertOnlyTheFinishDateCountsItAsync(dated);
        await AssertOnlyTheFinishDateCountsItAsync(unknown);
    }

    // The log holds no episode of it and not the watch that ended then, so the finish date
    // counts it whole, and nothing does without one.
    private static async Task AssertOnlyTheFinishDateCountsItAsync(AnimeTrackerDbContext db)
    {
        var watched = WatchedEpisodes.From(await LogAsync(db), new BroadcastLocalTimeConverter());

        Assert.Empty(watched.Counted);
        Assert.False(watched.HoldsWatchEnding(1, LongAgo));
    }

    // --- Save in the completion prompt (design D13) --------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingTheSameScoreInThePromptIsRecordedAndNothingElse(bool pending)
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, Total, myScore: 8);
        var heldAt = LocalDayKit.JustAfterMidnight.AddDays(-1);
        var entry = await db.UserAnimeEntries.SingleAsync();
        (entry.PendingSync, entry.HeldForReviewAt) = (pending, heldAt);
        await db.SaveChangesAsync();

        var records = await RecordsOfAsync(db, new() { MyScore = 8, ScoresCompletion = true });

        Assert.Equal(["Score 8"], records);
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        Assert.Equal((8, pending, heldAt), (stored.MyScore, stored.PendingSync, stored.HeldForReviewAt));
        Assert.Empty(_syncs.Scheduled);
    }

    [Fact]
    public async Task ANewScoreInThePromptIsRecordedOnceAndSent()
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, Total, myScore: 8);

        var records = await RecordsOfAsync(db, new() { MyScore = 9, ScoresCompletion = true });

        Assert.Equal(["Score 9"], records);
        Assert.True((await db.UserAnimeEntries.AsNoTracking().SingleAsync()).PendingSync);
        Assert.Equal([1], _syncs.Scheduled);
    }

    [Fact]
    public async Task NoScoreInThePromptIsRecordedOnlyWhereThereWasOne()
    {
        using var unscored = await WithEntryAsync(WatchStatus.Completed, Total);
        using var scored = await WithEntryAsync(WatchStatus.Completed, Total, myScore: 8);

        Assert.Empty(await RecordsOfAsync(unscored, new() { MyScore = 0, ScoresCompletion = true }));
        Assert.Equal(["Score cleared"], await RecordsOfAsync(scored, new() { MyScore = 0, ScoresCompletion = true }));
    }

    private sealed class RecordingSyncScheduler : IEntrySyncScheduler
    {
        public List<int> Scheduled { get; } = [];
        public void ScheduleSync(int animeId) => Scheduled.Add(animeId);
    }

    private sealed class FakeNewEntryRefreshTrigger : INewEntryRefreshTrigger
    {
        public void Enqueue(int animeId) { }
        public Task<IReadOnlyList<int>> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class FakeServiceScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new NotImplementedException();
    }

    private sealed class FakeEpisodeScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult<int?>(null);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
