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
using AnimeTracker.Api.Tests.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// What ends a rewatch, and whether I finished it (list-editing "Watching a rewatch to the end counts
// it automatically", "Ending a rewatch early asks whether it counts" and "Reaching the end of a
// rewatch in a rush asks whether I finished it"; fix-log-records-rewatches-and-undo design D4, D10,
// D12). Every anime has 12 episodes and has aired in full, and its rewatch count is 1. The logs are
// made by the edits themselves. Records are written as their text, with the count before them in
// brackets where they hold one.
public class UserAnimeEntryEditServiceRewatchEndTests
{
    private static readonly DateOnly LongAgo = new(2019, 5, 3);

    // 20:00 on 21 September in the app's time zone.
    private static readonly DateTimeOffset Evening = AppTimeZoneKit.Utc("2026-09-21T20:00+03:00");
    private static readonly DateOnly Today = new(2026, 9, 21);

    private readonly string _database = Guid.NewGuid().ToString();
    private readonly RecordingSyncScheduler _syncs = new();

    // A context of its own for every edit, as every request has.
    private AnimeTrackerDbContext Open(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(_database).AddInterceptors(interceptors).Options);

    private UserAnimeEntryEditService ServiceOver(AnimeTrackerDbContext db, DateTimeOffset at) =>
        new(
            db,
            _syncs,
            new FakeEpisodeScheduleService(),
            new FakeNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            new BroadcastLocalTimeConverter(),
            new FakeServiceScopeFactory(),
            NullLogger<UserAnimeEntryEditService>.Instance,
            new SettableClock(at));

