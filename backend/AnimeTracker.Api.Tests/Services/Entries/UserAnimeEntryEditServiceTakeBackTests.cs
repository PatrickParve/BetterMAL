using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Services.Transfer;
using AnimeTracker.Api.Services.Watching;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// Lowering the count soon after raising it (list-editing "Lowering the count soon after raising it takes
// the raise back", "What taking a raise back puts back" and "A completion with a saved score isn't taken
// back"; activity-recording "A raise taken back leaves no record"; fix-log-records-rewatches-and-undo
// design D11, D12). What is taken back of which log is RaiseTakeBackTests' to say. Here the edits
// themselves make the log. Every anime has 12 episodes and has aired in full. Records are written as
// their text, with the count before them in brackets where they hold one.
public class UserAnimeEntryEditServiceTakeBackTests
{
    private static readonly DateOnly LongAgo = new(2019, 5, 3);

    // 20:00 on 21 September in the app's time zone.
    private static readonly DateTimeOffset Evening = AppTimeZoneKit.Utc("2026-09-21T20:00+03:00");
    private static readonly DateOnly Today = new(2026, 9, 21);

    private readonly RecordingSyncScheduler _syncs = new();
    private string _database = Guid.NewGuid().ToString();

    // A context of its own for every edit, as every request has.
    private AnimeTrackerDbContext Open(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(_database)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(interceptors)
            .Options);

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

    // An anime, with an entry that the log knows from days ago unless the status is null.
    private async Task WithEntryAsync(
        WatchStatus? status, int episodesWatched = 0, DateOnly? completedAt = null, DateOnly? startedAt = null, int rewatchCount = 0, int? myScore = null,
        string? aside = null)
    {
        _database = Guid.NewGuid().ToString();
        _syncs.Scheduled.Clear();
        using var db = Open();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime", TotalEpisodes = 12, AiringStatus = "finished_airing" });
        if (status is { } s)
            db.UserAnimeEntries.Add(new UserAnimeEntry
            {
                AnimeId = 1, Status = s, EpisodesWatched = episodesWatched, CompletedAt = completedAt, StartedAt = startedAt, RewatchCount = rewatchCount,
                MyScore = myScore, LastSyncedAt = Evening.AddDays(-1),
            });
        if (episodesWatched > 0)
            db.ActivityLogs.Add(Log(Evening.AddDays(-3), ActivityChangeType.EpisodeIncremented, $"Episode {episodesWatched}", episodesWatched - 1));
        if (aside is not null)
            db.ActivityLogs.Add(Log(Evening.AddDays(-2), ActivityChangeType.StatusChanged, aside));
        await db.SaveChangesAsync();
    }

    private static ActivityLog Log(DateTimeOffset at, ActivityChangeType type, string detail, int? previous = null) =>
        new() { AnimeId = 1, Timestamp = at, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous };

    private async Task<UserAnimeEntryDto> EditAsync(int minutes, UserAnimeEntryEditRequest request)
    {
        using var db = Open();
        return await ServiceOver(db, Evening.AddMinutes(minutes)).UpdateEntryAsync(1, request);
    }

    // The only thing a row sends.
    private Task<UserAnimeEntryDto> CountAsync(int minutes, int episodesWatched) => EditAsync(minutes, new() { EpisodesWatched = episodesWatched });

