using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.Scheduling;

namespace AnimeTracker.Api.Tests.Services.Entries;

// What lowering a count takes back (fix-log-records-rewatches-and-undo design D11, with the cases of
// D14), row by row of the design's two tables. The anime has 12 episodes, and the logs are made up
// here; UserAnimeEntryEditServiceTakeBackTests has the edits themselves make them. It is 20:00 on 21
// September, and an edit is named by how many minutes ago it was. Records are written as their text,
// with the count before them in brackets where they hold one.
public class RaiseTakeBackTests
{
    private static readonly DateTimeOffset Now = AppTimeZoneKit.Utc("2026-09-21T20:00+03:00");
    private static readonly DateOnly Today = new(2026, 9, 21);
    private static readonly DateOnly LongAgo = new(2019, 5, 3);

    private static ActivityLog[] At(double minutesAgo, params ActivityLog[] records)
    {
        foreach (var record in records)
            record.Timestamp = Now.AddMinutes(-minutesAgo);
        return records;
    }

    private static ActivityLog Record(ActivityChangeType type, string? detail, int? previous = null) =>
        new() { AnimeId = 1, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous };

    private static ActivityLog Count(int from, int to) => Record(ActivityChangeType.EpisodeIncremented, $"Episode {to}", from);
    private static ActivityLog Status(string detail, int? holds = null) => Record(ActivityChangeType.StatusChanged, detail, holds);
    private static ActivityLog Completed(string detail, int? holds = null) => Record(ActivityChangeType.Completed, detail, holds);
    private static ActivityLog Added(WatchStatus status) => Record(ActivityChangeType.Added, $"Added as {status}");
    private static ActivityLog Score(string detail = "Score 8") => Record(ActivityChangeType.ScoreChanged, detail);
    private static ActivityLog Rewatches(int count) => Record(ActivityChangeType.RewatchCountChanged, $"Rewatch count {count}");
    private static ActivityLog Finish(string date) => Record(ActivityChangeType.FinishDateChanged, $"Finish date {date}");
    private static ActivityLog Start(string date) => Record(ActivityChangeType.StartDateChanged, $"Start date {date}");

    private static EntrySnapshot Entry(
        WatchStatus status, int episodesWatched, DateOnly? completedAt = null, DateOnly? startedAt = null, int rewatchCount = 0, int? myScore = null) =>
        new(status, episodesWatched, myScore, startedAt, completedAt, rewatchCount);

    // The log as the edits made it, oldest first.
    private static RaiseTakeBack? Plan(EntrySnapshot entry, int lowerTo, params ActivityLog[][] edits) =>
        RaiseTakeBack.Plan(entry, edits.SelectMany(e => e).Reverse(), lowerTo, 12, Now, new BroadcastLocalTimeConverter());

    private static string Text(ActivityLog l) => l.PreviousEpisodesWatched is { } previous ? $"{l.ChangeDetail} ({previous})" : l.ChangeDetail!;

    private static void AssertPlan(RaiseTakeBack? plan, EntrySnapshot entry, string[] deleted, params string[] written)
    {
        Assert.NotNull(plan);
        Assert.Equal(entry, plan.Entry);
        Assert.Equal(deleted, plan.Deleted.Select(Text));
        Assert.Equal(written, plan.Written.Select(Text));
    }

    // --- Where the way back ends ---