    // An entry at some count, which the log knows from yesterday.
    private async Task WithEntryAsync(WatchStatus status, int episodesWatched, DateOnly? completedAt = null, int? myScore = 8)
    {
        using var db = Open();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime", TotalEpisodes = 12, AiringStatus = "finished_airing" });
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Status = status, EpisodesWatched = episodesWatched, CompletedAt = completedAt, RewatchCount = 1, MyScore = myScore,
        });
        if (status is WatchStatus.Rewatching or WatchStatus.OnHold or WatchStatus.Dropped)
            await AddAsync(Evening.AddDays(-2), ActivityChangeType.StatusChanged, "Completed -> Rewatching");
        if (episodesWatched > 0)
            await AddAsync(Evening.AddDays(-1), ActivityChangeType.EpisodeIncremented, $"Episode {episodesWatched}", 0);
        if (status is WatchStatus.OnHold or WatchStatus.Dropped)
            await AddAsync(Evening.AddDays(-1).AddHours(1), ActivityChangeType.StatusChanged, $"Rewatching -> {status}");
        await db.SaveChangesAsync();

        async Task AddAsync(DateTimeOffset at, ActivityChangeType type, string detail, int? previous = null) =>
            await db.ActivityLogs.AddAsync(new()
            {
                AnimeId = 1, Timestamp = at, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous,
            });
    }

    private async Task<UserAnimeEntryDto> EditAsync(DateTimeOffset at, UserAnimeEntryEditRequest request)
    {
        using var db = Open();
        return await ServiceOver(db, at).UpdateEntryAsync(1, request);
    }

    private Task<UserAnimeEntryDto> CountAsync(DateTimeOffset at, int episodesWatched) => EditAsync(at, new() { EpisodesWatched = episodesWatched });

    // "+" from one count to another, some seconds apart. Gives the time of the last press.
    private async Task<DateTimeOffset> PressAsync(DateTimeOffset first, int from, int to, int seconds = 5)
    {
        for (var episode = from + 1; episode <= to; episode++)
            await CountAsync(first.AddSeconds((episode - from - 1) * seconds), episode);
        return first.AddSeconds((to - from - 1) * seconds);
    }

    // The edit is asked about, and changes nothing.
    private async Task<RewatchFinishedQuestionException> AskedAsync(DateTimeOffset at, UserAnimeEntryEditRequest request)
    {
        var before = await StoredAsync();
        var question = await Assert.ThrowsAsync<RewatchFinishedQuestionException>(() => EditAsync(at, request));
        Assert.Equal(before, await StoredAsync());
        return question;
    }

    // The same edit again with the answer, as the page sends it.
    private async Task<UserAnimeEntryDto> AnsweredAsync(DateTimeOffset at, bool finished, int secondsLater = 3)
    {
        var question = await AskedAsync(at, new() { EpisodesWatched = 12 });
        return await EditAsync(at.AddSeconds(secondsLater), new() { EpisodesWatched = 12, RewatchFinished = finished, AskedAt = question.AskedAt });
    }

    private async Task<List<ActivityLog>> LogAsync()
    {
        using var db = Open();
        return await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Timestamp).ThenBy(l => l.Id).ToListAsync();
    }

    private static string Text(ActivityLog l) => l.PreviousEpisodesWatched is { } previous ? $"{l.ChangeDetail} ({previous})" : l.ChangeDetail!;

    // The records since that evening began.
    private async Task<List<string>> TonightAsync() => (await LogAsync()).Where(l => l.Timestamp >= Evening.AddHours(-1)).Select(Text).ToList();

    private async Task<HashSet<Guid>> RememberedAsync()
    {
        using var db = Open();
        return await db.DeletedActivityLogs.Select(d => d.EventId).ToHashSetAsync();
    }

    // Everything an edit can touch, as text.
    private async Task<string> StoredAsync()
    {
        using var db = Open();
        var e = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        return $"{EntrySnapshot.Of(e)} {e.PendingSync} {e.HeldForReviewAt}; {string.Join(", ", (await LogAsync()).Select(l => $"{l.EventId} {Text(l)}"))}; "
            + $"{string.Join(", ", await RememberedAsync())}; {_syncs.Scheduled.Count}";
    }

    private static void AssertCompleted(UserAnimeEntryDto entry, int rewatchCount) =>
        Assert.Equal((WatchStatus.Completed, 12, rewatchCount), (entry.Status, entry.EpisodesWatched, entry.RewatchCount));

    private async Task<WatchedEpisodes> WatchedAsync() => WatchedEpisodes.From(await LogAsync(), new BroadcastLocalTimeConverter());

    private static List<(int Episode, DateOnly Day)> Days(WatchedEpisodes watched) =>
        watched.Counted.Where(e => e.OnDay).Select(e => (e.Episode, e.Day)).Order().ToList();

    private static IEnumerable<(int, DateOnly)> Episodes(int first, int last, DateOnly day) =>
        Enumerable.Range(first, last - first + 1).Select(e => (e, day));

    // --- The last episode on a row -------------------------------------------------------------

    [Fact]
    public async Task AtMyOwnPaceTheLastEpisodeFinishesTheRewatch()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 10, LongAgo);
        await CountAsync(Evening, 11);

        var saved = await CountAsync(Evening.AddMinutes(24), 12);

        AssertCompleted(saved, rewatchCount: 2);
        Assert.Equal((LongAgo, 8), (saved.CompletedAt, saved.MyScore));
        Assert.Equal(["Episode 11 (10)", "Episode 12 (11)", "Completed from Rewatching", "Rewatch count 2"], await TonightAsync());
    }

    [Fact]
    public async Task RacingToTheEndIsAskedAboutAndSavesNothing()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11);
        using (var db = Open())
        {
            // As it stands once MyAnimeList has it.
            (await db.UserAnimeEntries.SingleAsync()).PendingSync = false;
            await db.SaveChangesAsync();
        }

        // With what else such an edit could hold, too.
        var question = await AskedAsync(
            last.AddSeconds(5), new() { EpisodesWatched = 12, MyScore = 10, StartedAt = LongAgo, CompletedAt = Today });

        Assert.Equal((1, last.AddSeconds(5)), (question.RewatchCount, question.AskedAt));
        using var after = Open();
        var entry = await after.UserAnimeEntries.SingleAsync();
        Assert.Equal((WatchStatus.Rewatching, 11, false), (entry.Status, entry.EpisodesWatched, entry.PendingSync));
    }

    [Fact]
    public async Task YesFinishesItAndKeepsEveryEpisode()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11);

        var saved = await AnsweredAsync(last.AddSeconds(5), finished: true);

        AssertCompleted(saved, rewatchCount: 2);
        Assert.Equal(
            [.. Enumerable.Range(5, 8).Select(e => $"Episode {e} ({e - 1})"), "Completed from Rewatching", "Rewatch count 2"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
        var watched = await WatchedAsync();
        Assert.Equal([.. Episodes(1, 4, Today.AddDays(-1)), .. Episodes(5, 12, Today)], Days(watched));
        Assert.Equal([new FinishedRewatch(1, Today)], watched.FinishedRewatches);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(600)] // the box stood open for ten minutes
    public async Task NoTakesTheRunOutOfTheLogAndKeepsWhatWasMarkedBefore(int secondsLater)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var before = (await LogAsync()).Select(l => l.EventId).ToList();
        var last = await PressAsync(Evening, 4, 11);
        var run = (await LogAsync()).Select(l => l.EventId).Except(before).ToHashSet();
        Assert.Equal(7, run.Count);
        _syncs.Scheduled.Clear();

        var saved = await AnsweredAsync(last.AddSeconds(5), finished: false, secondsLater);

        AssertCompleted(saved, rewatchCount: 1);
        Assert.Equal((LongAgo, 8, true), (saved.CompletedAt, saved.MyScore, saved.PendingSync));
        Assert.Equal([1], _syncs.Scheduled);
        Assert.Equal(["Rewatching -> Completed (4)"], await TonightAsync());
        Assert.Equal(before, (await LogAsync()).Select(l => l.EventId).SkipLast(1));
        Assert.Equal(run, await RememberedAsync());
        var watched = await WatchedAsync();
        Assert.Equal([.. Episodes(1, 4, Today.AddDays(-1))], Days(watched));
        Assert.Equal((0, 0), (watched.FinishedRewatches.Count, watched.RewatchesInLog(1)));
    }

    // --- What is a rush ------------------------------------------------------------------------

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public async Task ARunGoesOnForAMinuteAfterEachRaise(int seconds, bool asks)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11, seconds: 60);

        if (asks)
            await AskedAsync(last.AddSeconds(seconds), new() { EpisodesWatched = 12 });
        else
            AssertCompleted(await CountAsync(last.AddSeconds(seconds), 12), rewatchCount: 2);
    }

    [Theory]
    [InlineData(7, true)] // five episodes
    [InlineData(8, false)] // four
    public async Task MoreThanFourEpisodesAreARush(int from, bool asks)
    {
        await WithEntryAsync(WatchStatus.Rewatching, from, LongAgo);
        var last = await PressAsync(Evening, from, 11);

        if (asks)
            await AskedAsync(last.AddSeconds(5), new() { EpisodesWatched = 12 });
        else
            AssertCompleted(await CountAsync(last.AddSeconds(5), 12), rewatchCount: 2);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    [InlineData(9, false)]
    public async Task ATypedCountIsOneRaise(int from, bool asks)
    {
        await WithEntryAsync(WatchStatus.Rewatching, from, LongAgo);

        if (!asks)
        {
            AssertCompleted(await CountAsync(Evening, 12), rewatchCount: 2);
            return;
        }

        AssertCompleted(await AnsweredAsync(Evening, finished: false), rewatchCount: 1);
        Assert.Equal([$"Rewatching -> Completed ({from})"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
    }

    [Fact]
    public async Task ATypedCountGoesOnWithTheQuickPressesBeforeIt()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 6, LongAgo);
        var last = await PressAsync(Evening, 6, 9);

        await AnsweredAsync(last.AddSeconds(20), finished: false);

        Assert.Equal(["Rewatching -> Completed (6)"], await TonightAsync());
        Assert.Equal(3, (await RememberedAsync()).Count);
    }

    [Fact]
    public async Task ATypedCountLongAfterThemIsARaiseOfItsOwn()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 7);

        await AnsweredAsync(last.AddSeconds(61), finished: false);

        Assert.Equal(["Episode 5 (4)", "Episode 6 (5)", "Episode 7 (6)", "Rewatching -> Completed (7)"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
    }

    // The pause decides where the run begins, and only what is after it goes.
    [Fact]
    public async Task APauseInBetweenBeginsTheRunAnew()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 7);
        last = await PressAsync(last.AddSeconds(61), 7, 11);

        await AnsweredAsync(last.AddSeconds(5), finished: false);

        Assert.Equal(["Episode 5 (4)", "Episode 6 (5)", "Episode 7 (6)", "Rewatching -> Completed (7)"], await TonightAsync());
        Assert.Equal(4, (await RememberedAsync()).Count);
    }

    // The last one left four episodes, whatever came before the pause.
    [Fact]
    public async Task AFewEpisodesAfterAPauseAreNoRush()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 0, LongAgo);
        var last = await PressAsync(Evening, 0, 8);
        last = await PressAsync(last.AddSeconds(61), 8, 11);

        AssertCompleted(await CountAsync(last.AddSeconds(5), 12), rewatchCount: 2);
    }

    // It took the last press back, which was gone before the answer.
    [Fact]
    public async Task ALoweringInsideTheRunLeavesNothingBehind()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11);
        await CountAsync(last.AddSeconds(5), 10);
        await CountAsync(last.AddSeconds(10), 11);

        await AnsweredAsync(last.AddSeconds(15), finished: false);

        Assert.Equal(["Rewatching -> Completed (4)"], await TonightAsync());
        Assert.Equal(8, (await RememberedAsync()).Count);
        Assert.Equal([.. Episodes(1, 4, Today.AddDays(-1))], Days(await WatchedAsync()));
    }

    // Marked, taken back and marked again, they are the same three episodes.
    [Fact]
    public async Task EpisodesMarkedTwiceInTheRunAreCountedOnce()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 9, LongAgo);
        int[] counts = [10, 9, 10, 9, 10, 11];
        for (var i = 0; i < counts.Length; i++)
            await CountAsync(Evening.AddSeconds(5 * i), counts[i]);

        AssertCompleted(await CountAsync(Evening.AddSeconds(30), 12), rewatchCount: 2);
    }

    // Lowering the count below where I began took all of the run back, and what it went below that
    // stays.
    [Fact]
    public async Task ALoweringBelowTheRunStaysAndTheRunBeginsAfterIt()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 9, LongAgo);
        await PressAsync(Evening, 9, 11);
        await CountAsync(Evening.AddSeconds(10), 5);

        await AnsweredAsync(Evening.AddSeconds(15), finished: false);

        Assert.Equal(["Episode 5 (9)", "Rewatching -> Completed (5)"], await TonightAsync());
        Assert.Equal(2, (await RememberedAsync()).Count);
        Assert.Equal([.. Episodes(1, 5, Today.AddDays(-1))], Days(await WatchedAsync()));
    }

    // What I marked of another anime meanwhile is no part of it.
    [Fact]
    public async Task AnotherAnimeInBetweenIsLeftAlone()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 8, LongAgo);
        using (var db = Open())
        {
            db.ActivityLogs.Add(new()
            {
                AnimeId = 2, Timestamp = Evening.AddSeconds(-5), ChangeType = ActivityChangeType.EpisodeIncremented,
                ChangeDetail = "Episode 5", PreviousEpisodesWatched = 0,
            });
            await db.SaveChangesAsync();
        }
        var last = await PressAsync(Evening, 8, 11);

        AssertCompleted(await CountAsync(last.AddSeconds(5), 12), rewatchCount: 2);
    }

    // Two tabs can log the same press twice.
    [Fact]
    public async Task APressLoggedTwiceGoesTwice()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        await CountAsync(Evening, 5);
        using (var db = Open())
        {
            db.ActivityLogs.Add(new()
            {
                AnimeId = 1, Timestamp = Evening.AddMilliseconds(40), ChangeType = ActivityChangeType.EpisodeIncremented,
                ChangeDetail = "Episode 5", PreviousEpisodesWatched = 4,
            });
            await db.SaveChangesAsync();
        }
        var last = await PressAsync(Evening.AddSeconds(5), 5, 11);

        await AnsweredAsync(last.AddSeconds(5), finished: false);

        Assert.Equal(["Rewatching -> Completed (4)"], await TonightAsync());
        Assert.Equal(8, (await RememberedAsync()).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunOverMidnightIsOneRun(bool finished)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        await CountAsync(Evening, 5); // the same day, hours before
        var last = await PressAsync(AppTimeZoneKit.Utc("2026-09-21T23:59:45+03:00"), 5, 11); // 8 and later on the next day

        var saved = await AnsweredAsync(last.AddSeconds(5), finished);

        AssertCompleted(saved, rewatchCount: finished ? 2 : 1);
        var tomorrow = Today.AddDays(1);
        Assert.Equal(
            finished
                ? [.. Episodes(1, 4, Today.AddDays(-1)), .. Episodes(5, 8, Today), .. Episodes(9, 12, tomorrow)]
                : [.. Episodes(1, 4, Today.AddDays(-1)), .. Episodes(5, 5, Today)],
            Days(await WatchedAsync()));
    }

    // A rewatch raced to its end, and the next one raced through right after it.
    [Fact]
    public async Task ARunBeginsNoEarlierThanItsRewatch()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 9, LongAgo);
        var last = await PressAsync(Evening, 9, 12);
        await EditAsync(last.AddSeconds(5), new() { Status = WatchStatus.Rewatching });
        var finished = await TonightAsync();
        last = await PressAsync(last.AddSeconds(10), 0, 11);

        AssertCompleted(await AnsweredAsync(last.AddSeconds(5), finished: false), rewatchCount: 2);

        Assert.Equal([.. finished, "Rewatching -> Completed (0)"], await TonightAsync());
        Assert.Equal([new FinishedRewatch(1, Today)], (await WatchedAsync()).FinishedRewatches);
    }

    [Fact]
    public async Task AFirstWatchIsNeverAskedAbout()
    {
        await WithEntryAsync(WatchStatus.Watching, 4);
        var last = await PressAsync(Evening, 4, 11);

        var saved = await CountAsync(last.AddSeconds(5), 12);

        AssertCompleted(saved, rewatchCount: 1);
        Assert.Equal(Today, saved.CompletedAt);
        Assert.Equal("Completed from Watching", (await TonightAsync())[^1]);
    }

    [Fact]
    public async Task ACountThatCantBeSavedIsRefusedRatherThanAskedAbout()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);

        await Assert.ThrowsAsync<EntryEditRejectedException>(() => CountAsync(Evening, 13));
    }

    // --- One I had set aside -------------------------------------------------------------------

    [Theory]
    [InlineData(WatchStatus.OnHold, true)]
    [InlineData(WatchStatus.Dropped, true)]
    [InlineData(WatchStatus.OnHold, false)] // only the log knows it as a rewatch
    [InlineData(WatchStatus.Dropped, false)]
    public async Task RacingFromOnHoldOrDroppedIsAskedAboutToo(WatchStatus status, bool dated)
    {
        await WithEntryAsync(status, 4, dated ? LongAgo : null);
        var last = await PressAsync(Evening, 4, 11);

        var saved = await AnsweredAsync(last.AddSeconds(5), finished: false);

        AssertCompleted(saved, rewatchCount: 1);
        Assert.Equal(dated ? LongAgo : null, saved.CompletedAt);
        // The status did change, and stays in the log.
        Assert.Equal([$"{status} -> Rewatching", "Rewatching -> Completed (4)"], await TonightAsync());
        Assert.Equal(7, (await RememberedAsync()).Count);
        Assert.Equal([.. Episodes(1, 4, Today.AddDays(-1))], Days(await WatchedAsync()));
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task ACountTypedToTheEndFromThereNamesThatStatus(WatchStatus status)
    {
        await WithEntryAsync(status, 5, LongAgo);

        AssertCompleted(await AnsweredAsync(Evening, finished: false), rewatchCount: 1);

        Assert.Equal([$"{status} -> Completed (5)"], await TonightAsync());
        var watched = await WatchedAsync();
        Assert.Equal([.. Episodes(1, 5, Today.AddDays(-1))], Days(watched));
        Assert.Equal((0, 0), (watched.FinishedRewatches.Count, watched.RewatchesInLog(1)));
    }

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task ACountTypedToTheEndFromThereIsFinishedWithAYes(WatchStatus status)
    {
        await WithEntryAsync(status, 5, LongAgo);

        AssertCompleted(await AnsweredAsync(Evening, finished: true), rewatchCount: 2);

        Assert.Equal(["Episode 12 (5)", $"{status} -> Rewatching", "Completed from Rewatching", "Rewatch count 2"], await TonightAsync());
    }

    // "Add to watching" raises nothing, so what follows it is a run of its own.
    [Theory]
    [InlineData(4, true)]
    [InlineData(8, false)]
    public async Task ARunAfterAddToWatchingBeginsThere(int from, bool asks)
    {
        await WithEntryAsync(WatchStatus.OnHold, from, LongAgo);
        await EditAsync(Evening, new() { PicksUpWatching = true });
        var last = await PressAsync(Evening.AddSeconds(5), from, 11);

        if (!asks)
        {
            AssertCompleted(await CountAsync(last.AddSeconds(5), 12), rewatchCount: 2);
            return;
        }

        AssertCompleted(await AnsweredAsync(last.AddSeconds(5), finished: false), rewatchCount: 1);
        Assert.Equal(["OnHold -> Rewatching", "Rewatching -> Completed (4)"], await TonightAsync());
        Assert.Equal([.. Episodes(1, 4, Today.AddDays(-1))], Days(await WatchedAsync()));
    }

    // --- The answer ----------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ASecondAnswerChangesNothing(bool first, bool second)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11);
        await AnsweredAsync(last.AddSeconds(5), first);
        var stored = await StoredAsync();

        AssertCompleted(
            await EditAsync(last.AddSeconds(9), new() { EpisodesWatched = 12, RewatchFinished = second, AskedAt = last.AddSeconds(5) }),
            rewatchCount: first ? 2 : 1);

        Assert.Equal(stored, await StoredAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerSaysNothingWhereNoRewatchEnds(bool answer)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        await PressAsync(Evening, 4, 6);

        var saved = await EditAsync(Evening.AddSeconds(10), new() { EpisodesWatched = 7, RewatchFinished = answer });

        Assert.Equal((WatchStatus.Rewatching, 7, 1), (saved.Status, saved.EpisodesWatched, saved.RewatchCount));
        Assert.Equal(["Episode 5 (4)", "Episode 6 (5)", "Episode 7 (6)"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerSaysNothingOfAFirstWatch(bool answer)
    {
        await WithEntryAsync(WatchStatus.Watching, 10);
        await CountAsync(Evening, 11);

        AssertCompleted(await EditAsync(Evening.AddSeconds(5), new() { EpisodesWatched = 12, RewatchFinished = answer }), rewatchCount: 1);

        Assert.Equal(["Episode 11 (10)", "Episode 12 (11)", "Completed from Watching"], await TonightAsync());
    }

    // --- In the editor -------------------------------------------------------------------------

    public static TheoryData<WatchStatus, UserAnimeEntryEditRequest> WaysToEndItInTheEditor()
    {
        var ways = new TheoryData<WatchStatus, UserAnimeEntryEditRequest>();
        foreach (var before in new[] { WatchStatus.Rewatching, WatchStatus.OnHold, WatchStatus.Dropped })
        {
            ways.Add(before, new() { Status = WatchStatus.Completed });
            ways.Add(before, new() { Status = WatchStatus.Completed, EpisodesWatched = 9 });
            ways.Add(before, new() { Status = before, EpisodesWatched = 12 }); // the last episode typed
        }
        return ways;
    }

    [Theory]
    [MemberData(nameof(WaysToEndItInTheEditor))]
    public async Task LeavingTheRewatchCountIsBackingOut(WatchStatus before, UserAnimeEntryEditRequest request)
    {
        await WithEntryAsync(before, 6, LongAgo);

        AssertCompleted(await EditAsync(Evening, request), rewatchCount: 1);

        Assert.Equal([$"{before} -> Completed (6)"], await TonightAsync());
        Assert.Equal([.. Episodes(1, 6, Today.AddDays(-1))], Days(await WatchedAsync()));
    }

    [Theory]
    [MemberData(nameof(WaysToEndItInTheEditor))]
    public async Task RaisingTheRewatchCountIsFinishing(WatchStatus before, UserAnimeEntryEditRequest request)
    {
        await WithEntryAsync(before, 6, LongAgo);

        request.RewatchCount = 3;
        AssertCompleted(await EditAsync(Evening, request), rewatchCount: 3);

        string[] pickedUp = before == WatchStatus.Rewatching ? [] : [$"{before} -> Rewatching"];
        Assert.Equal(["Episode 12 (6)", .. pickedUp, "Completed from Rewatching", "Rewatch count 3"], await TonightAsync());
        var watched = await WatchedAsync();
        Assert.Equal([.. Episodes(1, 6, Today.AddDays(-1)), .. Episodes(7, 12, Today)], Days(watched));
        Assert.Equal([new FinishedRewatch(1, Today)], watched.FinishedRewatches);
    }

    // It never asks, so what I marked quickly before it stays too.
    [Fact]
    public async Task TheEditorTakesNoQuickEpisodeBack()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 10);

        AssertCompleted(await EditAsync(last.AddSeconds(5), new() { Status = WatchStatus.Rewatching, EpisodesWatched = 12 }), rewatchCount: 1);

        Assert.Equal(
            [.. Enumerable.Range(5, 6).Select(e => $"Episode {e} ({e - 1})"), "Rewatching -> Completed (10)"], await TonightAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)] // lowered, which isn't raised
    public async Task OnlyAHigherRewatchCountFinishesIt(int rewatchCount)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 6, LongAgo);

        AssertCompleted(await EditAsync(Evening, new() { Status = WatchStatus.Completed, RewatchCount = rewatchCount }), rewatchCount);

        string[] corrected = rewatchCount == 1 ? [] : ["Rewatch count 0"];
        Assert.Equal(["Rewatching -> Completed (6)", .. corrected], await TonightAsync());
    }

    [Fact]
    public async Task ARaisedRewatchCountAtAnyOtherTimeIsACorrection()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 6, LongAgo);

        var saved = await EditAsync(Evening, new() { RewatchCount = 2 });

        Assert.Equal((WatchStatus.Rewatching, 6, 2), (saved.Status, saved.EpisodesWatched, saved.RewatchCount));
        Assert.Equal(["Rewatch count 2"], await TonightAsync());
    }

    // Every episode was marked already, so there is only the ending to log.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneSetAsideAtItsLastEpisodeEndsInItsOwnWatch(bool finished)
    {
        await WithEntryAsync(WatchStatus.OnHold, 12, LongAgo);

        await EditAsync(Evening, new() { Status = WatchStatus.Completed, RewatchCount = finished ? 2 : null });

        Assert.Equal(
            finished ? ["OnHold -> Rewatching", "Completed from Rewatching", "Rewatch count 2"] : ["OnHold -> Completed (12)"], await TonightAsync());
        var watched = await WatchedAsync();
        Assert.Equal([.. Episodes(1, 12, Today.AddDays(-1))], Days(watched));
        Assert.Equal(finished ? 1 : 0, watched.RewatchesInLog(1));
        Assert.Equal(finished ? [new FinishedRewatch(1, Today)] : [], watched.FinishedRewatches);
    }

    // A rewatch that neither date is known of. Its first episodes fill in a start date, and backing
    // out doesn't.
    [Fact]
    public async Task BackingOutFillsInNoDate()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 0);

        var saved = await AnsweredAsync(Evening, finished: false);

        Assert.Equal((null, null), (saved.StartedAt, saved.CompletedAt));
        Assert.Equal(["Rewatching -> Completed (0)"], await TonightAsync());
    }

    [Fact]
    public async Task BackingOutInTheEditorWithATypedCountFillsInNoDateEither()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 0);

        var saved = await EditAsync(Evening, new() { Status = WatchStatus.Completed, EpisodesWatched = 8 });

        Assert.Equal((null, null), (saved.StartedAt, saved.CompletedAt));
        Assert.Equal(["Rewatching -> Completed (0)"], await TonightAsync());
    }

    // --- One save, and the answer the page gets --------------------------------------------------

    [Fact]
    public async Task ASaveThatFailsLeavesTheEntryAndTheLogAsTheyWere()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo);
        var last = await PressAsync(Evening, 4, 11);
        var stored = await StoredAsync();
        var saves = new FailingSave();

        using (var db = Open(saves))
            await Assert.ThrowsAsync<DbUpdateException>(() => ServiceOver(db, last.AddSeconds(5))
                .UpdateEntryAsync(1, new() { EpisodesWatched = 12, RewatchFinished = false }));

        // All of it was in that one save.
        Assert.Equal((1, 7, 7, 1, 1), (saves.Saves, saves.Deleted, saves.Remembered, saves.Added, saves.Entries));
        Assert.Equal(stored, await StoredAsync());
    }

    [Fact]
    public async Task TheQuestionIsA409WithWhatThePageNeeds()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 5, LongAgo);
        using var db = Open();

        var result = await new EntriesController(ServiceOver(db, Evening)).UpdateEntry(1, new() { EpisodesWatched = 12 }, default);

        var body = Assert.IsType<ConflictObjectResult>(result).Value!;
        Assert.Equal(
            "{ error = Say first whether you finished this rewatch., question = rewatchFinished, rewatchCount = 1, askedAt = " + Evening + " }",
            body.ToString());
    }

    private sealed class FailingSave : SaveChangesInterceptor
    {
        public int Saves { get; private set; }
        public int Deleted { get; private set; }
        public int Remembered { get; private set; }
        public int Added { get; private set; }
        public int Entries { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var changes = eventData.Context!.ChangeTracker;
            changes.DetectChanges();
            Saves++;
            Deleted = changes.Entries<ActivityLog>().Count(e => e.State == EntityState.Deleted);
            Added = changes.Entries<ActivityLog>().Count(e => e.State == EntityState.Added);
            Remembered = changes.Entries<DeletedActivityLog>().Count(e => e.State == EntityState.Added);
            Entries = changes.Entries<UserAnimeEntry>().Count(e => e.State == EntityState.Modified);
            throw new DbUpdateException("Simulated: the database is gone.");
        }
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
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult<int?>(null);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