    private async Task<List<ActivityLog>> LogAsync()
    {
        using var db = Open();
        return await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Timestamp).ThenBy(l => l.Id).ToListAsync();
    }

    private static string Text(ActivityLog l) => l.PreviousEpisodesWatched is { } previous ? $"{l.ChangeDetail} ({previous})" : l.ChangeDetail!;

    // The records since that evening began, and that evening's alone.
    private async Task<List<string>> TonightAsync() => (await LogAsync()).Where(l => l.Timestamp >= Evening).Select(Text).ToList();

    private async Task<HashSet<Guid>> RememberedAsync()
    {
        using var db = Open();
        return await db.DeletedActivityLogs.Select(d => d.EventId).ToHashSetAsync();
    }

    private async Task<UserAnimeEntry> EntryAsync()
    {
        using var db = Open();
        return await db.UserAnimeEntries.AsNoTracking().SingleAsync();
    }

    // Every field of the entry but two, and every field of every record. The two say that MyAnimeList
    // has to hear of it, which it does also where the entry ends as it began.
    private async Task<string> StateAsync()
    {
        var entry = await EntryAsync();
        (entry.PendingSync, entry.HeldForReviewAt) = (false, null);
        return JsonSerializer.Serialize(new { entry, log = await LogAsync() });
    }

    // The entry and the log as text, for two that came about in different ways.
    private async Task<string> ReadsAsync() =>
        $"{EntrySnapshot.Of(await EntryAsync())}: {string.Join(", ", (await LogAsync()).Select(l => $"{l.Timestamp:HH:mm} {Text(l)}"))}";

    private static void AssertEntry(
        UserAnimeEntryDto entry, WatchStatus status, int episodesWatched, DateOnly? completedAt = null, DateOnly? startedAt = null, int rewatchCount = 0) =>
        Assert.Equal((status, episodesWatched, completedAt, startedAt, rewatchCount),
            (entry.Status, entry.EpisodesWatched, entry.CompletedAt, entry.StartedAt, entry.RewatchCount));

    // --- Up and back ---------------------------------------------------------------------------

    [Fact]
    public async Task UpAndBackLeavesTheEntryAndTheLogAsTheyWere()
    {
        await WithEntryAsync(WatchStatus.Watching, 5, startedAt: LongAgo);
        var before = await StateAsync();
        await CountAsync(0, 6);
        var raise = (await LogAsync())[^1].EventId;

        await CountAsync(1, 5);

        Assert.Equal(before, await StateAsync());
        Assert.Equal([raise], await RememberedAsync());
    }

    // MyAnimeList may have the raise already, so it gets the values that were put back.
    [Fact]
    public async Task ItIsQueuedForMyAnimeListAlsoWhereItEndsAsItBegan()
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 6);
        using (var db = Open())
        {
            // As it stands once MyAnimeList has it, and with an older value held for review.
            var entry = await db.UserAnimeEntries.SingleAsync();
            (entry.PendingSync, entry.HeldForReviewAt) = (false, Evening);
            await db.SaveChangesAsync();
        }
        _syncs.Scheduled.Clear();

        var saved = await CountAsync(1, 5);

        Assert.True(saved.PendingSync);
        Assert.Null((await EntryAsync()).HeldForReviewAt);
        Assert.Equal([1], _syncs.Scheduled);
    }

    // Cleared dates too, as empty fields: MyAnimeList keeps a date it isn't sent.
    [Fact]
    public async Task MyAnimeListGetsTheValuesPutBack()
    {
        await WithEntryAsync(WatchStatus.PlanToWatch, rewatchCount: 1);
        await EditAsync(0, new() { Status = WatchStatus.Completed });
        await CountAsync(1, 0);

        using var db = Open();
        var malClient = new FakeHeldChangeMalClient();
        await new EntryPushService(db, malClient, _syncs, NullLogger<EntryPushService>.Instance).PushIfPendingAsync(1);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["status"] = "plan_to_watch", ["num_watched_episodes"] = "0", ["score"] = "0", ["num_times_rewatched"] = "1",
                ["start_date"] = "", ["finish_date"] = "",
            },
            Assert.Single(malClient.Updates).ToFormFields().ToDictionary());
    }

    public static TheoryData<WatchStatus> EveryStatus =>
        [WatchStatus.Watching, WatchStatus.Rewatching, WatchStatus.OnHold, WatchStatus.Dropped, WatchStatus.PlanToWatch];

    // An entry short of the end, and what the log says it was set aside from.
    private sealed record Start(WatchStatus Status, int Count, DateOnly? CompletedAt, DateOnly? StartedAt, string? Aside)
    {
        public bool IsRewatch =>
            Status == WatchStatus.Rewatching || (Status is WatchStatus.OnHold or WatchStatus.Dropped && (CompletedAt is not null || Aside is not null));
    }

    private static IEnumerable<Start> Starts(WatchStatus status) =>
        from count in new[] { 0, 5, 11 }
        from completedAt in new DateOnly?[] { null, LongAgo }
        from startedAt in new DateOnly?[] { null, LongAgo }
        from aside in status is WatchStatus.OnHold or WatchStatus.Dropped ? new[] { null, $"Rewatching -> {status}" } : [null]
        select new Start(status, count, completedAt, startedAt, aside);

    // Every way to raise a count, on a row and in the editor. What is left of one that is taken back in
    // part is that same edit with the smaller count, or where it completed the anime, that count typed on
    // a row.
    private static IEnumerable<(string Way, Func<int, UserAnimeEntryEditRequest> Edit, bool Completes)> Raises(Start start)
    {
        yield return ("+", _ => new() { EpisodesWatched = start.Count + 1 }, start.Count == 11);
        yield return ("typed", to => new() { EpisodesWatched = to }, start.Count == 11);
        yield return ("typed to the end", _ => new() { EpisodesWatched = 12, RewatchFinished = true }, true);
        yield return ("typed to the end, not finished", _ => new() { EpisodesWatched = 12, RewatchFinished = false }, true);
        yield return ("with the status kept", to => new() { EpisodesWatched = to, Status = start.Status }, start.Count == 11);
        yield return ("with On hold", to => new() { EpisodesWatched = to, Status = WatchStatus.OnHold }, false);
        if (start.CompletedAt is null)
            yield return ("with Watching", to => new() { EpisodesWatched = to, Status = WatchStatus.Watching }, false);
        yield return ("Completed", _ => new() { Status = WatchStatus.Completed }, true);
        yield return ("Completed with a count", to => new() { Status = WatchStatus.Completed, EpisodesWatched = to }, true);
        if (start.IsRewatch)
            yield return ("Completed and finished", _ => new() { Status = WatchStatus.Completed, RewatchCount = 2 }, true);
        else if (start.CompletedAt is null)
        {
            yield return ("Completed on a date", _ => new() { Status = WatchStatus.Completed, CompletedAt = new(2026, 9, 10) }, true);
            yield return ("Completed, I don't know when", _ => new() { Status = WatchStatus.Completed, CompletedAt = null }, true);
        }
    }

    private Task StartAtAsync(Start start) =>
        WithEntryAsync(start.Status, start.Count, start.CompletedAt, start.StartedAt, rewatchCount: 1, aside: start.Aside);

    // Wherever I lower it: a row sends the count alone, and an editor could send the status it shows too.
    [Theory]
    [MemberData(nameof(EveryStatus))]
    public async Task EveryRaiseIsTakenBackToWhatWasThereBefore(WatchStatus status)
    {
        var taken = 0;
        foreach (var start in Starts(status))
        foreach (var (way, edit, _) in Raises(start))
        foreach (var inTheEditor in new[] { false, true })
        {
            await StartAtAsync(start);
            var before = await StateAsync();
            var raised = await EditAsync(0, edit(Math.Min(start.Count + 3, 12)));
            Assert.True(raised.EpisodesWatched > start.Count);
            Assert.NotEqual(before, await StateAsync());

            await EditAsync(10, new() { EpisodesWatched = start.Count, Status = inTheEditor ? raised.Status : null });

            var after = await StateAsync();
            Assert.True(before == after, $"{start}: {way}\nwas {before}\nis  {after}");
            taken++;
        }

        Assert.True(taken > 200, $"only {taken}");
    }

    [Theory]
    [MemberData(nameof(EveryStatus))]
    public async Task ARaiseTakenBackInPartReadsAsIfTheSmallerCountHadBeenTypedThen(WatchStatus status)
    {
        var taken = 0;
        foreach (var start in Starts(status).Where(s => s.Count < 11))
        foreach (var (way, edit, completes) in Raises(start).Where(r => r.Way != "+"))
        {
            await StartAtAsync(start);
            await EditAsync(0, completes ? new() { EpisodesWatched = start.Count + 2 } : edit(start.Count + 2));
            var typed = await ReadsAsync();

            await StartAtAsync(start);
            await EditAsync(0, edit(start.Count + 3));
            await CountAsync(10, start.Count + 2);

            var after = await ReadsAsync();
            Assert.True(typed == after, $"{start}: {way}\nis  {after}\nnot {typed}");
            taken++;
        }

        Assert.True(taken > 60, $"only {taken}");
    }

    [Theory]
    [MemberData(nameof(EveryStatus))]
    public async Task PressesToTheEndAreTakenBackAllAtOnce(WatchStatus status)
    {
        foreach (var start in Starts(status).Where(s => s.Count < 11))
        {
            await StartAtAsync(start);
            var before = await StateAsync();
            for (var episode = start.Count + 1; episode <= 12; episode++)
                await CountAsync(2 * (episode - start.Count), episode);
            var records = (await LogAsync()).Select(l => l.EventId).ToHashSet();
            Assert.Equal(WatchStatus.Completed, (await EntryAsync()).Status);

            await CountAsync(30, start.Count);

            Assert.Equal(before, await StateAsync());
            Assert.Equal(records.Except((await LogAsync()).Select(l => l.EventId)).ToHashSet(), await RememberedAsync());
        }
    }

    // --- What is taken back, and for how long ----------------------------------------------------

    [Fact]
    public async Task BackInPartLeavesTheSmallerRaiseAtTheTimeOfTheFirst()
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 8);
        var raise = (await LogAsync())[^1].EventId;

        AssertEntry(await CountAsync(10, 6), WatchStatus.Watching, 6);

        var left = Assert.Single(await LogAsync(), l => l.Timestamp >= Evening);
        Assert.Equal((Evening, "Episode 6 (5)"), (left.Timestamp, Text(left)));
        // My other computer skips a record it knows, so the smaller raise is another one.
        Assert.NotEqual(raise, left.EventId);
        Assert.Equal([raise], await RememberedAsync());
    }

    [Fact]
    public async Task BelowAnOlderRaiseTheRestIsAnOrdinaryLowering()
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 6);

        AssertEntry(await CountAsync(1, 4), WatchStatus.Watching, 4);

        Assert.Equal(["Episode 5 (4)", "Episode 4 (5)"], (await LogAsync()).Select(Text));
        Assert.Single(await RememberedAsync());
    }

    [Fact]
    public async Task InPartThroughACompletionAndPastTheHourInOneEdit()
    {
        await WithEntryAsync(WatchStatus.OnHold, 2);
        await CountAsync(0, 6);
        await CountAsync(70, 9);
        await CountAsync(90, 12);

        AssertEntry(await CountAsync(100, 4), WatchStatus.Watching, 4, startedAt: null);

        Assert.Equal(["Episode 6 (2)", "OnHold -> Watching", "Episode 4 (6)"], await TonightAsync());
        Assert.Equal(3, (await RememberedAsync()).Count);
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(61, true)]
    [InlineData(65, true)]
    public async Task AfterAnHourTheRaiseStaysAndTheLoweringIsLogged(int minutes, bool isLogged)
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 6);

        AssertEntry(await CountAsync(minutes, 5), WatchStatus.Watching, 5);

        Assert.Equal(isLogged ? ["Episode 6 (5)", "Episode 5 (6)"] : [], await TonightAsync());
        Assert.Equal(isLogged ? 0 : 1, (await RememberedAsync()).Count);
    }

    // Until its file is imported here, the count came from MyAnimeList without a word in the log.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARaiseFromMyOtherComputerIsTakenBackOnceItsLogIsHere(bool isImported)
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        var raise = Log(Evening, ActivityChangeType.EpisodeIncremented, "Episode 7", 5);
        using (var db = Open())
        {
            (await db.UserAnimeEntries.SingleAsync()).EpisodesWatched = 7;
            if (isImported)
                db.ActivityLogs.Add(raise);
            await db.SaveChangesAsync();
        }

        AssertEntry(await CountAsync(20, 5), WatchStatus.Watching, 5);

        Assert.Equal(isImported ? [] : ["Episode 5 (7)"], await TonightAsync());
        Assert.Equal(isImported ? [raise.EventId] : [], await RememberedAsync());
    }

    // A record that I deleted in the history says nothing any more, and what is above it is as far as the
    // way back goes.
    [Fact]
    public async Task ARaiseIDeletedInTheHistoryIsNotTakenBack()
    {
        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 6);
        await CountAsync(1, 7);
        await CountAsync(2, 8);
        await DeleteAsync("Episode 7");

        AssertEntry(await CountAsync(3, 5), WatchStatus.Watching, 5);

        Assert.Equal(["Episode 6 (5)", "Episode 5 (7)"], await TonightAsync());
    }

    // Its row "Completed" deleted, the anime can't stay Completed at 11, nor does the log say what it was.
    [Fact]
    public async Task ACompletionIDeletedInTheHistoryIsNotTakenBack()
    {
        await WithEntryAsync(WatchStatus.OnHold, 11);
        await CountAsync(0, 12);
        await DeleteAsync("Completed from OnHold");

        AssertEntry(await CountAsync(3, 11), WatchStatus.Rewatching, 11, completedAt: Today);

        Assert.Equal(["Episode 12 (11)", "Episode 11 (12)", "Completed -> Rewatching"], await TonightAsync());
    }

    private async Task DeleteAsync(string detail)
    {
        using var db = Open();
        await new ActivityLogDeletionService(db).DeleteAsync([(await db.ActivityLogs.SingleAsync(l => l.ChangeDetail == detail)).EventId]);
    }

    // --- What it puts back -----------------------------------------------------------------------

    [Fact]
    public async Task ACompletionFromOnHoldGoesBackOnHold()
    {
        await WithEntryAsync(WatchStatus.OnHold, 11, startedAt: LongAgo, rewatchCount: 3);
        var completed = await CountAsync(0, 12);
        AssertEntry(completed, WatchStatus.Completed, 12, Today, LongAgo, 3);

        AssertEntry(await CountAsync(5, 11), WatchStatus.OnHold, 11, startedAt: LongAgo, rewatchCount: 3);

        Assert.Empty(await TonightAsync());
    }

    [Theory]
    [InlineData(11)]
    [InlineData(5)]
    public async Task AFinishedRewatchGoesBackToRewatchingWithTheCountItHad(int lowerTo)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 1, myScore: 8);
        AssertEntry(await CountAsync(0, 12), WatchStatus.Completed, 12, LongAgo, rewatchCount: 2);

        AssertEntry(await CountAsync(5, lowerTo), WatchStatus.Rewatching, lowerTo, LongAgo, rewatchCount: 1);

        Assert.Equal(lowerTo == 11 ? [] : ["Episode 5 (11)"], await TonightAsync());
    }

    // An anime can be Watching with a finish date where that was so before, and nothing refuses it here.
    [Fact]
    public async Task AFinishDateThatWasThereBeforeIsKept()
    {
        await WithEntryAsync(WatchStatus.Watching, 11, LongAgo);
        AssertEntry(await CountAsync(0, 12), WatchStatus.Completed, 12, LongAgo);

        AssertEntry(await CountAsync(5, 11), WatchStatus.Watching, 11, LongAgo);
    }

    [Fact]
    public async Task AFirstEpisodeGoesBackToPlanToWatchWithoutAStartDate()
    {
        await WithEntryAsync(WatchStatus.PlanToWatch);
        AssertEntry(await CountAsync(0, 1), WatchStatus.Watching, 1, startedAt: Today);

        AssertEntry(await CountAsync(5, 0), WatchStatus.PlanToWatch, 0);

        Assert.Empty(await LogAsync());
    }

    [Fact]
    public async Task AStatusIChoseSinceStays()
    {
        await WithEntryAsync(WatchStatus.PlanToWatch);
        await CountAsync(0, 1);
        await EditAsync(5, new() { Status = WatchStatus.OnHold });

        AssertEntry(await CountAsync(10, 0), WatchStatus.OnHold, 0);

        Assert.Equal(["PlanToWatch -> Watching", "Watching -> OnHold"], await TonightAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackedOutByMistakeItIsRewatchingAgain(bool inTheEditor)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 3, LongAgo, rewatchCount: 1);
        var before = await StateAsync();
        await EditAsync(0, inTheEditor ? new() { Status = WatchStatus.Completed } : new() { EpisodesWatched = 12, RewatchFinished = false });
        Assert.Equal(["Rewatching -> Completed (3)"], await TonightAsync());

        AssertEntry(await CountAsync(5, 3), WatchStatus.Rewatching, 3, LongAgo, rewatchCount: 1);

        Assert.Equal(before, await StateAsync());
    }

    [Fact]
    public async Task AScoreAndADateITypedInTheSameSaveStay()
    {
        await WithEntryAsync(WatchStatus.PlanToWatch);
        await EditAsync(0, new() { EpisodesWatched = 3, Status = WatchStatus.Watching, MyScore = 7, StartedAt = new(2026, 9, 20) });

        var saved = await CountAsync(5, 0);

        AssertEntry(saved, WatchStatus.PlanToWatch, 0, startedAt: new(2026, 9, 20));
        Assert.Equal(7, saved.MyScore);
        Assert.Equal(["Start date 2026-09-20", "Score 7"], await TonightAsync());
    }

    // "Add to watching" raises nothing, so it is passed over, as any status I choose.
    [Fact]
    public async Task AddToWatchingStays()
    {
        await WithEntryAsync(WatchStatus.OnHold, 5, LongAgo);
        await CountAsync(0, 6);
        await EditAsync(1, new() { Status = WatchStatus.OnHold });
        await EditAsync(2, new() { PicksUpWatching = true });

        AssertEntry(await CountAsync(3, 5), WatchStatus.Rewatching, 5, LongAgo);

        Assert.Equal(["OnHold -> Rewatching", "Rewatching -> OnHold", "OnHold -> Rewatching"], await TonightAsync());
    }

    // --- Added by mistake ------------------------------------------------------------------------

    [Theory]
    [InlineData("today", "Episode 12 (0)")]
    [InlineData("2019-05-03", null)]
    [InlineData("unknown", null)]
    public async Task AnAnimeAddedAsCompletedIsAddedAsWatchingInstead(string finished, string? episodes)
    {
        await WithEntryAsync(null);
        UserAnimeEntryEditRequest add = finished switch
        {
            "today" => new() { Status = WatchStatus.Completed },
            "unknown" => new() { Status = WatchStatus.Completed, CompletedAt = null },
            _ => new() { Status = WatchStatus.Completed, CompletedAt = DateOnly.Parse(finished) },
        };
        await EditAsync(0, add);
        Assert.Equal(new[] { "Added as Completed", episodes }.OfType<string>(), await TonightAsync());
        var records = (await LogAsync()).Select(l => l.EventId).ToHashSet();

        AssertEntry(await CountAsync(5, 11), WatchStatus.Watching, 11, startedAt: Today);

        // As if I had added it as Watching at 11 then.
        Assert.Equal(["Added as Watching", "Episode 11 (0)"], await TonightAsync());
        Assert.All(await LogAsync(), l => Assert.Equal(Evening, l.Timestamp));
        Assert.Equal(records, await RememberedAsync());

        AssertEntry(await CountAsync(6, 0), WatchStatus.Watching, 0);
        Assert.Equal(["Added as Watching"], await TonightAsync());
    }

    [Fact]
    public async Task AddedWithAScoreItStaysCompleted()
    {
        await WithEntryAsync(null);
        await EditAsync(0, new() { Status = WatchStatus.Completed, CompletedAt = LongAgo, MyScore = 8 });

        AssertEntry(await CountAsync(5, 11), WatchStatus.Rewatching, 11, LongAgo);

        Assert.Equal(["Added as Completed", "Episode 11 (12)", "Completed -> Rewatching"], await TonightAsync());
    }

    // --- A saved score ---------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData(8)] // the score it already had
    public async Task OnceIHaveSavedAScoreItBecomesARewatch(int? scoreBefore)
    {
        await WithEntryAsync(WatchStatus.Watching, 11, myScore: scoreBefore);
        await CountAsync(0, 12);
        await EditAsync(1, new() { MyScore = 8, ScoresCompletion = true });

        AssertEntry(await CountAsync(10, 5), WatchStatus.Rewatching, 5, Today);

        Assert.Equal(["Episode 12 (11)", "Completed from Watching", "Score 8", "Episode 5 (12)", "Completed -> Rewatching"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
    }

    // Closing the prompt sends nothing, and the score is from before.
    [Theory]
    [InlineData(null)]
    [InlineData(8)]
    public async Task WithoutSavingOneNoRewatchBegins(int? scoreBefore)
    {
        await WithEntryAsync(WatchStatus.Watching, 11, myScore: scoreBefore);
        await CountAsync(0, 12);

        AssertEntry(await CountAsync(10, 5), WatchStatus.Watching, 5);

        Assert.Equal(["Episode 5 (11)"], await TonightAsync());
    }

    // --- The status in the same save -------------------------------------------------------------

    // Rewatching starts over at 0 and keeps the completion, and Completed fills in the rest.
    [Fact]
    public async Task ChoosingRewatchingOrCompletedTakesNothingBack()
    {
        await WithEntryAsync(WatchStatus.Watching, 11);
        await CountAsync(0, 12);
        AssertEntry(await EditAsync(5, new() { Status = WatchStatus.Rewatching, EpisodesWatched = 3 }), WatchStatus.Rewatching, 0, Today);
        Assert.Equal(["Episode 12 (11)", "Completed from Watching", "Completed -> Rewatching"], await TonightAsync());

        await WithEntryAsync(WatchStatus.Watching, 5);
        await CountAsync(0, 8);
        AssertEntry(await EditAsync(5, new() { Status = WatchStatus.Completed, EpisodesWatched = 6 }), WatchStatus.Completed, 12, Today);
        Assert.Equal(["Episode 8 (5)", "Episode 12 (8)", "Completed from Watching"], await TonightAsync());
        Assert.Empty(await RememberedAsync());
    }

    // Any other status I choose is a change from the one put back.
    [Fact]
    public async Task AnyOtherStatusIChooseInItIsMyNextChange()
    {
        await WithEntryAsync(WatchStatus.PlanToWatch, 11);
        await CountAsync(0, 12);

        AssertEntry(await EditAsync(5, new() { Status = WatchStatus.Dropped, EpisodesWatched = 11 }), WatchStatus.Dropped, 11);
        Assert.Equal(["PlanToWatch -> Dropped"], await TonightAsync());

        await WithEntryAsync(WatchStatus.OnHold, 5);
        await CountAsync(0, 6);
        AssertEntry(await EditAsync(5, new() { Status = WatchStatus.OnHold, EpisodesWatched = 5 }), WatchStatus.OnHold, 5);
        Assert.Empty(await TonightAsync());
    }

    // The whole save is refused, so nothing is taken back either.
    [Fact]
    public async Task ARefusedSaveTakesNothingBack()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 1);
        await CountAsync(0, 12);
        var before = await StateAsync();

        await Assert.ThrowsAsync<WatchingNotPossibleWithFinishDateException>(
            () => EditAsync(5, new() { Status = WatchStatus.Watching, EpisodesWatched = 11 }));
        await Assert.ThrowsAsync<EntryEditRejectedException>(() => CountAsync(5, -1));

        Assert.Equal(before, await StateAsync());
        Assert.Empty(await RememberedAsync());
    }

    // What else that save says goes from the entry that was put back.
    [Fact]
    public async Task OtherFieldsOfThatSaveAreMyOwnChanges()
    {
        await WithEntryAsync(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 1);
        await CountAsync(0, 12);

        var saved = await EditAsync(5, new() { EpisodesWatched = 11, RewatchCount = 4, MyScore = 9 });

        AssertEntry(saved, WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 4);
        Assert.Equal(["Score 9", "Rewatch count 4"], await TonightAsync());
    }

    // --- What comes after it ---------------------------------------------------------------------

    [Fact]
    public async Task RaisedToTheEndAgainItCompletesAfresh()
    {
        await WithEntryAsync(WatchStatus.Watching, 11);
        await CountAsync(0, 12);
        await CountAsync(5, 11);

        AssertEntry(await CountAsync(10, 12), WatchStatus.Completed, 12, Today);

        Assert.Equal(["Episode 12 (11)", "Completed from Watching"], await TonightAsync());
        Assert.All((await LogAsync()).Where(l => l.Timestamp >= Evening), l => Assert.Equal(Evening.AddMinutes(10), l.Timestamp));
    }

    // The presses before a completion that was taken back are a run again.
    [Theory]
    [InlineData(40, true)]
    [InlineData(61, false)]
    public async Task ARushAsksAgainAndMyOwnPaceDoesnt(int secondsLater, bool asks)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 4, LongAgo, rewatchCount: 1);
        var at = Evening;
        for (var episode = 5; episode <= 11; episode++)
            await PressAsync(at = at.AddSeconds(5), episode);
        await PressAsync(at.AddSeconds(5), 12, finished: true);
        await PressAsync(at.AddSeconds(20), 11);

        if (asks)
            await Assert.ThrowsAsync<RewatchFinishedQuestionException>(() => PressAsync(at.AddSeconds(secondsLater), 12));
        else
            AssertEntry(await PressAsync(at.AddSeconds(secondsLater), 12), WatchStatus.Completed, 12, LongAgo, rewatchCount: 2);
    }

    // A No took the quick ones out of the log for good, so a run begins with the next raise.
    [Theory]
    [InlineData(5, true)]
    [InlineData(61, false)]
    public async Task AfterANoThatWasTakenBackARunBeginsAnew(int secondsLater, bool asks)
    {
        await WithEntryAsync(WatchStatus.Rewatching, 7, LongAgo, rewatchCount: 1);
        var at = Evening;
        for (var episode = 8; episode <= 11; episode++)
            await PressAsync(at = at.AddSeconds(5), episode);
        await PressAsync(at.AddSeconds(5), 12, finished: false);
        AssertEntry(await PressAsync(at.AddSeconds(10), 7), WatchStatus.Rewatching, 7, LongAgo, rewatchCount: 1);
        Assert.Empty(await TonightAsync());

        await PressAsync(at = at.AddSeconds(15), 11);
        if (asks)
            await Assert.ThrowsAsync<RewatchFinishedQuestionException>(() => PressAsync(at.AddSeconds(secondsLater), 12));
        else
            AssertEntry(await PressAsync(at.AddSeconds(secondsLater), 12), WatchStatus.Completed, 12, LongAgo, rewatchCount: 2);
    }

    private async Task<UserAnimeEntryDto> PressAsync(DateTimeOffset at, int episodesWatched, bool? finished = null)
    {
        using var db = Open();
        return await ServiceOver(db, at).UpdateEntryAsync(1, new() { EpisodesWatched = episodesWatched, RewatchFinished = finished });
    }

    // --- The app's own completion ----------------------------------------------------------------

    [Fact]
    public async Task ACompletionTheAppMadeIsTakenBackAndNotMadeAgain()
    {
        await WithEntryAsync(WatchStatus.Watching, 12);
        await SettleAsync(0);
        Assert.Equal((WatchStatus.Completed, Today.AddDays(-3)), ((await EntryAsync()).Status, (await EntryAsync()).CompletedAt));
        Assert.Equal(["Completed from Watching", "Finish date 2026-09-18"], await TonightAsync());

        AssertEntry(await CountAsync(5, 11), WatchStatus.Watching, 11);
        await SettleAsync(6);

        Assert.Equal((WatchStatus.Watching, 11), ((await EntryAsync()).Status, (await EntryAsync()).EpisodesWatched));
        Assert.Equal(["Episode 11 (12)"], await TonightAsync());
    }

    private async Task SettleAsync(int minutes)
    {
        using var db = Open();
        var entries = await db.UserAnimeEntries.AsNoTracking().Include(e => e.Anime).ToListAsync();
        await new AiringWatchStatusService(
                db, _syncs, new BroadcastLocalTimeConverter(), NullLogger<AiringWatchStatusService>.Instance, new SettableClock(Evening.AddMinutes(minutes)))
            .SettleAsync(entries, new Dictionary<int, int>());
    }

    // --- What reads the log ----------------------------------------------------------------------

    // The day has room again for what a raise that was taken back had held off.
    [Fact]
    public async Task WhatIWatchedCountsAsIfTheRaiseHadNeverBeen()
    {
        await WithEntryAsync(WatchStatus.Watching, 2);
        using (var db = Open())
        {
            db.ActivityLogs.Add(new()
            {
                AnimeId = 2, Timestamp = Evening.AddMinutes(20), ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 45",
                PreviousEpisodesWatched = 20,
            });
            await db.SaveChangesAsync();
        }
        var before = await CountedAsync();
        Assert.Contains($"{Today}: 25", before);
        await CountAsync(0, 8);
        Assert.Contains($"{Today}: 6", await CountedAsync());

        await CountAsync(30, 2);
        Assert.Equal(before, await CountedAsync());

        await EditAsync(31, new() { Status = WatchStatus.Completed });
        Assert.NotEqual(before, await CountedAsync());
        await CountAsync(40, 2);
        Assert.Equal(before, await CountedAsync());
    }

    private async Task<string> CountedAsync()
    {
        var watched = WatchedEpisodes.From(await LogAsync(), new BroadcastLocalTimeConverter());
        return $"{string.Join(", ", watched.Counted.Where(e => e.OnDay).GroupBy(e => e.Day).Select(d => $"{d.Key}: {d.Count()}"))}; "
            + $"{string.Join(", ", watched.Counted)}; {string.Join(", ", watched.FinishedRewatches)}";
    }

    // My other computer deletes what the file lists as deleted, and skips what it knows already
    // (TransferImportRunnerTests).
    [Fact]
    public async Task TheNextFileTellsMyOtherComputer()
    {
        await WithEntryAsync(WatchStatus.OnHold, 5);
        using (var db = Open())
        {
            db.DeviceIdentities.Add(new DeviceIdentity { DeviceId = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }
        await CountAsync(0, 8);
        var raise = (await LogAsync()).Where(l => l.Timestamp >= Evening).Select(l => l.EventId).ToHashSet();
        Assert.Equal(raise, (await FileAsync()).Activity.Select(a => a.Id).Intersect(raise).ToHashSet());

        await CountAsync(10, 6);

        var file = await FileAsync();
        Assert.Equal(raise, file.DeletedActivity.ToHashSet());
        Assert.Equal(["Episode 5", "Episode 6", "OnHold -> Watching"], file.Activity.Select(a => a.ChangeDetail));
        Assert.Empty(file.Activity.Select(a => a.Id).Intersect(raise));
    }

    private async Task<TransferFile> FileAsync()
    {
        using var db = Open();
        return TransferFileReader.Read(
            (await new ExportService(db, new TopAnimeSelectionRepository(db), new ActivityLogRepository(db)).ExportAsync(null)).Bytes);
    }

    // --- One save --------------------------------------------------------------------------------

    [Fact]
    public async Task ASaveThatFailsLeavesTheEntryAndTheLogAsTheyWere()
    {
        await WithEntryAsync(WatchStatus.OnHold, 5);
        await CountAsync(0, 9);
        await CountAsync(1, 12);
        var before = await StateAsync();
        var saves = new FailingSave();

        using (var db = Open(saves))
            await Assert.ThrowsAsync<DbUpdateException>(
                () => ServiceOver(db, Evening.AddMinutes(5)).UpdateEntryAsync(1, new() { EpisodesWatched = 7 }));

        // All of it was in that one save: two raises, a completion and a move, and what is left of the first.
        Assert.Equal((1, 4, 4, 2, 1), (saves.Saves, saves.Deleted, saves.Remembered, saves.Added, saves.Entries));
        Assert.Equal(before, await StateAsync());
        Assert.Empty(await RememberedAsync());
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
