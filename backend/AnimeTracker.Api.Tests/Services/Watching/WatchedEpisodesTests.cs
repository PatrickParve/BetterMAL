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

    private static WatchedEpisodes Read(params ActivityLog[] log) => WatchedEpisodes.From(log, Helsinki);

    private static List<(int Watch, int Episode, DateOnly Day)> Counted(WatchedEpisodes watched) =>
        watched.Counted.Select(c => (c.Watch, c.Episode, c.Day)).ToList();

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
}
