using AnimeTracker.Api.Controllers;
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
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// When an anime can be Watching, and what raising the count of one I had set aside makes it
// (list-editing "An anime I finished can't be set to Watching", "Raising progress resumes an
// entry" and "Entering Rewatching restarts progress"; fix-log-records-rewatches-and-undo design
// D4, D8). It is 21 September 2026. Every anime has 12 episodes and has aired in full where a
// test says nothing else. Records are written as their text, with the count before them in
// brackets where they hold one.
public class UserAnimeEntryEditServiceWatchingOrRewatchingTests
{
    // Not 1, so that a message that named it would show.
    private const int AnimeId = 4711;
    private const string Refusal =
        "This anime has a finish date, so it can't be set to Watching. Choose Rewatching, or clear the finish date.";

    private static readonly DateOnly LongAgo = new(2019, 5, 3);
    private static readonly DateTimeOffset Now = LocalDayKit.JustAfterMidnight;

    private readonly RecordingSyncScheduler _syncs = new();

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private UserAnimeEntryEditService CreateService(AnimeTrackerDbContext db, int? airedSoFar, DateTimeOffset? at = null) =>
        new(
            db,
            _syncs,
            new FakeEpisodeScheduleService(airedSoFar),
            new FakeNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            new BroadcastLocalTimeConverter(),
            new FakeServiceScopeFactory(),
            NullLogger<UserAnimeEntryEditService>.Instance,
            new SettableClock(at ?? Now));