    [Theory]
    [InlineData(0, true)]
    [InlineData(59, true)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    [InlineData(60 * 24, false)]
    public void ARaiseCanBeTakenBackForAnHour(double minutesAgo, bool isTakenBack)
    {
        var plan = Plan(Entry(WatchStatus.Watching, 6), 5, At(minutesAgo, Count(5, 6)));

        if (isTakenBack)
            AssertPlan(plan, Entry(WatchStatus.Watching, 5), ["Episode 6 (5)"]);
        else
            Assert.Null(plan);
    }

    [Fact]
    public void OfSeveralRaisesOnlyThoseOfTheLastHourAreTakenBack()
    {
        var plan = Plan(
            Entry(WatchStatus.Watching, 8), 3, At(200, Count(3, 5)), At(61, Count(5, 6)), At(59, Count(6, 7)), At(1, Count(7, 8)));

        // The rest, from 6 to 3, is an ordinary lowering.
        AssertPlan(plan, Entry(WatchStatus.Watching, 6), ["Episode 8 (7)", "Episode 7 (6)"]);
    }

    [Fact]
    public void ItGoesNoFurtherThanTheNewCount()
    {
        var plan = Plan(Entry(WatchStatus.Watching, 8), 7, At(3, Count(5, 6)), At(2, Count(6, 7)), At(1, Count(7, 8)));

        AssertPlan(plan, Entry(WatchStatus.Watching, 7), ["Episode 8 (7)"]);
    }

    [Fact]
    public void ALoweringEndsIt()
    {
        ActivityLog[][] log = [At(20, Count(5, 9)), At(10, Count(9, 6)), At(1, Count(6, 7))];

        AssertPlan(Plan(Entry(WatchStatus.Watching, 7), 5, log), Entry(WatchStatus.Watching, 6), ["Episode 7 (6)"]);
        // Also where it went back to what an older raise had reached.
        Assert.Null(Plan(Entry(WatchStatus.Watching, 6), 5, At(20, Count(5, 6)), At(10, Count(9, 6))));
    }

    // The count the addition or a sync gave it is no reason to look at the entry that is gone.
    [Fact]
    public void ARemovalEndsIt()
    {
        ActivityLog[][] log =
        [
            At(20, Count(5, 6)), At(15, Record(ActivityChangeType.Removed, "Removed from list")), At(10, Added(WatchStatus.OnHold)),
        ];

        Assert.Null(Plan(Entry(WatchStatus.OnHold, 6), 5, log));
    }

    [Theory]
    [InlineData("Completed -> Rewatching")]
    [InlineData("Watching -> Rewatching")]
    public void ChoosingRewatchingEndsIt(string detail)
    {
        // Its own raises were deleted in the history, so the count fits a raise of the watch before it.
        Assert.Null(Plan(Entry(WatchStatus.Rewatching, 5), 4, At(20, Count(4, 5)), At(10, Status(detail))));
        AssertPlan(
            Plan(Entry(WatchStatus.Rewatching, 1), 0, At(20, Count(4, 5)), At(10, Status(detail)), At(5, Count(0, 1))),
            Entry(WatchStatus.Rewatching, 0), ["Episode 1 (0)"]);
    }

    // "Add to watching" keeps the count.
    [Theory]
    [InlineData("OnHold -> Rewatching", WatchStatus.Rewatching)]
    [InlineData("PlanToWatch -> Rewatching", WatchStatus.Rewatching)]
    [InlineData("OnHold -> Watching", WatchStatus.Watching)]
    public void AStatusIChoseIsPassedOver(string detail, WatchStatus status)
    {
        AssertPlan(
            Plan(Entry(status, 5), 4, At(20, Count(4, 5)), At(10, Status(detail))), Entry(status, 4), ["Episode 5 (4)"]);
    }

    [Fact]
    public void AnyOtherChangeIsPassedOver()
    {
        var plan = Plan(
            Entry(WatchStatus.Watching, 6, startedAt: LongAgo, myScore: 7, rewatchCount: 3), 5,
            At(20, Count(5, 6)), At(9, Score("Score 7")), At(8, Start("2019-05-03")), At(7, Rewatches(3)), At(6, Finish("cleared")));

        AssertPlan(plan, Entry(WatchStatus.Watching, 5, startedAt: LongAgo, myScore: 7, rewatchCount: 3), ["Episode 6 (5)"]);
    }

    // A raise from the other computer that hasn't been imported, or a value from MyAnimeList (D14.1).
    [Fact]
    public void ARaiseThatASyncHasOvertakenEndsIt()
    {
        Assert.Null(Plan(Entry(WatchStatus.Watching, 8), 5, At(10, Count(5, 6))));
    }

    [Fact]
    public void ARaiseWhoseRecordIDeletedIsNotTakenBack()
    {
        // The newest one deleted, and one in the middle.
        Assert.Null(Plan(Entry(WatchStatus.Watching, 7), 5, At(10, Count(5, 6))));
        AssertPlan(Plan(Entry(WatchStatus.Watching, 8), 5, At(10, Count(5, 6)), At(8, Count(7, 8))), Entry(WatchStatus.Watching, 7), ["Episode 8 (7)"]);
    }

    // Deleted in the history, a completion leaves its episode behind. Nothing says what the status was
    // then, and the anime can't stay Completed below its total.
    [Fact]
    public void ACompletionWhoseRecordIDeletedIsNotTakenBack()
    {
        Assert.Null(Plan(Entry(WatchStatus.Completed, 12, completedAt: Today), 11, At(10, Count(11, 12))));
        Assert.Null(Plan(Entry(WatchStatus.Completed, 12, completedAt: Today), 11, At(10, Count(11, 12), Completed("Completed from Watching")), At(5, Status("Completed -> OnHold"))));
    }

    // MyAnimeList can have an anime as completed with episodes left.
    [Fact]
    public void ARaiseShortOfTheEndIsTakenBackFromACompletedAnimeToo()
    {
        AssertPlan(Plan(Entry(WatchStatus.Completed, 8), 7, At(10, Count(7, 8))), Entry(WatchStatus.Completed, 7), ["Episode 8 (7)"]);
    }

    [Fact]
    public void ACountWithoutTheOneBeforeItEndsIt()
    {
        Assert.Null(Plan(Entry(WatchStatus.Watching, 6), 5, At(10, Record(ActivityChangeType.EpisodeIncremented, "Episode 6"))));
    }

    [Fact]
    public void AnEmptyLogTakesNothingBack()
    {
        Assert.Null(Plan(Entry(WatchStatus.Watching, 6), 5));
        Assert.Null(Plan(Entry(WatchStatus.Watching, 6), 5, At(10, Added(WatchStatus.OnHold))));
    }

    // --- A saved score ---

    [Fact]
    public void ACompletionWithAScoreEndsIt()
    {
        ActivityLog[] completion = [Count(11, 12), Completed("Completed from Watching")];
        var entry = Entry(WatchStatus.Completed, 12, completedAt: Today, myScore: 8);

        Assert.Null(Plan(entry, 11, At(20, [.. completion, Score()])));
        Assert.Null(Plan(entry, 11, At(20, completion), At(19, Score())));
        Assert.Null(Plan(entry, 11, At(20, completion), At(3, Score()), At(2, Score("Score cleared"))));
    }

    [Fact]
    public void AScoreThatIsntSavedWithItOrAfterItDoesnt()
    {
        // Scored before, and cleared after.
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, completedAt: Today), 11,
            At(30, Score()), At(20, Count(11, 12), Completed("Completed from Watching")), At(10, Score("Score cleared")));

