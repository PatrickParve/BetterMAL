using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Tests.Services.Watching;

// WatchedEpisodes (the episode-counting capability), on made-up logs. A record's time is UTC noon
// unless a test says otherwise, which is the same day in Helsinki. The logs are listed oldest
// first, as the repository hands them out.
public class WatchedEpisodesTests
{
    private static readonly IBroadcastLocalTimeConverter Helsinki = new BroadcastLocalTimeConverter();

    private static DateTimeOffset At(int month, int day, int year = 2026) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);

    private static DateOnly On(int month, int day, int year = 2026) => new(year, month, day);

    private static ActivityLog Record(DateTimeOffset at, ActivityChangeType type, string? detail, int anime = 1, int? previous = null) =>
        new() { AnimeId = anime, Timestamp = at, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous };

    private static ActivityLog Count(DateTimeOffset at, int from, int to, int anime = 1) =>
        Record(at, ActivityChangeType.EpisodeIncremented, $"Episode {to}", anime, from);

    // One edit per episode, a minute apart.
    private static IEnumerable<ActivityLog> OneByOne(DateTimeOffset first, int from, int to) =>
        Enumerable.Range(from + 1, to - from).Select((episode, i) => Count(first.AddMinutes(i), episode - 1, episode));

    private static ActivityLog Status(DateTimeOffset at, string detail, int anime = 1) =>
        Record(at, ActivityChangeType.StatusChanged, detail, anime);

    private static ActivityLog ToRewatching(DateTimeOffset at, int anime = 1) => Status(at, "Completed -> Rewatching", anime);

    private static ActivityLog Completed(DateTimeOffset at) => Record(at, ActivityChangeType.Completed, "Completed");

    private static ActivityLog Removed(DateTimeOffset at) => Record(at, ActivityChangeType.Removed, "Removed from list");

    private static ActivityLog Added(DateTimeOffset at) => Record(at, ActivityChangeType.Added, "Added as Watching");

    // A completion that names the status before it, and holds the count before it where the
    // episodes it filled in have no record.
    private static ActivityLog CompletedFrom(DateTimeOffset at, string status, int anime = 1, int? holding = null) =>
        Record(at, ActivityChangeType.Completed, $"Completed from {status}", anime, holding);

    private static ActivityLog AddedAsCompleted(DateTimeOffset at) => Record(at, ActivityChangeType.Added, "Added as Completed");

    private static ActivityLog FinishDate(DateTimeOffset at, string date) =>
        Record(at, ActivityChangeType.FinishDateChanged, $"Finish date {date}");

    private static ActivityLog RewatchCount(DateTimeOffset at, int count, int anime = 1) =>
        Record(at, ActivityChangeType.RewatchCountChanged, $"Rewatch count {count}", anime);

    private static WatchedEpisodes Read(params ActivityLog[] log) => WatchedEpisodes.From(log, Helsinki);

    private static List<(int Watch, int Episode, DateOnly Day)> Counted(WatchedEpisodes watched) =>
        watched.Counted.Select(c => (c.Watch, c.Episode, c.Day)).ToList();

    // Those of them that are on their day.
    private static List<(int Watch, int Episode, DateOnly Day)> OnTheirDay(WatchedEpisodes watched) =>
        watched.Counted.Where(c => c.OnDay).Select(c => (c.Watch, c.Episode, c.Day)).ToList();

    private static List<(int Anime, int Episode)> OfAnime(WatchedEpisodes watched, bool onDay) =>
        watched.Counted.Where(c => c.OnDay == onDay).Select(c => (c.AnimeId, c.Episode)).ToList();

    private static IEnumerable<(int Watch, int Episode, DateOnly Day)> Episodes(int first, int last, DateOnly day, int watch = 0) =>
        Enumerable.Range(first, last - first + 1).Select(episode => (watch, episode, day));

    // --- An episode counts once per watch --------------------------------------------------

    [Fact]
    public void SeveralEpisodesInOneEditCountOnItsDay()
    {
        var watched = Read(Count(At(5, 1), 0, 3));

        Assert.Equal([.. Episodes(1, 3, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void AnEpisodeTakenBackTheSameDayDoesNotCount()
    {
        var watched = Read(Count(At(5, 4), 8, 9), Count(At(5, 4).AddMinutes(1), 9, 8));

        Assert.Empty(watched.Counted);
    }

    [Fact]
    public void AnEpisodeTakenBackAndMarkedAgainOnALaterDayCountsOnceOnTheFirst()
    {
        var watched = Read(
            Count(At(5, 4), 6, 7),
            Count(At(5, 5), 7, 6),
            Count(At(5, 5).AddMinutes(1), 6, 7));

        Assert.Equal([.. Episodes(7, 7, On(5, 4))], Counted(watched));
    }

    [Fact]
    public void ABurstOfCorrectionsCountsEachEpisodeOnce()
    {
        // The day is read from where it begins to where it ends: the dip to 2 in the middle of
        // it takes nothing off the day before.
        var watched = Read(
            Count(At(5, 4), 0, 4),
            Count(At(5, 5), 4, 12),
            Count(At(5, 5).AddMinutes(1), 12, 11),
            Count(At(5, 5).AddMinutes(2), 11, 12),
            Count(At(5, 5).AddMinutes(3), 12, 2),
            Count(At(5, 5).AddMinutes(4), 2, 12));

        Assert.Equal([.. Episodes(1, 4, On(5, 4)), .. Episodes(5, 12, On(5, 5))], Counted(watched));
    }

    [Fact]
    public void CorrectionsOverSomeWeeksNeverCountMoreThanTheAnimeHas()
    {
        var watched = Read(
            Count(At(5, 1), 0, 8),
            Count(At(5, 8), 8, 16),
            Count(At(5, 15), 16, 14),
            Count(At(5, 15).AddMinutes(1), 14, 20),
            Count(At(5, 22), 20, 19),
            Count(At(5, 29), 19, 24));

        Assert.Equal(Enumerable.Range(1, 24), watched.Counted.Select(c => c.Episode));
    }

    [Theory]
    [InlineData(1)] // both raises on one day
    [InlineData(2)] // on two days
    public void AnEpisodeNoRecordPassedDoesNotCount(int secondDay)
    {
        var watched = Read(Count(At(5, 1), 4, 5), Count(At(5, secondDay).AddHours(1), 6, 7));

        Assert.Equal([(0, 5, On(5, 1)), (0, 7, On(5, secondDay))], Counted(watched));
    }

    [Fact]
    public void RecordsDeletedFromTheMiddleOfADayStayMissing()
    {
        // Episodes 0 to 12 one at a time, with the records of 5 to 8 gone.
        var watched = Read([.. OneByOne(At(5, 1), 0, 4), .. OneByOne(At(5, 1).AddHours(1), 8, 12)]);

        Assert.Equal([.. Episodes(1, 4, On(5, 1)), .. Episodes(9, 12, On(5, 1))], Counted(watched));
    }

    // --- Taking the count back takes its episodes off --------------------------------------

    [Fact]
    public void AnEpisodeTakenBackTheNextDayCountsOnNeitherDay()
    {
        var watched = Read(Count(At(5, 4), 8, 9), Count(At(5, 5), 9, 8));

        Assert.Empty(watched.Counted);
    }

    [Fact]
    public void AnEpisodeTakenBackAfterItsYearEndedLeavesThatYear()
    {
        var watched = Read(
            Count(At(12, 30), 0, 11),
            Count(At(12, 31), 11, 12),
            Count(At(1, 2, 2027), 12, 11));

        Assert.Equal([.. Episodes(1, 11, On(12, 30))], Counted(watched));
    }

    [Fact]
    public void AnEpisodeMarkedAgainSomeDaysLaterCountsOnTheDayOfTheSecondMark()
    {
        var watched = Read(
            Count(At(5, 4), 0, 5),
            Count(At(5, 5), 5, 3),
            Count(At(5, 6), 3, 5));

        Assert.Equal([.. Episodes(1, 3, On(5, 4)), .. Episodes(4, 5, On(5, 6))], Counted(watched));
    }

    [Fact]
    public void ADayThatBeginsLowerTakesTheEarlierMarksOffWithoutARecordOfTheLowering()
    {
        var watched = Read(
            Count(At(9, 27), 0, 1),
            Count(At(9, 28), 1, 2),
            Count(At(9, 30), 0, 1),
            Count(At(9, 30).AddMinutes(1), 1, 2));

        Assert.Equal([.. Episodes(1, 2, On(9, 30))], Counted(watched));
    }

    [Fact]
    public void ADayThatBeginsLowerAlsoTakesOffWhatNoRaiseOfItPassed()
    {
        // The second day begins at 2 and ends at 5, and the log has lost its raise from 3 to 4.
        var watched = Read(
            Count(At(5, 4), 0, 5),
            Count(At(5, 5), 2, 3),
            Count(At(5, 5).AddMinutes(1), 4, 5));

        Assert.Equal(
            [.. Episodes(1, 2, On(5, 4)), .. Episodes(3, 3, On(5, 5)), .. Episodes(5, 5, On(5, 5))],
            Counted(watched));
    }

    // --- A new watch starts at a move to Rewatching or a removal ---------------------------

    [Fact]
    public void ARewatchCountsBesideTheFirstWatch()
    {
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            ToRewatching(At(5, 1)),
            Count(At(5, 20), 0, 12),
            Completed(At(5, 20)));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(1, 12, On(5, 20), watch: 1)], Counted(watched));
    }

    [Fact]
    public void ACountChangedInTheEditThatMovesToRewatchingIsNotWatching()
    {
        // The editor logs the count before the status it was saved with.
        var watched = Read(
            Count(At(5, 1), 0, 9),
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 9, 10),
            Count(At(5, 2).AddMinutes(1), 10, 11));

        Assert.Equal([.. Episodes(10, 11, On(5, 2), watch: 1)], Counted(watched));
    }

    [Fact]
    public void AnAnimeRemovedAndAddedAgainCountsBothWatches()
    {
        var watched = Read(
            Count(At(3, 1), 0, 3),
            Removed(At(3, 2)),
            Added(At(4, 1)),
            Count(At(4, 1).AddMinutes(1), 0, 3));

        Assert.Equal([.. Episodes(1, 3, On(3, 1)), .. Episodes(1, 3, On(4, 1), watch: 1)], Counted(watched));
    }

    [Fact]
    public void AnAddOnItsOwnIsNotANewWatch()
    {
        // After a transfer the log can hold two adds of one anime.
        var watched = Read(
            Added(At(3, 1)),
            Count(At(3, 1).AddMinutes(1), 0, 3),
            Added(At(4, 1)),
            Count(At(4, 1).AddMinutes(1), 1, 3));

        Assert.Equal([.. Episodes(1, 1, On(3, 1)), .. Episodes(2, 3, On(4, 1))], Counted(watched));
    }

    [Fact]
    public void UndoingACompletionIsNotANewWatch()
    {
        var watched = Read(
            Count(At(5, 1), 9, 12),
            Completed(At(5, 1)),
            Status(At(5, 1).AddMinutes(1), "Completed -> Watching"),
            Count(At(5, 1).AddMinutes(2), 12, 11),
            Count(At(5, 1).AddMinutes(3), 11, 12),
            Completed(At(5, 1).AddMinutes(3)));

        Assert.Equal([.. Episodes(10, 12, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void TakingTheCountBackInOneWatchLeavesTheOthers()
    {
        var watched = Read(
            Count(At(3, 1), 0, 12),
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 0, 3),
            Count(At(6, 1), 3, 1));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(1, 1, On(5, 2), watch: 1)], Counted(watched));
    }

    [Theory]
    [InlineData("OnHold")]
    [InlineData("Dropped")]
    public void ARewatchPickedUpAgainGoesOnInItsOwnWatch(string setAside)
    {
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 0, 2),
            Status(At(5, 3), $"Rewatching -> {setAside}"),
            Count(At(6, 3), 2, 3),
            Status(At(6, 3), $"{setAside} -> Rewatching"));

        Assert.Equal(
            [.. Episodes(1, 12, On(3, 1)), .. Episodes(1, 2, On(5, 2), watch: 1), .. Episodes(3, 3, On(6, 3), watch: 1)],
            Counted(watched));
    }

    [Fact]
    public void ARewatchMovedBetweenOnHoldAndDroppedIsStillTheSameWhenPickedUp()
    {
        var watched = Read(
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 0, 2),
            Status(At(5, 3), "Rewatching -> OnHold"),
            Status(At(5, 4), "OnHold -> Dropped"),
            Count(At(6, 3), 2, 3),
            Status(At(6, 3), "Dropped -> Rewatching"));

        Assert.Equal([.. Episodes(1, 2, On(5, 2), watch: 1), .. Episodes(3, 3, On(6, 3), watch: 1)], Counted(watched));
    }

    [Theory]
    [InlineData("OnHold")]
    [InlineData("Dropped")]
    public void AFinishedAnimePickedUpWithNoRewatchInTheLogBeginsANewWatch(string setAside)
    {
        // Set back to 4 by a sync, which logs nothing.
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            Status(At(5, 1), $"Completed -> {setAside}"),
            Count(At(6, 3), 4, 5),
            Status(At(6, 3), $"{setAside} -> Rewatching"));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(5, 5, On(6, 3), watch: 1)], Counted(watched));
    }

    [Fact]
    public void ChoosingRewatchingStartsOverThoughARewatchWasOnHold()
    {
        // The count goes back to 0 with it, so nothing is picked up again.
        var watched = Read(
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 0, 2),
            Status(At(5, 3), "Rewatching -> OnHold"),
            Count(At(6, 3), 2, 0),
            Status(At(6, 3), "OnHold -> Rewatching"),
            Count(At(6, 4), 0, 1));

        Assert.Equal([.. Episodes(1, 2, On(5, 2), watch: 1), .. Episodes(1, 1, On(6, 4), watch: 2)], Counted(watched));
    }

    [Fact]
    public void ARewatchThatEndedIsNotPickedUpAgain()
    {
        // Finished once more in May, so what is picked up in June is the next rewatch.
        var watched = Read(
            ToRewatching(At(5, 1)),
            Count(At(5, 2), 0, 12),
            Completed(At(5, 2)),
            Status(At(5, 3), "Completed -> OnHold"),
            Count(At(6, 3), 4, 5),
            Status(At(6, 3), "OnHold -> Rewatching"));

        Assert.Equal([.. Episodes(1, 12, On(5, 2), watch: 1), .. Episodes(5, 5, On(6, 3), watch: 2)], Counted(watched));
    }

    [Theory]
    [InlineData("OnHold", 0)] // the reset to 0 that the move itself makes
    [InlineData("OnHold", 1)] // or to a lower count
    [InlineData("PlanToWatch", 7)] // no such anime is picked up again
    [InlineData("Watching", 7)]
    public void AnyOtherCountChangedWithAMoveToRewatchingIsAReset(string from, int to)
    {
        var watched = Read(
            Count(At(5, 2), 0, 2),
            Count(At(6, 3), 2, to),
            Status(At(6, 3), $"{from} -> Rewatching"),
            Count(At(6, 4), to, to + 1));

        Assert.Equal([.. Episodes(1, 2, On(5, 2)), .. Episodes(to + 1, to + 1, On(6, 4), watch: 1)], Counted(watched));
    }

    [Fact]
    public void ARewatchBegunOnMyOtherComputerIsANewWatch()
    {
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            Count(At(5, 1), 3, 4),
            Count(At(5, 2), 4, 5));

        Assert.Equal(
            [.. Episodes(1, 12, On(3, 1)), .. Episodes(4, 4, On(5, 1), watch: 1), .. Episodes(5, 5, On(5, 2), watch: 1)],
            Counted(watched));
        Assert.False(watched.HoldsWatchEnding(1, On(2, 1, 2025)));
        Assert.True(watched.HoldsWatchEnding(1, On(3, 1)));
    }

    [Fact]
    public void ARaiseFromWhereItWasCompletedIsNoNewWatch()
    {
        // MyAnimeList raised the number of episodes, and the count goes on from 12.
        var watched = Read(Count(At(3, 1), 0, 12), Completed(At(3, 1)), Count(At(5, 1), 12, 13));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(13, 13, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void AStatusLoggedSinceTheCompletionSaysWhereTheRaiseBelongs()
    {
        // Set back to Watching here, so it was no rewatch, and the lowering has no record.
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            Status(At(3, 2), "Completed -> Watching"),
            Count(At(5, 1), 3, 4));

        Assert.Equal([.. Episodes(1, 3, On(3, 1)), .. Episodes(4, 4, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void AnAnimeTheAppCompletedLaterWasCompletedAtTheCountItHad()
    {
        // The last episode on Monday, and the completion alone on Wednesday.
        ActivityLog[] first = [Count(At(3, 2), 0, 12), CompletedFrom(At(3, 4), "Watching")];

        var below = Read([.. first, Count(At(5, 1), 11, 12)]);
        var fromThere = Read([.. first, Count(At(5, 1), 12, 13)]);

        Assert.Equal([.. Episodes(1, 12, On(3, 2)), .. Episodes(12, 12, On(5, 1), watch: 1)], Counted(below));
        Assert.Equal([.. Episodes(1, 12, On(3, 2)), .. Episodes(13, 13, On(5, 1))], Counted(fromThere));
    }

    [Theory]
    [InlineData(5)] // some of it marked before
    [InlineData(0)] // none of it
    public void ACompletionWithoutItsEpisodesWasStillMadeAtTheEnd(int marked)
    {
        // I don't know when I finished it: the completion holds the count before it, and no record
        // says where it ended. The rewatch goes on above that count.
        ActivityLog[] first = marked > 0 ? [Count(At(3, 1), 0, marked)] : [];
        var watched = Read([.. first, CompletedFrom(At(3, 2), "Watching", holding: marked), Count(At(5, 1), 7, 8)]);

        Assert.Equal([(1, 8, On(5, 1))], Counted(watched).Where(c => c.Watch > 0));
        Assert.Equal(marked, watched.Counted.Count(c => c.Watch == 0));
    }

    [Fact]
    public void ACompletionTheLogHasNoCountForWasMadeAtTheEndToo()
    {
        // As an earlier version logged an anime completed from its first count.
        var watched = Read(Completed(At(3, 1)), Count(At(5, 1), 7, 8));

        Assert.Equal([(1, 8, On(5, 1))], Counted(watched));
        Assert.False(watched.HoldsWatchEnding(1, On(3, 1)));
    }

    [Fact]
    public void AnAnimeAddedAsCompletedWasCompletedThen()
    {
        var watched = Read(AddedAsCompleted(At(3, 1)), Count(At(3, 1), 0, 12), Count(At(5, 1), 3, 4));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(4, 4, On(5, 1), watch: 1)], Counted(watched));
    }

    // --- A rewatch in the log ---------------------------------------------------------------

    [Theory]
    [InlineData(2024)] // rewatched since the log began, older rewatches perhaps in the count
    [InlineData(2022)] // more rewatches in the log than in the count
    public void ARewatchInTheLogCountsOnItsOwnDaysAndDoesNotHoldTheFirstWatch(int finishedIn)
    {
        var watched = Read(
            ToRewatching(At(9, 1)),
            Count(At(9, 10), 0, 12),
            Completed(At(9, 10)));

        Assert.Equal(1, watched.RewatchesInLog(1));
        Assert.Equal([.. Episodes(1, 12, On(9, 10), watch: 1)], Counted(watched));
        Assert.False(watched.HoldsWatchEnding(1, On(7, 10, finishedIn)));
    }

    [Fact]
    public void EachCompletedRewatchIsHeldAndOnlyForItsAnime()
    {
        var watched = Read(
            ToRewatching(At(8, 1)),
            Completed(At(8, 2)),
            ToRewatching(At(9, 1)),
            Completed(At(9, 2)));

        Assert.Equal(2, watched.RewatchesInLog(1));
        Assert.Equal(0, watched.RewatchesInLog(2));
    }

    [Fact]
    public void TwoMovesToRewatchingBeforeOneCompletionAreOneRewatch()
    {
        var watched = Read(
            ToRewatching(At(9, 1)),
            Status(At(9, 2), "Rewatching -> Watching"),
            Status(At(9, 3), "Watching -> Rewatching"),
            Completed(At(9, 10)));

        Assert.Equal(1, watched.RewatchesInLog(1));
    }

    [Fact]
    public void AMoveToRewatchingThatIsNeverCompletedIsNotARewatch()
    {
        var watched = Read(ToRewatching(At(9, 1)), Count(At(9, 2), 0, 2), Status(At(9, 3), "Rewatching -> OnHold"));

        Assert.Equal(0, watched.RewatchesInLog(1));
    }

    [Fact]
    public void ACompletionWithNoMoveBeforeItIsNotARewatch()
    {
        var watched = Read(Count(At(9, 1), 0, 12), Completed(At(9, 1)));

        Assert.Equal(0, watched.RewatchesInLog(1));
    }

    [Fact]
    public void ARemovalBetweenTheMoveAndTheCompletionLeavesNoRewatch()
    {
        var watched = Read(
            ToRewatching(At(9, 1)),
            Removed(At(9, 2)),
            Added(At(9, 3)),
            Count(At(9, 3).AddMinutes(1), 0, 12),
            Completed(At(9, 3).AddMinutes(1)));

        Assert.Equal(0, watched.RewatchesInLog(1));
    }

    [Theory]
    [InlineData("Rewatching")]
    [InlineData("OnHold")] // set aside before it was given up
    public void BackingOutOfARewatchLeavesNoneThoughItsEpisodesCount(string from)
    {
        var watched = Read(
            ToRewatching(At(9, 1)),
            Count(At(9, 2), 0, 2),
            Record(At(9, 3), ActivityChangeType.StatusChanged, $"{from} -> Completed", previous: 2));

        Assert.Equal(0, watched.RewatchesInLog(1));
        Assert.Empty(watched.FinishedRewatches);
        Assert.Equal([.. Episodes(1, 2, On(9, 2), watch: 1)], Counted(watched));
    }

    [Theory]
    [InlineData("Rewatching")]
    [InlineData("OnHold")]
    public void ACompletionAfterBackingOutEndsNoRewatch(string from)
    {
        ActivityLog[] backedOut =
            [ToRewatching(At(9, 1)), Count(At(9, 2), 0, 2), Status(At(9, 3), $"{from} -> Completed")];

        Assert.Equal(0, Read([.. backedOut, Completed(At(10, 1))]).RewatchesInLog(1));
        // Rewatched in earnest after it.
        Assert.Equal(1, Read([.. backedOut, ToRewatching(At(10, 1)), Count(At(10, 2), 0, 12), Completed(At(10, 2))]).RewatchesInLog(1));
    }

    [Fact]
    public void ARewatchFinishedHereAndBegunElsewhereIsHeld()
    {
        // The first watch is from before the log.
        var watched = Read(
            Count(At(9, 1), 10, 11),
            Count(At(9, 2), 11, 12),
            CompletedFrom(At(9, 2), "Rewatching"),
            RewatchCount(At(9, 2), 1));

        Assert.Equal(1, watched.RewatchesInLog(1));
        Assert.Equal([new FinishedRewatch(1, On(9, 2))], watched.FinishedRewatches);
        // Its episodes are the rewatch's, so the finish date still counts the first watch.
        Assert.False(watched.HoldsWatchEnding(1, On(3, 1)));
        Assert.Equal([11, 12], watched.Counted.Select(c => c.Episode));
    }

    [Fact]
    public void ARewatchBegunElsewhereAfterAWatchInTheLogIsHeldOnce()
    {
        var watched = Read(
            Count(At(3, 1), 0, 12),
            CompletedFrom(At(3, 1), "Watching"),
            Count(At(9, 1), 10, 11),
            Count(At(9, 2), 11, 12),
            CompletedFrom(At(9, 2), "Rewatching"),
            RewatchCount(At(9, 2), 1));

        Assert.Equal(1, watched.RewatchesInLog(1));
        Assert.Equal(
            [.. Episodes(1, 12, On(3, 1)), .. Episodes(11, 11, On(9, 1), watch: 1), .. Episodes(12, 12, On(9, 2), watch: 1)],
            Counted(watched));
    }

    [Fact]
    public void ACompletionFromRewatchingWithoutANewCountDoesNotSayItWasFinished()
    {
        var watched = Read(Count(At(9, 1), 10, 11), CompletedFrom(At(9, 2), "Rewatching"));

        Assert.Equal(0, watched.RewatchesInLog(1));
        Assert.Empty(watched.FinishedRewatches);
    }

    // --- The rewatches I finished --------------------------------------------------------------

    [Fact]
    public void ARewatchIsFinishedOnTheDayItWasCompleted()
    {
        var watched = Read(
            ToRewatching(At(12, 10)),
            Count(At(12, 11), 0, 11),
            ToRewatching(At(12, 12), anime: 2),
            Count(At(12, 13), 0, 3, anime: 2),
            Count(At(1, 5, 2027), 11, 12),
            Completed(At(1, 5, 2027)));

        // Anime 2 is still under way.
        Assert.Equal([new FinishedRewatch(1, On(1, 5, 2027))], watched.FinishedRewatches);
    }

    [Fact]
    public void ARewatchFinishedWhilePickingItUpIsFinishedOnce()
    {
        // The last episode, pressed while the rewatch was on hold.
        var watched = Read(
            ToRewatching(At(9, 1)),
            Count(At(9, 2), 0, 11),
            Status(At(9, 3), "Rewatching -> OnHold"),
            Count(At(10, 1), 11, 12),
            Status(At(10, 1), "OnHold -> Rewatching"),
            CompletedFrom(At(10, 1), "Rewatching"),
            RewatchCount(At(10, 1), 2));

        Assert.Equal([new FinishedRewatch(1, On(10, 1))], watched.FinishedRewatches);
        Assert.Equal(1, watched.RewatchesInLog(1));
        Assert.Equal([.. Episodes(1, 11, On(9, 2), watch: 1), .. Episodes(12, 12, On(10, 1), watch: 1)], Counted(watched));
    }

    // Every episode was marked before I put it on hold, so choosing Completed raises nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // begun elsewhere
    public void ARewatchFinishedFromOnHoldWithNothingLeftToMarkIsFinished(bool begunInTheLog)
    {
        ActivityLog[] begun = [ToRewatching(At(9, 1)), Count(At(9, 2), 0, 12), Status(At(9, 3), "Rewatching -> OnHold")];
        var watched = Read(
        [
            .. begunInTheLog ? begun : [],
            Status(At(10, 1), "OnHold -> Rewatching"), CompletedFrom(At(10, 1), "Rewatching"), RewatchCount(At(10, 1), 2),
        ]);

        Assert.Equal(1, watched.RewatchesInLog(1));
        Assert.Equal(begunInTheLog ? [new FinishedRewatch(1, On(10, 1))] : [], watched.FinishedRewatches);
        Assert.Equal(begunInTheLog ? [.. Episodes(1, 12, On(9, 2), watch: 1)] : [], Counted(watched));
    }

    [Fact]
    public void ARewatchWithNothingMarkedIsNotOneIFinished()
    {
        // Begun after a watch the log has, and set back to Completed as an earlier version did.
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            ToRewatching(At(9, 1)),
            Completed(At(10, 1)));

        Assert.Empty(watched.FinishedRewatches);
        Assert.Equal(1, watched.RewatchesInLog(1));
    }

    // --- Whether the log holds the watch that ended on a finish date -------------------------

    [Fact]
    public void AnAnimeFinishedBeforeTheLogAndRewatchedInItKeepsItsFinishDate()
    {
        var watched = Read(ToRewatching(At(9, 1)), Count(At(9, 10), 0, 12));

        Assert.False(watched.HoldsWatchEnding(1, On(7, 10, 2024)));
        Assert.Equal([.. Episodes(1, 12, On(9, 10), watch: 1)], Counted(watched));
    }

    [Fact]
    public void ARewatchOnHoldDoesNotHoldTheFirstWatch()
    {
        var watched = Read(
            ToRewatching(At(9, 1)),
            Count(At(9, 2), 0, 2),
            Status(At(9, 3), "Rewatching -> OnHold"));

        Assert.False(watched.HoldsWatchEnding(1, On(7, 10, 2025)));
        Assert.Equal([.. Episodes(1, 2, On(9, 2), watch: 1)], Counted(watched));
    }

    [Fact]
    public void ARewatchInTheFinishDatesOwnYearDoesNotHoldTheFirstWatch()
    {
        // Finished in March, before the log, and rewatched in October.
        var watched = Read(ToRewatching(At(10, 1)), Count(At(10, 2), 0, 12), Completed(At(10, 2)));

        Assert.False(watched.HoldsWatchEnding(1, On(3, 5)));
    }

    [Fact]
    public void EpisodesMarkedInALaterYearBelongToALaterWatch()
    {
        // Finished in 2024, then set back to Watching with no move to Rewatching.
        var watched = Read(Status(At(5, 1), "Completed -> Watching"), Count(At(5, 2), 0, 2));

        Assert.False(watched.HoldsWatchEnding(1, On(7, 10, 2024)));
        Assert.Equal([.. Episodes(1, 2, On(5, 2))], Counted(watched));
    }

    [Theory]
    [InlineData(2026, 3, 20, true)] // the year of the episodes
    [InlineData(2026, 3, 1, true)] // a day before the first of them: the year decides
    [InlineData(2027, 1, 5, true)] // a later year
    [InlineData(2025, 12, 31, false)] // an earlier year
    public void TheLogHoldsAWatchItHasEpisodesOfNoLaterThanTheFinishDatesYear(int year, int month, int day, bool holds)
    {
        // Eleven of twelve episodes.
        var watched = Read(Count(At(3, 10), 0, 11));

        Assert.Equal(holds, watched.HoldsWatchEnding(1, On(month, day, year)));
        Assert.Equal(11, watched.Counted.Count);
        Assert.False(watched.HoldsWatchEnding(2, On(month, day, year)));
    }

    [Fact]
    public void AWatchThatRunsOverNewYearIsHeldFromTheOldOne()
    {
        // Ten episodes in December, and Completed chosen in January with no record of the last two.
        var watched = Read(Count(At(12, 20), 0, 10), Completed(At(1, 5, 2027)));

        Assert.True(watched.HoldsWatchEnding(1, On(1, 5, 2027)));
        Assert.Equal([.. Episodes(1, 10, On(12, 20))], Counted(watched));
    }

    [Fact]
    public void EpisodesAllTakenBackDoNotHoldAWatch()
    {
        var watched = Read(Count(At(5, 1), 0, 2), Count(At(5, 2), 2, 0));

        Assert.False(watched.HoldsWatchEnding(1, On(6, 1)));
    }

    // --- Days, edits and records that can't be read ------------------------------------------

    [Fact]
    public void ADayEndsAtMidnightInHelsinki()
    {
        // 23:30 on 1 June and 00:30 on 2 June there, which are both 1 June in UTC.
        var watched = Read(
            Count(new DateTimeOffset(2026, 6, 1, 20, 30, 0, TimeSpan.Zero), 0, 1),
            Count(new DateTimeOffset(2026, 6, 1, 21, 30, 0, TimeSpan.Zero), 1, 2));

        Assert.Equal([(0, 1, On(6, 1)), (0, 2, On(6, 2))], Counted(watched));
    }

    [Fact]
    public void ALaterDayThatGoesDownAndPartOfTheWayUpCountsNothing()
    {
        var watched = Read(
            Count(At(5, 4), 0, 5),
            Count(At(5, 5), 5, 2),
            Count(At(5, 5).AddMinutes(1), 2, 4));

        Assert.Equal([.. Episodes(1, 4, On(5, 4))], Counted(watched));
    }

    [Fact]
    public void TwoCountChangesInOneEditBothCount()
    {
        var watched = Read(Count(At(5, 1), 0, 3), Count(At(5, 1), 3, 5));

        Assert.Equal([.. Episodes(1, 5, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void EditsOfDifferentAnimeAtOneTimeAreSeparateEdits()
    {
        var watched = Read(
            Count(At(5, 1), 0, 3, anime: 2),
            ToRewatching(At(5, 1), anime: 1),
            Count(At(5, 2), 0, 1, anime: 1));

        Assert.Equal(
            [new CountedEpisode(1, 1, 1, On(5, 2)), new CountedEpisode(2, 0, 1, On(5, 1)),
             new CountedEpisode(2, 0, 2, On(5, 1)), new CountedEpisode(2, 0, 3, On(5, 1))],
            watched.Counted);
    }

    [Fact]
    public void ARecordThatCannotBeReadIsSkipped()
    {
        // Unreadable ones first and last on the day, so that neither begins nor ends it.
        var watched = Read(
            Record(At(5, 1), ActivityChangeType.EpisodeIncremented, "Episode 9"), // no count before it
            Count(At(5, 1).AddMinutes(1), 0, 2),
            Record(At(5, 1).AddMinutes(2), ActivityChangeType.EpisodeIncremented, "Episode two", previous: 2),
            Record(At(5, 1).AddMinutes(3), ActivityChangeType.EpisodeIncremented, null, previous: 2),
            Record(At(5, 1).AddMinutes(4), ActivityChangeType.ScoreChanged, "Score 8"),
            Count(At(5, 1).AddMinutes(5), 2, 3),
            Record(At(5, 1).AddMinutes(6), ActivityChangeType.EpisodeIncremented, "12", previous: 3));

        Assert.Equal([.. Episodes(1, 3, On(5, 1))], Counted(watched));
    }

    [Fact]
    public void ARecordOfAnotherKindIsNoCountChangeHoweverItReads()
    {
        var watched = Read(
            Count(At(5, 1), 0, 3),
            ToRewatching(At(5, 2)),
            Removed(At(5, 3)),
            // Reads like a count change, with a count before it, and is none.
            Record(At(5, 1), ActivityChangeType.StatusChanged, "Episode 9", anime: 2, previous: 0));

        Assert.Equal([.. Episodes(1, 3, On(5, 1))], Counted(watched));
    }

    // --- Larger steps fill a day up to 30 episodes -------------------------------------------

    [Theory]
    [InlineData(40, 70, 30)]
    [InlineData(40, 71, 0)]
    [InlineData(0, 30, 30)]
    [InlineData(100, 130, 30)]
    public void TheNumberOfEpisodesDecidesNotWhichTheyAre(int from, int to, int onTheDay)
    {
        var watched = Read(Count(At(1, 5, 2027), from, to));

        Assert.Equal(to - from, watched.Counted.Count);
        Assert.Equal(onTheDay, watched.Counted.Count(c => c.OnDay));
        Assert.All(watched.Counted, c => Assert.Equal(On(1, 5, 2027), c.Day));
    }

    [Fact]
    public void AStepThatCompletesWithinTheLimitIsAllOnTheDay()
    {
        // Nichijou, chosen Completed at 3 of 26.
        var watched = Read(Count(At(1, 5, 2027), 3, 26), CompletedFrom(At(1, 5, 2027), "OnHold"));

        Assert.Equal([.. Episodes(4, 26, On(1, 5, 2027))], OnTheirDay(watched));
        Assert.Equal(23, watched.Counted.Count);
    }

    [Fact]
    public void TheLimitIsOverAllAnimeTogetherAndASmallerStepStillFits()
    {
        var watched = Read(
            Count(At(1, 5, 2027), 0, 20, anime: 3),
            Count(At(1, 5, 2027).AddHours(1), 5, 17, anime: 1),
            Count(At(1, 5, 2027).AddHours(2), 10, 15, anime: 2),
            // The next day has room of its own.
            Count(At(1, 6, 2027), 0, 30, anime: 4));

        Assert.Equal(Enumerable.Range(6, 12).Select(e => (1, e)), OfAnime(watched, onDay: false));
        Assert.Equal(25, watched.Counted.Count(c => c.OnDay && c.Day == On(1, 5, 2027)));
        Assert.Equal(30, watched.Counted.Count(c => c.OnDay && c.Day == On(1, 6, 2027)));
    }

    [Fact]
    public void ASingleEpisodeAlwaysCountsOnTheDay()
    {
        var full = Count(At(1, 5, 2027), 0, 30, anime: 2);
        var watched = Read([full, .. OneByOne(At(1, 5, 2027).AddHours(1), 5, 8), Count(At(1, 5, 2027).AddHours(2), 8, 10)]);

        // Three presses on a full day, which then takes no step of two.
        Assert.Equal([(1, 6), (1, 7), (1, 8)], OfAnime(watched, onDay: true).Where(c => c.Anime == 1));
        Assert.Equal([(1, 9), (1, 10)], OfAnime(watched, onDay: false));
    }

    [Fact]
    public void ADayAbove30FromSingleEpisodesStillTakesMoreOfThem()
    {
        var watched = Read([.. OneByOne(At(1, 5, 2027).AddHours(-2), 0, 35)]);

        Assert.Equal([.. Episodes(1, 35, On(1, 5, 2027))], OnTheirDay(watched));
    }

    [Fact]
    public void WhatIsLeftOfAStepDecides()
    {
        // 35 episodes on Monday, of which Tuesday leaves 15.
        var watched = Read(
            Count(At(1, 4, 2027), 5, 40),
            Count(At(1, 5, 2027), 40, 20));

        Assert.Equal([.. Episodes(6, 20, On(1, 4, 2027))], OnTheirDay(watched));
        Assert.Equal(15, watched.Counted.Count);
    }

    [Fact]
    public void AStepWithOneEpisodeLeftCountsOnAFullDay()
    {
        var watched = Read(
            Count(At(1, 4, 2027), 0, 30, anime: 2),
            Count(At(1, 4, 2027).AddHours(1), 5, 40),
            Count(At(1, 5, 2027), 40, 6));

        Assert.Equal((1, 6), Assert.Single(OfAnime(watched, onDay: true), c => c.Anime == 1));
        Assert.Empty(OfAnime(watched, onDay: false));
    }

    [Fact]
    public void AnEpisodeMarkedAgainTheSameDayGoesByTheLastRaiseThatPassedIt()
    {
        // 40 in one step, the last of them taken back and marked again by itself.
        var watched = Read(
            Count(At(1, 5, 2027), 5, 45),
            Count(At(1, 5, 2027).AddMinutes(1), 45, 44),
            Count(At(1, 5, 2027).AddMinutes(2), 44, 45));

        Assert.Equal([.. Episodes(45, 45, On(1, 5, 2027))], OnTheirDay(watched));
        Assert.Equal(40, watched.Counted.Count);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void TheOrderIsTheLogsAlsoAtOneMoment(int first, int second)
    {
        // Two anime saved at the same instant, the first of them as they were stored.
        var watched = Read(
            Count(At(1, 5, 2027), 10, 30, anime: first),
            Count(At(1, 5, 2027), 10, 30, anime: second));

        Assert.All(OfAnime(watched, onDay: true), c => Assert.Equal(first, c.Anime));
        Assert.All(OfAnime(watched, onDay: false), c => Assert.Equal(second, c.Anime));
        Assert.Equal(40, watched.Counted.Count);
    }

    // --- A step held back --------------------------------------------------------------------

    [Fact]
    public void ABigStepCountsForItsDateAndNotOnTheDay()
    {
        // Gintama from 138 to 190.
        var watched = Read(Count(At(1, 5, 2027), 138, 190));

        Assert.Equal([.. Episodes(139, 190, On(1, 5, 2027))], Counted(watched));
        Assert.Empty(OnTheirDay(watched));
        Assert.True(watched.HoldsWatchEnding(1, On(1, 5, 2027)));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)] // the same step without the completion
    public void ABigStepThatCompletesHasItsLastEpisodeOnTheDay(bool completes, int onTheDay)
    {
        ActivityLog[] completion = completes ? [CompletedFrom(At(1, 5, 2027), "OnHold")] : [];
        var watched = Read([
            Count(At(1, 5, 2027), 138, 201), .. completion,
            // It has taken up its one place of the 30, or none.
            Count(At(1, 5, 2027).AddHours(1), 0, 30, anime: 2)]);

        Assert.Equal(63, watched.Counted.Count(c => c.AnimeId == 1));
        Assert.Equal(Enumerable.Repeat((1, 201), onTheDay), OfAnime(watched, onDay: true).Where(c => c.Anime == 1));
        Assert.Equal(completes ? 0 : 30, watched.Counted.Count(c => c.AnimeId == 2));
    }

    [Fact]
    public void TheLastEpisodeIsNotOnTheDayOnceItIsTakenBack()
    {
        var watched = Read(
            Count(At(1, 5, 2027), 138, 201),
            CompletedFrom(At(1, 5, 2027), "OnHold"),
            Status(At(1, 6, 2027), "Completed -> Watching"),
            Count(At(1, 6, 2027), 201, 200));

        Assert.Equal([.. Episodes(139, 200, On(1, 5, 2027))], Counted(watched));
        Assert.Empty(OnTheirDay(watched));
    }

    [Fact]
    public void AWholeRewatchInOneStepIsHeldBackThoughItStartsFrom0()
    {
        var watched = Read(
            ToRewatching(At(1, 4, 2027)),
            Count(At(1, 5, 2027), 0, 201),
            CompletedFrom(At(1, 5, 2027), "Rewatching"),
            RewatchCount(At(1, 5, 2027), 1));

        Assert.Equal(201, watched.Counted.Count);
        Assert.Equal([(1, 201, On(1, 5, 2027))], OnTheirDay(watched));
        Assert.Equal([new FinishedRewatch(1, On(1, 5, 2027))], watched.FinishedRewatches);
    }

    // --- A first count over the limit ----------------------------------------------------------

    [Fact]
    public void AddedWhereIWasCountsNothingUntilTheNextEpisode()
    {
        var watched = Read(
            Added(At(1, 5, 2027)),
            Count(At(1, 5, 2027), 0, 138),
            Count(At(1, 12, 2027), 138, 139));

        Assert.Equal([.. Episodes(139, 139, On(1, 12, 2027))], Counted(watched));
        Assert.Single(OnTheirDay(watched));
    }

    [Fact]
    public void CompletedFrom0OverTheLimitIsLeftToTheFinishDate()
    {
        var watched = Read(Count(At(1, 5, 2027), 0, 52), CompletedFrom(At(1, 5, 2027), "PlanToWatch"));

        Assert.Empty(watched.Counted);
        Assert.False(watched.HoldsWatchEnding(1, On(1, 5, 2027)));
    }

    [Fact]
    public void AFirstCountWithinTheLimitCountsOnItsDay()
    {
        var watched = Read(Added(At(1, 5, 2027)), Count(At(1, 5, 2027), 0, 5));

        Assert.Equal([.. Episodes(1, 5, On(1, 5, 2027))], OnTheirDay(watched));
    }

    [Fact]
    public void AFirstCountOverTheLimitTakesNoPlaceOnTheDay()
    {
        var watched = Read(Count(At(1, 5, 2027), 0, 138, anime: 2), Count(At(1, 5, 2027).AddHours(1), 0, 30));

        Assert.Equal([.. Episodes(1, 30, On(1, 5, 2027))], OnTheirDay(watched));
        Assert.Equal(30, watched.Counted.Count);
    }

    // --- Episodes filled in with a finish date -------------------------------------------------

    // Five of twelve episodes in December 2026, and Completed chosen on 5 January 2027 with the
    // given finish date.
    private static ActivityLog[] FilledIn(string finishDate) =>
    [
        Count(At(12, 1), 0, 5),
        Count(At(1, 5, 2027), 5, 12),
        CompletedFrom(At(1, 5, 2027), "Watching"),
        FinishDate(At(1, 5, 2027), finishDate),
    ];

    [Fact]
    public void FilledInEpisodesTakeTheFinishDateAndAreOnNoDay()
    {
        var watched = Read(FilledIn("2026-12-28"));

        Assert.Equal([.. Episodes(1, 5, On(12, 1)), .. Episodes(6, 12, On(12, 28))], Counted(watched));
        Assert.Equal([.. Episodes(1, 5, On(12, 1))], OnTheirDay(watched));
        Assert.True(watched.HoldsWatchEnding(1, On(12, 28)));
    }

    [Theory]
    [InlineData("Finish date 2026-12-10", "2026-12-10")]
    [InlineData("Finish date 2027-01-05", "2027-01-05")] // the day of the completion itself
    [InlineData("Finish date cleared", null)]
    public void AFinishDateCorrectedLaterMovesThemAndOneClearedLeavesThemOut(string correction, string? day)
    {
        var watched = Read([.. FilledIn("2026-12-28"), Record(At(2, 1, 2027), ActivityChangeType.FinishDateChanged, correction)]);

        Assert.Equal(
            day is null ? [] : [.. Episodes(6, 12, DateOnly.Parse(day))],
            Counted(watched).Where(c => c.Episode > 5));
        Assert.Equal([.. Episodes(1, 5, On(12, 1))], OnTheirDay(watched));
    }

    [Fact]
    public void FilledInEpisodesTakeNoPlaceOnTheDay()
    {
        // 40 episodes with a date, then 30 of another anime.
        var watched = Read(
            Count(At(1, 5, 2027), 5, 45),
            CompletedFrom(At(1, 5, 2027), "Watching"),
            FinishDate(At(1, 5, 2027), "2027-01-02"),
            Count(At(1, 5, 2027).AddHours(1), 0, 30, anime: 2));

        Assert.Equal(40, watched.Counted.Count(c => c.Day == On(1, 2, 2027) && !c.OnDay));
        Assert.Equal(30, OfAnime(watched, onDay: true).Count(c => c.Anime == 2));
    }

    [Fact]
    public void AWatchFilledInFrom0IsLeftToTheFinishDate()
    {
        // Twelve episodes, which the day had room for.
        var watched = Read(
            Count(At(1, 5, 2027), 0, 12),
            CompletedFrom(At(1, 5, 2027), "PlanToWatch"),
            FinishDate(At(1, 5, 2027), "2019-05-03"));

        Assert.Empty(watched.Counted);
        Assert.False(watched.HoldsWatchEnding(1, On(5, 3, 2019)));
    }

    [Fact]
    public void AddedAsCompletedWithAFinishDateIsLeftToItToo()
    {
        var watched = Read(
            AddedAsCompleted(At(1, 5, 2027)),
            Count(At(1, 5, 2027), 0, 12),
            FinishDate(At(1, 5, 2027), "2019-05-03"));

        Assert.Empty(watched.Counted);
    }

    [Fact]
    public void ARewatchFilledInFrom0TakesTheFinishDate()
    {
        // The first watch is in the log, so the finish date counts nothing by itself.
        var watched = Read(
            Count(At(3, 1), 0, 12),
            Completed(At(3, 1)),
            ToRewatching(At(4, 1)),
            Count(At(1, 5, 2027), 0, 12),
            CompletedFrom(At(1, 5, 2027), "Rewatching"),
            FinishDate(At(1, 5, 2027), "2027-01-02"),
            RewatchCount(At(1, 5, 2027), 1));

        Assert.Equal([.. Episodes(1, 12, On(3, 1)), .. Episodes(1, 12, On(1, 2, 2027), watch: 1)], Counted(watched));
        Assert.Equal([.. Episodes(1, 12, On(3, 1))], OnTheirDay(watched));
    }

    [Theory]
    [InlineData("Finish date 2027-01-05", 5)] // the edit's own day
    [InlineData("Finish date cleared", 5)]
    [InlineData("Finish date 2027-01-02", 11)] // one episode is no filling in
    public void OtherwiseTheEpisodesStayOnTheirDay(string finishDate, int from)
    {
        var watched = Read(
            Count(At(1, 5, 2027), from, 12),
            CompletedFrom(At(1, 5, 2027), "Watching"),
            Record(At(1, 5, 2027), ActivityChangeType.FinishDateChanged, finishDate));

        Assert.Equal([.. Episodes(from + 1, 12, On(1, 5, 2027))], OnTheirDay(watched));
    }

    [Fact]
    public void AFinishDateGivenWithoutACompletionMovesNothing()
    {
        var watched = Read(Count(At(1, 5, 2027), 5, 12), FinishDate(At(1, 5, 2027), "2027-01-02"));

        Assert.Equal([.. Episodes(6, 12, On(1, 5, 2027))], OnTheirDay(watched));
    }
}