    private static async Task<AnimeTrackerDbContext> WithAnimeAsync(string airingStatus = "finished_airing", int? totalEpisodes = 12)
    {
        var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = AnimeId, Title = "Anime", TotalEpisodes = totalEpisodes, AiringStatus = airingStatus });
        await db.SaveChangesAsync();
        return db;
    }

    // An entry with a rewatch behind it already, and with the status changes the log has of it.
    private static async Task<AnimeTrackerDbContext> WithEntryAsync(
        WatchStatus status, int episodesWatched, DateOnly? completedAt = null, string airingStatus = "finished_airing",
        int? totalEpisodes = 12, int rewatchCount = 1, params string[] log)
    {
        var db = await WithAnimeAsync(airingStatus, totalEpisodes);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = AnimeId, Status = status, EpisodesWatched = episodesWatched, CompletedAt = completedAt, RewatchCount = rewatchCount,
            StartedAt = new DateOnly(2019, 4, 1), MyScore = 8,
        });
        for (var i = 0; i < log.Length; i++)
            db.ActivityLogs.Add(new ActivityLog
            {
                AnimeId = AnimeId, Timestamp = Now.AddDays(i - log.Length), ChangeType = ActivityChangeType.StatusChanged, ChangeDetail = log[i],
            });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<List<ActivityLog>> LogAsync(AnimeTrackerDbContext db) =>
        await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Timestamp).ThenBy(l => l.Id).ToListAsync();

    // What the edit recorded, in the order it was stored.
    private async Task<List<string>> RecordsOfAsync(AnimeTrackerDbContext db, UserAnimeEntryEditRequest request, int? airedSoFar = null)
    {
        await CreateService(db, airedSoFar).UpdateEntryAsync(AnimeId, request);
        return (await LogAsync(db))
            .Where(l => l.Timestamp == Now)
            .Select(l => l.PreviousEpisodesWatched is { } previous ? $"{l.ChangeDetail} ({previous})" : l.ChangeDetail!)
            .ToList();
    }

    private static async Task<UserAnimeEntry> EntryAsync(AnimeTrackerDbContext db) => await db.UserAnimeEntries.AsNoTracking().SingleAsync();

    private static async Task AssertEntryAsync(
        AnimeTrackerDbContext db, WatchStatus status, int episodesWatched, DateOnly? completedAt = null, int rewatchCount = 1)
    {
        var entry = await EntryAsync(db);
        Assert.Equal(
            (status, episodesWatched, completedAt, rewatchCount),
            (entry.Status, entry.EpisodesWatched, entry.CompletedAt, entry.RewatchCount));
        // No edit of these says anything of the other two.
        Assert.Equal((new DateOnly(2019, 4, 1), 8), (entry.StartedAt, entry.MyScore));
    }

    private async Task AssertRefusedAsync(AnimeTrackerDbContext db, UserAnimeEntryEditRequest request, int? airedSoFar = null)
    {
        db.ChangeTracker.Clear();
        var before = EntrySnapshot.Of(await EntryAsync(db));
        var log = (await LogAsync(db)).Count;

        var refusal = await Assert.ThrowsAnyAsync<EntryEditRejectedException>(
            () => CreateService(db, airedSoFar).UpdateEntryAsync(AnimeId, request));

        Assert.Equal(Refusal, refusal.Message);
        Assert.Equal(before, EntrySnapshot.Of(await EntryAsync(db)));
        Assert.False((await EntryAsync(db)).PendingSync);
        Assert.Equal(log, (await LogAsync(db)).Count);
        Assert.Empty(_syncs.Scheduled);
    }

    // --- An anime I finished can't be set to Watching ------------------------------------------

    [Theory]
    [InlineData(WatchStatus.Completed, 12)]
    [InlineData(WatchStatus.Rewatching, 5)]
    [InlineData(WatchStatus.OnHold, 5)]
    [InlineData(WatchStatus.Dropped, 5)]
    [InlineData(WatchStatus.PlanToWatch, 0)]
    public async Task WithAFinishDateWatchingIsRefusedAndNothingChanges(WatchStatus status, int episodesWatched)
    {
        using var db = await WithEntryAsync(status, episodesWatched, LongAgo);

        await AssertRefusedAsync(db, new() { Status = WatchStatus.Watching });
        // With whatever else the save holds, the count of a rewatch raised included.
        await AssertRefusedAsync(db, new() { Status = WatchStatus.Watching, MyScore = 9, RewatchCount = 4, StartedAt = LongAgo });
        if (status != WatchStatus.PlanToWatch)
            await AssertRefusedAsync(db, new() { Status = WatchStatus.Watching, EpisodesWatched = 7 });
    }

    [Fact]
    public async Task ThePageGetsTheSentenceThatSaysWhy()
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, 12, LongAgo);

        var answer = await new EntriesController(CreateService(db, null))
            .UpdateEntry(AnimeId, new UserAnimeEntryEditRequest { Status = WatchStatus.Watching }, CancellationToken.None);

        var body = Assert.IsType<BadRequestObjectResult>(answer).Value!;
        Assert.Equal(Refusal, body.GetType().GetProperty("error")!.GetValue(body));
    }

    [Fact]
    public async Task ClearingTheFinishDateInTheSameSaveAllowsWatching()
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, 12, LongAgo);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Watching, CompletedAt = null });

        Assert.Equal(["Completed -> Watching", "Finish date cleared"], records);
        await AssertEntryAsync(db, WatchStatus.Watching, 12);
    }

    [Fact]
    public async Task AFinishDateGivenInTheSameSaveRulesWatchingOut()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 5);

        await AssertRefusedAsync(db, new() { Status = WatchStatus.Watching, CompletedAt = LongAgo });
    }

    [Theory]
    [InlineData("currently_airing", 13, 12)]
    [InlineData("currently_airing", null, 12)] // nobody knows how many there will be
    [InlineData("not_yet_aired", 12, null)] // all of them
    public async Task WithEpisodesToComeWatchingIsAllowed(string airingStatus, int? totalEpisodes, int? airedSoFar)
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 5, LongAgo, airingStatus, totalEpisodes);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Watching }, airedSoFar);

        Assert.Equal(["OnHold -> Watching"], records);
        await AssertEntryAsync(db, WatchStatus.Watching, 5, LongAgo);
    }

    // MyAnimeList still has it as airing weeks after its last episode.
    [Fact]
    public async Task TheLastEpisodeHavingAiredIsEnough()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 5, LongAgo, "currently_airing", totalEpisodes: 13);

        await AssertRefusedAsync(db, new() { Status = WatchStatus.Watching }, airedSoFar: 13);
    }

    [Fact]
    public async Task WithoutAFinishDateWatchingIsAllowed()
    {
        using var db = await WithEntryAsync(WatchStatus.Completed, 12);

        Assert.Equal(["Completed -> Watching"], await RecordsOfAsync(db, new() { Status = WatchStatus.Watching }));
        await AssertEntryAsync(db, WatchStatus.Watching, 12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the editor sends what its status control shows
    public async Task APlannedAnimeBecomesWatchingByItsCountAndKeepsTheDate(bool statusSent)
    {
        using var db = await WithEntryAsync(WatchStatus.PlanToWatch, 0, LongAgo);

        var records = await RecordsOfAsync(
            db, statusSent ? new() { EpisodesWatched = 1, Status = WatchStatus.Watching } : new() { EpisodesWatched = 1 });

        Assert.Equal(["Episode 1 (0)", "PlanToWatch -> Watching"], records);
        await AssertEntryAsync(db, WatchStatus.Watching, 1, LongAgo);
    }

    [Fact]
    public async Task AnAnimeAddedWithAFinishDateIsWatchingOnlyByItsCount()
    {
        using var refused = await WithAnimeAsync();
        using var added = await WithAnimeAsync();
        var service = CreateService(refused, null);

        await Assert.ThrowsAsync<WatchingNotPossibleWithFinishDateException>(
            () => service.UpdateEntryAsync(AnimeId, new() { Status = WatchStatus.Watching, CompletedAt = LongAgo }));
        var records = await RecordsOfAsync(added, new() { Status = WatchStatus.Watching, EpisodesWatched = 5, CompletedAt = LongAgo });

        Assert.Empty(await refused.UserAnimeEntries.AsNoTracking().ToListAsync());
        Assert.Equal(["Added as Watching", "Episode 5 (0)"], records);
        Assert.Equal(WatchStatus.Watching, (await EntryAsync(added)).Status);
    }

    [Fact]
    public async Task OneThatIsWatchingAlreadyStaysSo()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 5, LongAgo);
        using var given = await WithEntryAsync(WatchStatus.Watching, 5);

        Assert.Equal(["Episode 6 (5)"], await RecordsOfAsync(db, new() { Status = WatchStatus.Watching, EpisodesWatched = 6 }));
        Assert.Equal(["Finish date 2019-05-03"], await RecordsOfAsync(given, new() { CompletedAt = LongAgo }));

        await AssertEntryAsync(db, WatchStatus.Watching, 6, LongAgo);
        await AssertEntryAsync(given, WatchStatus.Watching, 5, LongAgo);
    }

    // "A completed entry re-opens when a new episode airs": it is Watching with a finish date then.
    [Fact]
    public async Task FinishingTheEpisodesAddedToAFinishedAnimeIsNoRewatch()
    {
        using var db = await WithEntryAsync(WatchStatus.Watching, 12, LongAgo, "currently_airing", totalEpisodes: 13);

        var records = await RecordsOfAsync(db, new() { EpisodesWatched = 13 }, airedSoFar: 13);

        Assert.Equal(["Episode 13 (12)", "Completed from Watching"], records);
        await AssertEntryAsync(db, WatchStatus.Completed, 13, LongAgo);
    }

    // --- Raising the count of a rewatch I had set aside ----------------------------------------

    // The rows send the count alone, and the editor sends what its status control shows with it.
    public static TheoryData<WatchStatus, WatchStatus?> SetAsideAndSent => new()
    {
        { WatchStatus.OnHold, null },
        { WatchStatus.OnHold, WatchStatus.Rewatching },
        { WatchStatus.Dropped, null },
        { WatchStatus.Dropped, WatchStatus.Rewatching },
    };

    private static UserAnimeEntryEditRequest Raise(int episodesWatched, WatchStatus? sent) =>
        sent is null ? new() { EpisodesWatched = episodesWatched } : new() { EpisodesWatched = episodesWatched, Status = sent };

    [Theory]
    [MemberData(nameof(SetAsideAndSent))]
    public async Task RaisingARewatchSetAsideMakesItRewatchingAtThatCount(WatchStatus status, WatchStatus? sent)
    {
        using var dated = await WithEntryAsync(status, 2, LongAgo);
        // Only the log knows this one, which was never counted as finished either.
        using var logged = await WithEntryAsync(status, 2, rewatchCount: 0, log: [$"Rewatching -> {status}"]);

        Assert.Equal(["Episode 3 (2)", $"{status} -> Rewatching"], await RecordsOfAsync(dated, Raise(3, sent)));
        Assert.Equal(["Episode 3 (2)", $"{status} -> Rewatching"], await RecordsOfAsync(logged, Raise(3, sent)));

        await AssertEntryAsync(dated, WatchStatus.Rewatching, 3, LongAgo);
        await AssertEntryAsync(logged, WatchStatus.Rewatching, 3, rewatchCount: 0);
    }

    [Fact]
    public async Task ItsRaiseCountsInTheCalendarAndGoesOnWithTheRewatchTheLogHas()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        db.ActivityLogs.AddRange(
            Record(-9, ActivityChangeType.StatusChanged, "Completed -> Rewatching"),
            Record(-8, ActivityChangeType.EpisodeIncremented, "Episode 2", 0),
            Record(-7, ActivityChangeType.StatusChanged, "Rewatching -> OnHold"));
        await db.SaveChangesAsync();

        await RecordsOfAsync(db, new() { EpisodesWatched = 3, Status = WatchStatus.Rewatching });

        var watched = WatchedEpisodes.From(await LogAsync(db), new BroadcastLocalTimeConverter());
        var then = LocalDayKit.Day.AddDays(-8);
        Assert.Equal(
            [new(AnimeId, 1, 1, then), new(AnimeId, 1, 2, then), new CountedEpisode(AnimeId, 1, 3, LocalDayKit.Day)], watched.Counted);

        static ActivityLog Record(int days, ActivityChangeType type, string detail, int? previous = null) => new()
        {
            AnimeId = AnimeId, Timestamp = Now.AddDays(days), ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous,
        };
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task AFirstWatchSetAsideBecomesWatching(WatchStatus status)
    {
        using var db = await WithEntryAsync(status, 2, log: [$"Watching -> {status}"]);

        Assert.Equal(["Episode 3 (2)", $"{status} -> Watching"], await RecordsOfAsync(db, new() { EpisodesWatched = 3 }));
        await AssertEntryAsync(db, WatchStatus.Watching, 3);
    }

    [Fact]
    public async Task OneWithEpisodesToComeBecomesWatching()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo, "currently_airing", totalEpisodes: 13);

        Assert.Equal(["Episode 3 (2)", "OnHold -> Watching"], await RecordsOfAsync(db, new() { EpisodesWatched = 3 }, airedSoFar: 12));
        await AssertEntryAsync(db, WatchStatus.Watching, 3, LongAgo);
    }

    // It has a finish date when the save is done, so it can't be Watching.
    [Theory]
    [MemberData(nameof(SetAsideAndSent))]
    public async Task AFinishDateGivenWithTheRaiseMakesItRewatchingToo(WatchStatus status, WatchStatus? sent)
    {
        using var db = await WithEntryAsync(status, 2, rewatchCount: 0, log: [$"Watching -> {status}"]);
        var raise = Raise(3, sent);
        raise.CompletedAt = LongAgo;

        Assert.Equal(["Episode 3 (2)", $"{status} -> Rewatching", "Finish date 2019-05-03"], await RecordsOfAsync(db, raise));
        await AssertEntryAsync(db, WatchStatus.Rewatching, 3, LongAgo, rewatchCount: 0);
    }

    // Whether it is a rewatch is asked of the entry as it was. It can be Watching then, when I say so.
    [Fact]
    public async Task ClearingTheFinishDateWithTheRaiseLeavesItARewatch()
    {
        using var rewatching = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        using var watching = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);

        await RecordsOfAsync(rewatching, new() { EpisodesWatched = 3, CompletedAt = null });
        await RecordsOfAsync(watching, new() { EpisodesWatched = 3, CompletedAt = null, Status = WatchStatus.Watching });

        await AssertEntryAsync(rewatching, WatchStatus.Rewatching, 3);
        await AssertEntryAsync(watching, WatchStatus.Watching, 3);
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)] // set back to what it was
    [InlineData(WatchStatus.Dropped)]
    public async Task TheStatusChosenWithTheRaiseIsKept(WatchStatus chosen)
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);

        await RecordsOfAsync(db, new() { EpisodesWatched = 3, Status = chosen });

        await AssertEntryAsync(db, chosen, 3, LongAgo);
    }

    // --- Reaching the end from there -----------------------------------------------------------

    [Theory]
    [InlineData(WatchStatus.OnHold, 11, null)]
    [InlineData(WatchStatus.OnHold, 11, WatchStatus.OnHold)] // what the editor shows at the full count
    [InlineData(WatchStatus.OnHold, 5, WatchStatus.Rewatching)]
    [InlineData(WatchStatus.Dropped, 8, null)]
    [InlineData(WatchStatus.Dropped, 0, WatchStatus.Dropped)]
    public async Task ReachingTheEndFinishesTheRewatch(WatchStatus status, int before, WatchStatus? sent)
    {
        using var dated = await WithEntryAsync(status, before, LongAgo);
        using var logged = await WithEntryAsync(status, before, rewatchCount: 0, log: [$"Rewatching -> {status}"]);

        Assert.Equal(
            [$"Episode 12 ({before})", $"{status} -> Rewatching", "Completed from Rewatching", "Rewatch count 2"],
            await RecordsOfAsync(dated, ToTheEnd(2)));
        Assert.Equal(
            [$"Episode 12 ({before})", $"{status} -> Rewatching", "Completed from Rewatching", "Rewatch count 1"],
            await RecordsOfAsync(logged, ToTheEnd(1)));

        await AssertEntryAsync(dated, WatchStatus.Completed, 12, LongAgo, rewatchCount: 2);
        await AssertEntryAsync(logged, WatchStatus.Completed, 12, rewatchCount: 1);
        var watched = WatchedEpisodes.From(await LogAsync(dated), new BroadcastLocalTimeConverter());
        Assert.Equal([new FinishedRewatch(AnimeId, LocalDayKit.Day)], watched.FinishedRewatches);
        Assert.Equal(12 - before, watched.Counted.Count(e => e.OnDay && e.Day == LocalDayKit.Day));

        // The editor, which sends a status, says it with the rewatch count.
        UserAnimeEntryEditRequest ToTheEnd(int rewatchCount) =>
            sent is null ? Raise(12, null) : new() { EpisodesWatched = 12, Status = sent, RewatchCount = rewatchCount };
    }

    [Fact]
    public async Task AFirstWatchSetAsideIsCompletedAsOne()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 11, log: ["Watching -> OnHold"]);

        Assert.Equal(["Episode 12 (11)", "Completed from OnHold"], await RecordsOfAsync(db, new() { EpisodesWatched = 12 }));
        await AssertEntryAsync(db, WatchStatus.Completed, 12, LocalDayKit.Day);
    }

    // --- Choosing Rewatching -------------------------------------------------------------------

    [Theory]
    [InlineData(WatchStatus.OnHold, 5, null)]
    [InlineData(WatchStatus.OnHold, 5, 5)]
    [InlineData(WatchStatus.Dropped, 5, 3)] // lowered, which picks nothing up
    [InlineData(WatchStatus.Watching, 5, 7)]
    [InlineData(WatchStatus.PlanToWatch, 0, 7)]
    [InlineData(WatchStatus.Completed, 12, 7)]
    public async Task ChoosingRewatchingStartsOverAndUsesNoCount(WatchStatus status, int before, int? typed)
    {
        using var db = await WithEntryAsync(status, before, LongAgo);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Rewatching, EpisodesWatched = typed });

        Assert.Equal([$"{status} -> Rewatching"], records);
        await AssertEntryAsync(db, WatchStatus.Rewatching, 0, LongAgo);
    }

    // Nothing says that this one was a rewatch when I set it aside, so there is none to pick up.
    [Fact]
    public async Task ARewatchTheAppDoesntKnowOfStartsOverToo()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 5, log: ["Watching -> OnHold"]);

        Assert.Equal(["OnHold -> Rewatching"], await RecordsOfAsync(db, new() { Status = WatchStatus.Rewatching, EpisodesWatched = 7 }));
        await AssertEntryAsync(db, WatchStatus.Rewatching, 0);
    }

    [Fact]
    public async Task AFinishDateGivenInTheSameSaveAllowsRewatching()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, 5, rewatchCount: 0);
        using var without = await WithEntryAsync(WatchStatus.OnHold, 5, rewatchCount: 0);

        var records = await RecordsOfAsync(db, new() { Status = WatchStatus.Rewatching, CompletedAt = LongAgo });

        Assert.Equal(["OnHold -> Rewatching", "Finish date 2019-05-03"], records);
        await AssertEntryAsync(db, WatchStatus.Rewatching, 0, LongAgo, rewatchCount: 0);
        await Assert.ThrowsAsync<RewatchingNotEligibleException>(
            () => CreateService(without, null).UpdateEntryAsync(AnimeId, new() { Status = WatchStatus.Rewatching }));
    }

    [Theory]
    [InlineData("currently_airing", 13, 12)]
    [InlineData("not_yet_aired", 12, null)]
    public async Task ButNotBeforeItHasAiredInFull(string airingStatus, int totalEpisodes, int? airedSoFar)
    {
        using var db = await WithEntryAsync(WatchStatus.PlanToWatch, 0, null, airingStatus, totalEpisodes, rewatchCount: 0);

        await Assert.ThrowsAsync<RewatchingNotEligibleException>(() => CreateService(db, airedSoFar).UpdateEntryAsync(
            AnimeId, new() { Status = WatchStatus.Rewatching, CompletedAt = LongAgo }));
    }

    // --- "Add to watching" on the anime's page (anime-detail "Add-to-list action buttons") ------

    // All that the button sends.
    private static readonly UserAnimeEntryEditRequest PickUp = new() { PicksUpWatching = true };

    [Theory]
    [InlineData(WatchStatus.OnHold, 2)]
    [InlineData(WatchStatus.PlanToWatch, 0)]
    [InlineData(WatchStatus.PlanToWatch, 2)]
    [InlineData(WatchStatus.Dropped, 2)]
    public async Task AddToWatchingMakesAnAnimeIFinishedRewatchingWhereItStands(WatchStatus status, int episodesWatched)
    {
        using var db = await WithEntryAsync(status, episodesWatched, LongAgo);

        Assert.Equal([$"{status} -> Rewatching"], await RecordsOfAsync(db, PickUp));

        await AssertEntryAsync(db, WatchStatus.Rewatching, episodesWatched, LongAgo);
        Assert.True((await EntryAsync(db)).PendingSync);
        Assert.Equal([AnimeId], _syncs.Scheduled);
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task ARewatchThatOnlyTheLogKnowsStaysOneAfterItAndWhenSetAsideAgain(WatchStatus status)
    {
        using var db = await WithEntryAsync(status, 2, rewatchCount: 0, log: ["Completed -> Rewatching", $"Rewatching -> {status}"]);

        Assert.Equal([$"{status} -> Rewatching"], await RecordsOfAsync(db, PickUp));
        await AssertEntryAsync(db, WatchStatus.Rewatching, 2, rewatchCount: 0);

        await EditAtAsync(db, Now.AddDays(1), new() { Status = status });
        Assert.Equal(WatchStatus.Rewatching, (await CreateService(db, null).GetResumeAsync(AnimeId)).Status);
        await EditAtAsync(db, Now.AddDays(2), PickUp);
        await AssertEntryAsync(db, WatchStatus.Rewatching, 2, rewatchCount: 0);
    }

    [Theory]
    [InlineData("currently_airing", 13, 12)]
    [InlineData("not_yet_aired", 12, null)] // no episode to watch, once or again
    public async Task AddToWatchingMakesOneWithEpisodesToComeWatching(string airingStatus, int totalEpisodes, int? airedSoFar)
    {
        foreach (var status in new[] { WatchStatus.OnHold, WatchStatus.PlanToWatch })
        {
            using var db = await WithEntryAsync(status, 2, LongAgo, airingStatus, totalEpisodes);

            Assert.Equal([$"{status} -> Watching"], await RecordsOfAsync(db, PickUp, airedSoFar));
            await AssertEntryAsync(db, WatchStatus.Watching, 2, LongAgo);
        }
    }

    [Theory]
    [InlineData(WatchStatus.OnHold, 2)]
    [InlineData(WatchStatus.PlanToWatch, 0)]
    public async Task AddToWatchingMakesAFirstWatchWatching(WatchStatus status, int episodesWatched)
    {
        using var db = await WithEntryAsync(status, episodesWatched, log: [$"Watching -> {status}"]);

        Assert.Equal([$"{status} -> Watching"], await RecordsOfAsync(db, PickUp));
        await AssertEntryAsync(db, WatchStatus.Watching, episodesWatched);
    }

    [Theory]
    [InlineData("finished_airing")]
    [InlineData("not_yet_aired")]
    public async Task AddToWatchingAddsAnAnimeAsWatching(string airingStatus)
    {
        using var db = await WithAnimeAsync(airingStatus);

        Assert.Equal(["Added as Watching"], await RecordsOfAsync(db, PickUp));

        var entry = await EntryAsync(db);
        Assert.Equal((WatchStatus.Watching, 0, null, null), (entry.Status, entry.EpisodesWatched, entry.StartedAt, entry.CompletedAt));
        Assert.Equal([AnimeId], _syncs.Scheduled);
    }

    // The page was out of date.
    [Theory]
    [InlineData(WatchStatus.Watching, 5)]
    [InlineData(WatchStatus.Rewatching, 5)]
    [InlineData(WatchStatus.Completed, 12)]
    public async Task AddToWatchingLeavesAnythingElseAsItIs(WatchStatus status, int episodesWatched)
    {
        using var dated = await WithEntryAsync(status, episodesWatched, LongAgo);
        using var undated = await WithEntryAsync(status, episodesWatched);

        Assert.Empty(await RecordsOfAsync(dated, PickUp));
        Assert.Empty(await RecordsOfAsync(undated, PickUp));

        await AssertEntryAsync(dated, status, episodesWatched, LongAgo);
        await AssertEntryAsync(undated, status, episodesWatched);
        Assert.Empty(_syncs.Scheduled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task NoOtherEditPicksAnAnimeUp(bool? picksUp)
    {
        foreach (var status in new[] { WatchStatus.PlanToWatch, WatchStatus.OnHold, WatchStatus.Dropped })
        {
            using var db = await WithEntryAsync(status, 2, LongAgo);

            Assert.Equal(["Rewatch count 2"], await RecordsOfAsync(db, new() { PicksUpWatching = picksUp, RewatchCount = 2 }));
            await AssertEntryAsync(db, status, 2, LongAgo, rewatchCount: 2);
        }
    }

    [Fact]
    public async Task BesideAStatusOrACountItDoesNothing()
    {
        using var watching = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        await AssertRefusedAsync(watching, new() { PicksUpWatching = true, Status = WatchStatus.Watching });

        using var rewatching = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        await RecordsOfAsync(rewatching, new() { PicksUpWatching = true, Status = WatchStatus.Rewatching });
        await AssertEntryAsync(rewatching, WatchStatus.Rewatching, 0, LongAgo);

        using var same = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        Assert.Empty(await RecordsOfAsync(same, new() { PicksUpWatching = true, Status = WatchStatus.OnHold }));

        using var lowered = await WithEntryAsync(WatchStatus.OnHold, 2, LongAgo);
        Assert.Equal(["Episode 1 (2)"], await RecordsOfAsync(lowered, new() { PicksUpWatching = true, EpisodesWatched = 1 }));

        using var raised = await WithEntryAsync(WatchStatus.PlanToWatch, 0, LongAgo);
        Assert.Equal(
            ["Episode 1 (0)", "PlanToWatch -> Watching"], await RecordsOfAsync(raised, new() { PicksUpWatching = true, EpisodesWatched = 1 }));
    }

    // With the two episodes before it in the log, or without.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIMarkAfterAddToWatchingCountsFromThere(bool begunInTheLog)
    {
        using var db = await WithEntryAsync(
            WatchStatus.OnHold, 2, LongAgo, log: begunInTheLog ? ["Completed -> Rewatching", "Rewatching -> OnHold"] : []);
        if (begunInTheLog)
        {
            db.ActivityLogs.Add(new ActivityLog
            {
                AnimeId = AnimeId, Timestamp = Now.AddDays(-2).AddMinutes(1), ChangeType = ActivityChangeType.EpisodeIncremented,
                ChangeDetail = "Episode 2", PreviousEpisodesWatched = 0,
            });
            await db.SaveChangesAsync();
        }
        var before = (await WatchedAsync(db)).Counted;
        Assert.Equal(begunInTheLog ? 2 : 0, before.Count);

        await EditAtAsync(db, Now, PickUp);
        Assert.Equal(before, (await WatchedAsync(db)).Counted);

        await EditAtAsync(db, Now.AddDays(1), new() { EpisodesWatched = 3 });
        var three = (await LogAsync(db))[^1];
        Assert.Equal(("Episode 3", 2), (three.ChangeDetail, three.PreviousEpisodesWatched));
        Assert.Equal([(3, LocalDayKit.Day.AddDays(1), true)], New(await WatchedAsync(db)));

        await EditAtAsync(db, Now.AddDays(2), new() { EpisodesWatched = 12, RewatchFinished = true });
        await AssertEntryAsync(db, WatchStatus.Completed, 12, LongAgo, rewatchCount: 2);
        var watched = await WatchedAsync(db);
        Assert.Equal(
            [(3, LocalDayKit.Day.AddDays(1), true), .. Enumerable.Range(4, 9).Select(e => (e, LocalDayKit.Day.AddDays(2), true))], New(watched));
        Assert.Equal([new FinishedRewatch(AnimeId, LocalDayKit.Day.AddDays(2))], watched.FinishedRewatches);
        Assert.Equal(1, watched.RewatchesInLog(AnimeId));

        IEnumerable<(int, DateOnly, bool)> New(WatchedEpisodes all) =>
            all.Counted.Except(before).OrderBy(e => e.Episode).Select(e => (e.Episode, e.Day, e.OnDay));
    }

    private Task EditAtAsync(AnimeTrackerDbContext db, DateTimeOffset at, UserAnimeEntryEditRequest request) =>
        CreateService(db, airedSoFar: null, at).UpdateEntryAsync(AnimeId, request);

    private static async Task<WatchedEpisodes> WatchedAsync(AnimeTrackerDbContext db) =>
        WatchedEpisodes.From(await LogAsync(db), new BroadcastLocalTimeConverter());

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

    private sealed class FakeEpisodeScheduleService(int? airedSoFar) : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(airedSoFar);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