        AssertPlan(plan, Entry(WatchStatus.Watching, 11), ["Episode 12 (11)", "Completed from Watching"]);
    }

    [Theory]
    [InlineData("Rewatching -> Completed")]
    [InlineData("OnHold -> Completed")]
    public void AScoreAfterBackingOutEndsItToo(string detail)
    {
        Assert.Null(Plan(Entry(WatchStatus.Completed, 12, LongAgo, myScore: 8), 3, At(20, Status(detail, 3)), At(10, Score())));
    }

    // A raise that completed nothing isn't settled by a score.
    [Fact]
    public void AScoreAfterAnyOtherRaiseDoesnt()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Watching, 6, myScore: 8), 5, At(20, Count(5, 6), Score()), At(10, Score())),
            Entry(WatchStatus.Watching, 5, myScore: 8), ["Episode 6 (5)"]);
    }

    // --- Whole, or in part ---

    [Theory]
    [InlineData(5)]
    [InlineData(4)] // and an ordinary lowering from 5 to 4 after it
    public void ARaiseThatStartsAtTheNewCountOrAboveIsTakenBackWhole(int lowerTo)
    {
        AssertPlan(Plan(Entry(WatchStatus.Watching, 8), lowerTo, At(10, Count(5, 8))), Entry(WatchStatus.Watching, 5), ["Episode 8 (5)"]);
    }

    [Fact]
    public void ARaiseThatStartsBelowItStaysAsTheSmallerRaiseAtItsOwnTime()
    {
        var plan = Plan(Entry(WatchStatus.Watching, 8), 6, At(10, Count(5, 8)));

        AssertPlan(plan, Entry(WatchStatus.Watching, 6), ["Episode 8 (5)"], "Episode 6 (5)");
        var written = Assert.Single(plan!.Written);
        Assert.Equal((1, Now.AddMinutes(-10)), (written.AnimeId, written.Timestamp));
        Assert.DoesNotContain(written.EventId, plan.Deleted.Select(l => l.EventId));
    }

    [Fact]
    public void PartlyThroughSeveralRaisesTheNewerOnesGoWhole()
    {
        var plan = Plan(Entry(WatchStatus.Watching, 11), 4, At(30, Count(2, 6)), At(20, Count(6, 7)), At(10, Count(7, 11)));

        AssertPlan(plan, Entry(WatchStatus.Watching, 4), ["Episode 11 (7)", "Episode 7 (6)", "Episode 6 (2)"], "Episode 4 (2)");
    }

    // What the edit made of the anime stands, whichever way I made it: its records keep their order.
    [Theory]
    [InlineData("PlanToWatch -> Watching", WatchStatus.Watching)]
    [InlineData("OnHold -> Rewatching", WatchStatus.Rewatching)]
    [InlineData("Dropped -> OnHold", WatchStatus.OnHold)] // chosen in the editor beside the count
    public void ASmallerRaiseKeepsTheStatus(string detail, WatchStatus status)
    {
        AssertPlan(
            Plan(Entry(status, 5, startedAt: Today), 3, At(10, Count(0, 5), Status(detail))),
            Entry(status, 3, startedAt: Today), ["Episode 5 (0)", detail], "Episode 3 (0)", detail);
        AssertPlan(Plan(Entry(WatchStatus.Dropped, 8), 6, At(10, Count(5, 8))), Entry(WatchStatus.Dropped, 6), ["Episode 8 (5)"], "Episode 6 (5)");
    }

    // --- The status ---

    [Theory]
    [InlineData("PlanToWatch -> Watching", WatchStatus.Watching, WatchStatus.PlanToWatch)]
    [InlineData("OnHold -> Watching", WatchStatus.Watching, WatchStatus.OnHold)] // also a rewatch that only a sync knew (D14.5)
    [InlineData("Dropped -> Rewatching", WatchStatus.Rewatching, WatchStatus.Dropped)]
    [InlineData("Dropped -> OnHold", WatchStatus.OnHold, WatchStatus.Dropped)]
    public void ARaiseGivesTheStatusBack(string detail, WatchStatus status, WatchStatus before)
    {
        AssertPlan(Plan(Entry(status, 6), 5, At(10, Count(5, 6), Status(detail))), Entry(before, 5), ["Episode 6 (5)", detail]);
    }

    [Theory]
    [InlineData("Completed from Watching", WatchStatus.Watching)]
    [InlineData("Completed from OnHold", WatchStatus.OnHold)]
    [InlineData("Completed from Dropped", WatchStatus.Dropped)]
    [InlineData("Completed from PlanToWatch", WatchStatus.PlanToWatch)]
    [InlineData("Completed from Rewatching", WatchStatus.Rewatching)]
    public void SoDoesACompletion(string detail, WatchStatus before)
    {
        AssertPlan(Plan(Entry(WatchStatus.Completed, 12), 11, At(10, Count(11, 12), Completed(detail))), Entry(before, 11), ["Episode 12 (11)", detail]);
    }

    // The edit's first status record names it.
    [Fact]
    public void ARewatchFinishedFromOnHoldGoesBackOnHold()
    {
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 2), 11,
            At(10, Count(11, 12), Status("OnHold -> Rewatching"), Completed("Completed from Rewatching"), Rewatches(2)));

        AssertPlan(
            plan, Entry(WatchStatus.OnHold, 11, LongAgo, rewatchCount: 1),
            ["Episode 12 (11)", "OnHold -> Rewatching", "Completed from Rewatching", "Rewatch count 2"]);
    }

    // An earlier version's completion doesn't name it (design D5).
    [Theory]
    [InlineData("OnHold", WatchStatus.OnHold)]
    [InlineData("Rewatching", WatchStatus.Rewatching)]
    [InlineData("Completed", WatchStatus.Watching)] // it left Completed without a word in the log
    [InlineData(null, WatchStatus.Watching)]
    public void WithoutANameItIsTheLastOneInTheLog(string? last, WatchStatus before)
    {
        ActivityLog[] older = last is null ? [] : last == "Completed" ? [Completed("Completed")] : [Status($"Watching -> {last}")];

        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12), 11, At(6000, older), At(10, Count(11, 12), Completed("Completed"))),
            Entry(before, 11), ["Episode 12 (11)", "Completed"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12), 11, At(6000, Added(WatchStatus.Dropped)), At(10, Count(11, 12), Completed("Completed"))),
            Entry(WatchStatus.Dropped, 11), ["Episode 12 (11)", "Completed"]);
    }

    [Theory]
    [InlineData("Watching -> OnHold", WatchStatus.OnHold)]
    [InlineData("Watching -> Dropped", WatchStatus.Dropped)]
    public void AStatusIChangedAgainStaysAndSoDoesItsRecord(string since, WatchStatus status)
    {
        AssertPlan(
            Plan(Entry(status, 1, startedAt: Today), 0, At(10, Count(0, 1), Status("PlanToWatch -> Watching")), At(5, Status(since))),
            Entry(status, 0), ["Episode 1 (0)"]);
    }

    // Away and back again: it is Watching because I chose that, not by the raise.
    [Fact]
    public void AStatusIChangedBackStaysToo()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Watching, 1), 0,
                At(10, Count(0, 1), Status("PlanToWatch -> Watching")), At(5, Status("Watching -> OnHold")), At(4, Status("OnHold -> Watching"))),
            Entry(WatchStatus.Watching, 0), ["Episode 1 (0)"]);
    }

    [Fact]
    public void AStatusThatASyncChangedStaysToo()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Dropped, 1), 0, At(10, Count(0, 1), Status("PlanToWatch -> Watching"))), Entry(WatchStatus.Dropped, 0), ["Episode 1 (0)"]);
    }

    // The completion stays in the log, since the anime is On hold from there. Its date and its episode go.
    [Fact]
    public void ACompletedAnimeISetAsideStaysThere()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.OnHold, 12, completedAt: Today), 11,
                At(10, Count(11, 12), Completed("Completed from Watching")), At(5, Status("Completed -> OnHold"))),
            Entry(WatchStatus.OnHold, 11), ["Episode 12 (11)"]);
    }

    // --- The rewatch count ---

    [Theory]
    [InlineData(null, 2, 1)]
    [InlineData(1, 2, 1)]
    [InlineData(1, 4, 1)] // raised by three in the editor
    [InlineData(null, 4, 3)] // the same, and the log has none before it (D14.2)
    [InlineData(5, 3, 2)] // lowered since by a sync, without a word in the log
    public void AFinishedRewatchGivesTheRewatchCountBack(int? logged, int raisedTo, int before)
    {
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: raisedTo), 11,
            At(6000, logged is { } count ? [Rewatches(count)] : []), At(10, Count(11, 12), Completed("Completed from Rewatching"), Rewatches(raisedTo)));

        AssertPlan(
            plan, Entry(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: before),
            ["Episode 12 (11)", "Completed from Rewatching", $"Rewatch count {raisedTo}"]);
    }

    [Fact]
    public void ARewatchCountIChangedAgainStaysAndSoDoesItsRecord()
    {
        ActivityLog[] finished = [Count(11, 12), Completed("Completed from Rewatching"), Rewatches(2)];
        string[] deleted = ["Episode 12 (11)", "Completed from Rewatching"];

        // To another count, there and back again, and by a sync.
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 5), 11, At(10, finished), At(5, Rewatches(5))),
            Entry(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 5), deleted);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 2), 11, At(10, finished), At(5, Rewatches(5)), At(4, Rewatches(2))),
            Entry(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 2), deleted);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 7), 11, At(10, finished)),
            Entry(WatchStatus.Rewatching, 11, LongAgo, rewatchCount: 7), deleted);
    }

    // Typed beside a raise that finished no rewatch, it is a field of its own.
    [Fact]
    public void ARewatchCountTypedInTheSameSaveStays()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Rewatching, 6, LongAgo, rewatchCount: 3), 5, At(10, Count(5, 6), Rewatches(3))),
            Entry(WatchStatus.Rewatching, 5, LongAgo, rewatchCount: 3), ["Episode 6 (5)"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today, rewatchCount: 3), 5, At(10, Count(5, 12), Completed("Completed from Watching"), Rewatches(3))),
            Entry(WatchStatus.Watching, 5, rewatchCount: 3), ["Episode 12 (5)", "Completed from Watching"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 1), 3, At(10, Status("Rewatching -> Completed", 3), Rewatches(1))),
            Entry(WatchStatus.Rewatching, 3, LongAgo, rewatchCount: 1), ["Rewatching -> Completed (3)"]);
    }

    // --- The finish date ---

    [Fact]
    public void ACompletionGivesBackTheDateItFilledIn()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today), 11, At(10, Count(11, 12), Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11), ["Episode 12 (11)", "Completed from Watching"]);
    }

    // The older of two dates isn't in the record of the one typed over it (D14.3).
    [Fact]
    public void ACompletionGivesBackTheDateItRecorded()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, new(2026, 9, 10)), 5,
                At(6000, Finish("2026-08-01")), At(10, Count(5, 12), Completed("Completed from Watching"), Finish("2026-09-10"))),
            Entry(WatchStatus.Watching, 5), ["Episode 12 (5)", "Completed from Watching", "Finish date 2026-09-10"]);
    }

    [Theory]
    [InlineData("2026-09-21")] // I had entered today before I pressed "+"
    [InlineData("2019-05-03")]
    public void ADateThatWasThereBeforeIsKept(string date)
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, DateOnly.Parse(date)), 11,
                At(20, Finish(date)), At(10, Count(11, 12), Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11, DateOnly.Parse(date)), ["Episode 12 (11)", "Completed from Watching"]);
    }

    // Without a record, another day than the edit's was there before.
    [Fact]
    public void ADateOfAnotherDayWithoutARecordIsKept()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo), 11, At(10, Count(11, 12), Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11, LongAgo), ["Episode 12 (11)", "Completed from Watching"]);
    }

    [Fact]
    public void AClearedDateIsFilledInAgainByTheCompletion()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, Today), 11,
                At(30, Finish("2026-09-21")), At(20, Finish("cleared")), At(10, Count(11, 12), Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11), ["Episode 12 (11)", "Completed from Watching"]);
    }

    // Finishing a rewatch fills in none, so the date is the later completion's.
    [Fact]
    public void ARewatchFinishedEarlierThatDayDidntFillItIn()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, Today), 11,
                At(120, Completed("Completed from Rewatching")), At(110, Status("Completed -> OnHold")), At(10, Completed("Completed from OnHold"))),
            Entry(WatchStatus.OnHold, 12), ["Completed from OnHold"]);
    }

    // Nothing tells one that MyAnimeList set that day from one the app filled in (D14.4).
    [Fact]
    public void ADateASyncSetThatDayIsCleared()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today, LongAgo), 11, At(6000, Count(0, 11)), At(10, Count(11, 12), Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11, startedAt: LongAgo), ["Episode 12 (11)", "Completed from Watching"]);
    }

    [Fact]
    public void ADateIChangedAgainStaysAndSoDoesItsRecord()
    {
        ActivityLog[] completed = [Count(5, 12), Completed("Completed from Watching"), Finish("2026-09-10")];
        string[] deleted = ["Episode 12 (5)", "Completed from Watching"];

        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, new(2026, 9, 8)), 5, At(10, completed), At(5, Finish("2026-09-08"))),
            Entry(WatchStatus.Watching, 5, new(2026, 9, 8)), deleted);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, new(2026, 9, 10)), 5, At(10, completed), At(5, Finish("2026-09-08")), At(4, Finish("2026-09-10"))),
            Entry(WatchStatus.Watching, 5, new(2026, 9, 10)), deleted);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, new(2026, 9, 9)), 5, At(10, completed)), Entry(WatchStatus.Watching, 5, new(2026, 9, 9)), deleted);
    }

    // The date is the first watch's, so a rewatch never gave it, also when I typed one with it.
    [Fact]
    public void ARewatchLeavesTheDateAlone()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today, rewatchCount: 1), 11, At(10, Count(11, 12), Completed("Completed from Rewatching"), Rewatches(1))),
            Entry(WatchStatus.Rewatching, 11, Today), ["Episode 12 (11)", "Completed from Rewatching", "Rewatch count 1"]);
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, new(2026, 9, 10), rewatchCount: 1), 5,
                At(10, Count(5, 12), Completed("Completed from Rewatching"), Finish("2026-09-10"), Rewatches(1))),
            Entry(WatchStatus.Rewatching, 5, new(2026, 9, 10)), ["Episode 12 (5)", "Completed from Rewatching", "Rewatch count 1"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today, rewatchCount: 1), 3, At(10, Status("Rewatching -> Completed", 3))),
            Entry(WatchStatus.Rewatching, 3, Today, rewatchCount: 1), ["Rewatching -> Completed (3)"]);
    }

    // --- The start date ---

    [Fact]
    public void TheFirstEpisodeGivesBackTheStartDateItFilledIn()
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Watching, 1, startedAt: Today), 0, At(10, Count(0, 1), Status("PlanToWatch -> Watching"))),
            Entry(WatchStatus.PlanToWatch, 0), ["Episode 1 (0)", "PlanToWatch -> Watching"]);
    }

    [Fact]
    public void AStartDateThatWasThereOrThatITypedStays()
    {
        var entry = Entry(WatchStatus.Watching, 1, startedAt: Today);
        var kept = entry with { EpisodesWatched = 0 };

        // Typed in the same save, before it, and since. And one of another day.
        AssertPlan(Plan(entry, 0, At(10, Count(0, 1), Start("2026-09-21"))), kept, ["Episode 1 (0)"]);
        AssertPlan(Plan(entry, 0, At(20, Start("2026-09-21")), At(10, Count(0, 1))), kept, ["Episode 1 (0)"]);
        AssertPlan(Plan(entry, 0, At(10, Count(0, 1)), At(6, Start("2026-09-20")), At(5, Start("2026-09-21"))), kept, ["Episode 1 (0)"]);
        AssertPlan(
            Plan(entry with { StartedAt = LongAgo }, 0, At(10, Count(0, 1))), kept with { StartedAt = LongAgo }, ["Episode 1 (0)"]);
    }

    // Watched for the first time and begun again on one day: the date is the first time's.
    [Fact]
    public void AStartDateThatAnEarlierEpisodeOfTheDayFilledInStays()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Rewatching, 1, Today, Today), 0,
                At(300, Count(0, 12), Completed("Completed from Watching")), At(20, Status("Completed -> Rewatching")), At(10, Count(0, 1))),
            Entry(WatchStatus.Rewatching, 0, Today, Today), ["Episode 1 (0)"]);
    }

    [Fact]
    public void ARaiseThatDoesntBeginAt0LeavesTheStartDateAlone()
    {
        AssertPlan(Plan(Entry(WatchStatus.Watching, 6, startedAt: Today), 5, At(10, Count(5, 6))), Entry(WatchStatus.Watching, 5, startedAt: Today), ["Episode 6 (5)"]);
    }

    // --- Completions of every kind ---

    // Its last episode was marked before the total was known, and its date is that episode's.
    [Fact]
    public void ACompletionMadeByTheAppIsTakenBack()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, new(2026, 9, 18)), 11,
                At(4000, Count(11, 12)), At(10, Completed("Completed from Watching"), Finish("2026-09-18"))),
            Entry(WatchStatus.Watching, 12), ["Completed from Watching", "Finish date 2026-09-18"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today), 10, At(50, Count(11, 12)), At(10, Completed("Completed from Watching"))),
            Entry(WatchStatus.Watching, 11), ["Completed from Watching", "Episode 12 (11)"]);
    }

    // I don't know, with 5 episodes marked: the completion holds them.
    [Theory]
    [InlineData(5, WatchStatus.OnHold, new string[0])]
    [InlineData(4, WatchStatus.OnHold, new string[0])]
    [InlineData(8, WatchStatus.Watching, new[] { "Episode 8 (5)", "OnHold -> Watching" })]
    public void ACompletionIDontKnowTheDayOfIsTakenBack(int lowerTo, WatchStatus status, string[] written)
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12), lowerTo, At(10, Completed("Completed from OnHold", 5))),
            Entry(status, Math.Max(lowerTo, 5)), ["Completed from OnHold (5)"], written);
    }

    [Theory]
    [InlineData("Rewatching -> Completed", 3, WatchStatus.Rewatching, new string[0])]
    [InlineData("Rewatching -> Completed", 6, WatchStatus.Rewatching, new[] { "Episode 6 (3)" })]
    [InlineData("OnHold -> Completed", 3, WatchStatus.OnHold, new string[0])]
    [InlineData("Dropped -> Completed", 6, WatchStatus.Rewatching, new[] { "Episode 6 (3)", "Dropped -> Rewatching" })]
    public void BackingOutIsTakenBack(string detail, int lowerTo, WatchStatus status, string[] written)
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo, rewatchCount: 1), lowerTo, At(10, Status(detail, 3))),
            Entry(status, lowerTo, LongAgo, rewatchCount: 1), [$"{detail} (3)"], written);
        // Without a finish date it was a rewatch all the same.
        AssertPlan(Plan(Entry(WatchStatus.Completed, 12), lowerTo, At(10, Status(detail, 3))), Entry(status, lowerTo), [$"{detail} (3)"], written);
    }

    // A completion that holds a count can only have ended at the total.
    [Fact]
    public void ACompletionThatASyncHasOvertakenEndsIt()
    {
        Assert.Null(Plan(Entry(WatchStatus.Completed, 9), 5, At(10, Completed("Completed from Watching", 5))));
        Assert.Null(Plan(Entry(WatchStatus.Completed, 9), 5, At(10, Added(WatchStatus.Completed))));
    }

    [Fact]
    public void AnAdditionAsCompletedBecomesOneAsWatching()
    {
        var today = Entry(WatchStatus.Completed, 12, Today);

        AssertPlan(
            Plan(today, 0, At(10, Added(WatchStatus.Completed), Count(0, 12))),
            Entry(WatchStatus.Watching, 0), ["Episode 12 (0)", "Added as Completed"], "Added as Watching");
        AssertPlan(
            Plan(today, 11, At(10, Added(WatchStatus.Completed), Count(0, 12))),
            Entry(WatchStatus.Watching, 11, startedAt: Today), ["Episode 12 (0)", "Added as Completed"], "Added as Watching", "Episode 11 (0)");
    }

    // Added with an older date or none, the log has the addition alone, and it gave the date.
    [Theory]
    [InlineData("2019-05-03")]
    [InlineData(null)]
    public void AnAdditionWithoutItsEpisodesBeganAt0(string? date)
    {
        var entry = Entry(WatchStatus.Completed, 12, date is null ? null : DateOnly.Parse(date), new(2019, 4, 1));

        AssertPlan(
            Plan(entry, 0, At(10, Added(WatchStatus.Completed))),
            Entry(WatchStatus.Watching, 0, startedAt: new(2019, 4, 1)), ["Added as Completed"], "Added as Watching");
        AssertPlan(
            Plan(entry, 5, At(10, Added(WatchStatus.Completed))),
            Entry(WatchStatus.Watching, 5, startedAt: new(2019, 4, 1)), ["Added as Completed"], "Added as Watching", "Episode 5 (0)");
    }

    // The addition doesn't log its score.
    [Fact]
    public void AnAdditionAsCompletedWithAScoreIsSettled()
    {
        Assert.Null(Plan(Entry(WatchStatus.Completed, 12, Today, myScore: 8), 11, At(10, Added(WatchStatus.Completed), Count(0, 12))));
        Assert.Null(Plan(Entry(WatchStatus.Completed, 12, Today), 11, At(10, Added(WatchStatus.Completed)), At(5, Score()), At(4, Score("Score cleared"))));
    }

    [Fact]
    public void TheEpisodesOfAnAdditionAsWatchingAreTakenBackAndTheAdditionStays()
    {
        ActivityLog[] added = At(10, Added(WatchStatus.Watching), Count(0, 5));

        AssertPlan(Plan(Entry(WatchStatus.Watching, 5, startedAt: Today), 0, added), Entry(WatchStatus.Watching, 0), ["Episode 5 (0)"]);
        AssertPlan(
            Plan(Entry(WatchStatus.Watching, 5, startedAt: Today), 2, added), Entry(WatchStatus.Watching, 2, startedAt: Today), ["Episode 5 (0)"], "Episode 2 (0)");
    }

    // --- The smaller raise in place of a completion ---

    [Theory]
    [InlineData("Watching", WatchStatus.Watching, null)]
    [InlineData("PlanToWatch", WatchStatus.Watching, "PlanToWatch -> Watching")]
    [InlineData("OnHold", WatchStatus.Watching, "OnHold -> Watching")]
    [InlineData("Dropped", WatchStatus.Watching, "Dropped -> Watching")]
    [InlineData("Rewatching", WatchStatus.Rewatching, null)]
    public void ItPicksTheAnimeUpAsARaiseDoes(string from, WatchStatus status, string? moved)
    {
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today), 8, At(10, Count(5, 12), Completed($"Completed from {from}"))),
            Entry(status, 8, completedAt: status == WatchStatus.Rewatching ? Today : null),
            ["Episode 12 (5)", $"Completed from {from}"], moved is null ? ["Episode 8 (5)"] : ["Episode 8 (5)", moved]);
    }

    [Fact]
    public void ARewatchThatWasSetAsideIsRewatchingAgain()
    {
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, rewatchCount: 1), 8,
            At(10, Count(5, 12), Status("OnHold -> Rewatching"), Completed("Completed from Rewatching"), Rewatches(1)));

        AssertPlan(
            plan, Entry(WatchStatus.Rewatching, 8),
            ["Episode 12 (5)", "OnHold -> Rewatching", "Completed from Rewatching", "Rewatch count 1"], "Episode 8 (5)", "OnHold -> Rewatching");
    }

    // With the finish date I corrected since, it can't be Watching.
    [Fact]
    public void SoIsOneWhoseFinishDateStays()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Completed, 12, LongAgo), 8,
                At(10, Count(5, 12), Completed("Completed from OnHold")), At(5, Finish("2019-05-03"))),
            Entry(WatchStatus.Rewatching, 8, LongAgo), ["Episode 12 (5)", "Completed from OnHold"], "Episode 8 (5)", "OnHold -> Rewatching");
    }

    [Fact]
    public void FromZeroItFillsInTheStartDate()
    {
        ActivityLog[][] log = [At(10, Count(0, 12), Completed("Completed from Watching"))];

        // Whether the completion filled it in, as "+" and a typed count do, or not.
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today, Today), 3, log), Entry(WatchStatus.Watching, 3, startedAt: Today),
            ["Episode 12 (0)", "Completed from Watching"], "Episode 3 (0)");
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today), 3, log), Entry(WatchStatus.Watching, 3, startedAt: Today),
            ["Episode 12 (0)", "Completed from Watching"], "Episode 3 (0)");
        // Not one that I cleared since, nor beside a finish date that stays.
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, Today), 3, [.. log, At(5, Start("cleared"))]), Entry(WatchStatus.Watching, 3),
            ["Episode 12 (0)", "Completed from Watching"], "Episode 3 (0)");
        AssertPlan(
            Plan(Entry(WatchStatus.Completed, 12, LongAgo), 3, log), Entry(WatchStatus.Watching, 3, LongAgo),
            ["Episode 12 (0)", "Completed from Watching"], "Episode 3 (0)");
    }

    // Set aside since, it stays there, and only the count changes.
    [Fact]
    public void ItLeavesAStatusIChangedAgain()
    {
        AssertPlan(
            Plan(
                Entry(WatchStatus.Dropped, 12, Today), 8,
                At(10, Count(5, 12), Completed("Completed from OnHold")), At(5, Status("Completed -> Dropped"))),
            Entry(WatchStatus.Dropped, 8), ["Episode 12 (5)"], "Episode 8 (5)");
    }

    // --- Several edits at once ---

    [Fact]
    public void ThroughACompletionAndSeveralRaisesInOneGo()
    {
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, Today, LongAgo), 7,
            At(90, Count(0, 4)), At(50, Count(4, 9), Status("OnHold -> Watching")), At(20, Count(9, 11)), At(10, Count(11, 12), Completed("Completed from Watching")));

        AssertPlan(
            plan, Entry(WatchStatus.Watching, 7, startedAt: LongAgo),
            ["Episode 12 (11)", "Completed from Watching", "Episode 11 (9)", "Episode 9 (4)", "OnHold -> Watching"], "Episode 7 (4)", "OnHold -> Watching");
    }

    [Fact]
    public void ThroughACompletionAndPastTheHour()
    {
        var plan = Plan(
            Entry(WatchStatus.Completed, 12, Today, LongAgo), 2,
            At(90, Count(0, 4)), At(50, Count(4, 9), Status("OnHold -> Watching")), At(10, Count(9, 12), Completed("Completed from Watching")));

        // Then an ordinary lowering, of an anime that is On hold at 4.
        AssertPlan(
            plan, Entry(WatchStatus.OnHold, 4, startedAt: LongAgo),
            ["Episode 12 (9)", "Completed from Watching", "Episode 9 (4)", "OnHold -> Watching"]);
    }

    // The count was above the total, which became known, or lower, later.
    [Fact]
    public void ACountThatStillReachesTheEndTakesNoCompletionBack()
    {
        Assert.Null(Plan(Entry(WatchStatus.Completed, 13, Today), 12, At(10, Completed("Completed from Watching"))));
    }

    // --- The clock ---

    [Fact]
    public void ARaiseOverMidnightIsTakenBackFromTheDayBefore()
    {
        var lowered = AppTimeZoneKit.Utc("2026-09-22T00:10+03:00");
        ActivityLog[] log = [Count(0, 3), Status("PlanToWatch -> Watching")];
        foreach (var record in log)
            record.Timestamp = AppTimeZoneKit.Utc("2026-09-21T23:50+03:00");
        var entry = Entry(WatchStatus.Watching, 3, startedAt: Today);

        RaiseTakeBack? To(int count) => RaiseTakeBack.Plan(entry, log.Reverse(), count, 12, lowered, new BroadcastLocalTimeConverter());

        AssertPlan(To(0), Entry(WatchStatus.PlanToWatch, 0), ["Episode 3 (0)", "PlanToWatch -> Watching"]);
        AssertPlan(
            To(1), Entry(WatchStatus.Watching, 1, startedAt: Today), ["Episode 3 (0)", "PlanToWatch -> Watching"], "Episode 1 (0)", "PlanToWatch -> Watching");
    }

    // The clocks go back from 04:00 to 03:00 in Helsinki on 25 October, and forward from 03:00 to 04:00
    // on 28 March. The hour is an hour, whatever they show.
    [Theory]
    [InlineData("2026-10-25T03:50+03:00", "2026-10-25T03:20+02:00", true)] // 30 minutes later
    [InlineData("2026-10-25T03:50+03:00", "2026-10-25T03:51+02:00", false)] // 61 minutes later, and one by the clock
    [InlineData("2027-03-28T02:50+02:00", "2027-03-28T04:20+03:00", true)] // 30 minutes later, and 90 by the clock
    public void AClockChangeLeavesTheHourAsItIs(string raisedAt, string loweredAt, bool isTakenBack)
    {
        var raise = Count(5, 6);
        raise.Timestamp = AppTimeZoneKit.Utc(raisedAt);

        var plan = RaiseTakeBack.Plan(
            Entry(WatchStatus.Watching, 6), [raise], 5, 12, AppTimeZoneKit.Utc(loweredAt), new BroadcastLocalTimeConverter());

        Assert.Equal(isTakenBack, plan is not null);
    }

    // The day of a filled-in date is the local one, which UTC may not have yet, or no longer.
    [Theory]
    [MemberData(nameof(LocalDayKit.FirstAndLastMinute), MemberType = typeof(LocalDayKit))]
    public void AFilledInDateIsKnownByItsLocalDay(string zone, string at)
    {
        ActivityLog[] log = [Count(0, 12), Completed("Completed from PlanToWatch")];
        foreach (var record in log)
            record.Timestamp = AppTimeZoneKit.Utc(at);

        var plan = RaiseTakeBack.Plan(
            Entry(WatchStatus.Completed, 12, LocalDayKit.Day, LocalDayKit.Day), log.Reverse(), 0, 12, AppTimeZoneKit.Utc(at).AddMinutes(5),
            LocalDayKit.ConverterIn(zone));

        AssertPlan(plan, Entry(WatchStatus.PlanToWatch, 0), ["Episode 12 (0)", "Completed from PlanToWatch"]);
    }
}
