using AnimeTracker.Api.Services.ScoreHistory;

namespace AnimeTracker.Api.Tests.Services.ScoreHistory;

// add-score-history-graph design D6/D7 and redesign-score-history design D2, D4
// and D6: ScoreHistoryBuilder is pure, so each case below is a plain unit test
// of records and episodes in, points, airings and markers out.
public class ScoreHistoryBuilderTests
{
    private static readonly DateOnly D0 = new(2026, 10, 30);

    // The app's local day, here simply UTC's, so a record's instant names its date.
    private static DateOnly Utc(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    private static ScoreRecordRow At(DateOnly date, double score, int hour = 12) =>
        new(new DateTimeOffset(date.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero), score);

    private static List<ScoreHistoryPointDto> Points(params ScoreRecordRow[] records) =>
        ScoreHistoryBuilder.BuildPoints(records, Utc);

    private static ScoreHistoryPointDto P(DateOnly date, double score) => new(date, score);

    // ---- an anime's points ----

    [Fact]
    public void TwoRecordsOnOneDateMakeOnePointAtTheLastOfThem()
    {
        var points = Points(At(D0, 8.01, hour: 9), At(D0, 8.03, hour: 18));

        Assert.Equal([P(D0, 8.03)], points);
    }

    [Fact]
    public void TheLastRecordOfADateWinsWhateverOrderTheyArriveIn()
    {
        var points = Points(At(D0, 8.03, hour: 18), At(D0, 8.01, hour: 9));

        Assert.Equal([P(D0, 8.03)], points);
    }

    [Fact]
    public void ARepeatOfThePointBeforeItIsDropped()
    {
        var points = Points(
            At(D0, 8.01),
            At(D0.AddDays(1), 8.02, hour: 9), At(D0.AddDays(1), 8.01, hour: 18),
            At(D0.AddDays(2), 8.03));

        Assert.Equal([P(D0, 8.01), P(D0.AddDays(2), 8.03)], points);
    }

    [Fact]
    public void AMoveThatReturnsWithinADayIsNoChange()
    {
        var points = Points(At(D0, 8.01), At(D0.AddDays(1), 8.02, hour: 9), At(D0.AddDays(1), 8.01, hour: 18));

        Assert.Equal([P(D0, 8.01)], points);
        Assert.False(ScoreHistoryBuilder.HasChanged(points));
    }

    [Fact]
    public void OneRecordIsOnePointAndNoChange()
    {
        var points = Points(At(D0, 8.31));

        Assert.Single(points);
        Assert.False(ScoreHistoryBuilder.HasChanged(points));
    }

    [Fact]
    public void NoRecordsAreNoPointsAndNoChange()
    {
        var points = Points();

        Assert.Empty(points);
        Assert.False(ScoreHistoryBuilder.HasChanged(points));
    }

    [Fact]
    public void TwoDifferentScoresAreAChange()
    {
        Assert.True(ScoreHistoryBuilder.HasChanged(Points(At(D0, 8.31), At(D0.AddDays(3), 8.33))));
    }

    [Fact]
    public void AScoreThatLeavesAndComesBackAcrossDatesIsAChange()
    {
        var points = Points(At(D0, 8.0), At(D0.AddDays(1), 8.1), At(D0.AddDays(2), 8.0));

        Assert.Equal(3, points.Count); // the return is not a repeat of the point before it
        Assert.True(ScoreHistoryBuilder.HasChanged(points));
    }

    [Fact]
    public void ADateIsTheLocalOneNotTheInstantsOwn()
    {
        // 22:30 UTC on the 30th is already the 31st three hours east.
        var record = new ScoreRecordRow(new DateTimeOffset(2026, 10, 30, 22, 30, 0, TimeSpan.Zero), 8.2);

        var points = ScoreHistoryBuilder.BuildPoints([record], instant => DateOnly.FromDateTime(instant.UtcDateTime.AddHours(3)));

        Assert.Equal([P(new DateOnly(2026, 10, 31), 8.2)], points);
    }

    // ---- what aired during an anime's history ----

    // Well after every date used here, so only a test that sets its own now has anything still to air.
    private static readonly DateTimeOffset Now = Instant(D0.AddDays(200));

    private static DateTimeOffset Instant(DateOnly date, int hour = 12, int minute = 0) =>
        new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);

    private static EpisodeRow Ep(int number, DateOnly date, int hour = 17, int minute = 30) => new(number, Instant(date, hour, minute));

    private static List<ScoreHistoryAiringDto> Airings(EpisodeRow[] episodes, params ScoreRecordRow[] records) =>
        ScoreHistoryBuilder.BuildAirings(episodes, records, Now, Utc);

    private static ScoreHistoryAiringDto Aired(DateOnly date, int first, int last, double score) => new(date, first, last, score);

    [Fact]
    public void AnEpisodeCarriesTheScoreItAiredAt()
    {
        // The score moves four hours after the episode, on the same date.
        var day = D0.AddDays(7);
        ScoreRecordRow[] records = [At(D0, 7.85), new(Instant(day, 21, 20), 8.01)];

        Assert.Equal([Aired(day, 12, 12, 7.85)], Airings([Ep(12, day)], records));
        Assert.Equal([P(D0, 7.85), P(day, 8.01)], Points(records));
    }

    [Fact]
    public void AnEpisodeCarriesAChangeFromEarlierThatDay()
    {
        var day = D0.AddDays(7);

        var airings = Airings([Ep(12, day)], At(D0, 7.20), At(day, 7.30, hour: 9));

        Assert.Equal([Aired(day, 12, 12, 7.30)], airings);
    }

    [Fact]
    public void BetweenTwoChangesOnOneDateAnEpisodeCarriesTheFirst()
    {
        // 7.30 is no point of the graph, since the date's last score is, but it is what the episode aired at.
        var day = D0.AddDays(7);
        ScoreRecordRow[] records = [At(D0, 7.20), At(day, 7.30, hour: 9), At(day, 7.41, hour: 21)];

        Assert.Equal([Aired(day, 12, 12, 7.30)], Airings([Ep(12, day)], records));
        Assert.Equal([Aired(day, 12, 12, 7.30)], Airings([Ep(12, day)], records[2], records[1], records[0])); // in any order
        Assert.Equal([P(D0, 7.20), P(day, 7.41)], Points(records));
    }

    [Fact]
    public void EpisodesOnOneDateShareAGroupAtTheEarliestOnesScore()
    {
        // Four episodes an hour apart, the last of them stored first, with a change halfway through.
        var day = D0.AddDays(7);

        var airings = Airings(
            [Ep(8, day, 12, 0), Ep(7, day, 11, 0), Ep(6, day, 10, 0), Ep(5, day, 9, 0)], At(D0, 7.0), At(day, 7.5, hour: 11));

        Assert.Equal([Aired(day, 5, 8, 7.0)], airings);
    }

    [Fact]
    public void AiringsComeOldestFirst()
    {
        var airings = Airings([Ep(13, D0.AddDays(8)), Ep(12, D0.AddDays(1))], At(D0, 7.0));

        Assert.Equal([12, 13], airings.Select(a => a.First));
    }

    [Fact]
    public void ANewAnimesEpisodesFromBeforeItsFirstScoreAreNotCarried()
    {
        // The spec's example: MyAnimeList gives a new anime its first score some days after it premieres.
        var opened = D0.AddDays(-8);

        var airings = Airings([Ep(1, opened), Ep(2, D0.AddDays(-1)), Ep(3, D0.AddDays(6))], At(D0, 7.0));

        Assert.Equal([Aired(D0.AddDays(6), 3, 3, 7.0)], airings);
    }

    [Theory]
    [InlineData(11, 59, false)]
    [InlineData(12, 0, true)]
    public void OnTheFirstScoresDateAnEpisodeCountsFromTheMomentItWasRecorded(int hour, int minute, bool carried)
    {
        Assert.Equal(carried ? [Aired(D0, 12, 12, 7.0)] : [], Airings([Ep(12, D0, hour, minute)], At(D0, 7.0, hour: 12)));
    }

    [Fact]
    public void OfTwoEpisodesOnTheFirstScoresDateOnlyTheOneAfterItIsCarried()
    {
        Assert.Equal([Aired(D0, 2, 2, 7.0)], Airings([Ep(1, D0, hour: 9), Ep(2, D0, hour: 15)], At(D0, 7.0, hour: 12)));
    }

    [Fact]
    public void AnEpisodeAfterTheLastChangeCarriesTheLastScore()
    {
        var airings = Airings([Ep(12, D0.AddDays(15))], At(D0, 7.0), At(D0.AddDays(1), 7.1));

        Assert.Equal([Aired(D0.AddDays(15), 12, 12, 7.1)], airings);
    }

    [Fact]
    public void AnAnimeThatFinishedYearsAgoCarriesNoEpisode()
    {
        var opened = new DateOnly(2020, 4, 1);

        Assert.Empty(Airings([Ep(1, opened), Ep(2, opened.AddDays(7))], At(D0, 8.0), At(D0.AddDays(5), 8.1)));
    }

    [Fact]
    public void AnimeWithNoRecordsCarryNothing()
    {
        Assert.Empty(Airings([Ep(1, D0)]));
    }

    [Fact]
    public void AnEpisodeStillToAirIsNotCarriedNotEvenLaterToday()
    {
        var today = D0.AddDays(14);
        EpisodeRow[] episodes = [Ep(11, D0.AddDays(7)), Ep(12, today, hour: 17), Ep(13, today.AddDays(7))];

        List<ScoreHistoryAiringDto> AsOf(DateTimeOffset now) => ScoreHistoryBuilder.BuildAirings(episodes, [At(D0, 7.0)], now, Utc);

        Assert.Equal([D0.AddDays(7)], AsOf(Instant(today, 17, 29)).Select(a => a.Date));
        Assert.Equal([D0.AddDays(7), today], AsOf(Instant(today, 17, 30)).Select(a => a.Date));
    }

    [Fact]
    public void AnEpisodesDateIsTheLocalOne()
    {
        // 22:30 UTC on the 6th is already the 7th three hours east, where the score had moved that morning.
        ScoreRecordRow[] records = [At(D0, 7.0), new(Instant(D0.AddDays(6), 21, 45), 7.1)];

        var airings = ScoreHistoryBuilder.BuildAirings(
            [Ep(12, D0.AddDays(6), hour: 22)], records, Now, instant => DateOnly.FromDateTime(instant.UtcDateTime.AddHours(3)));

        Assert.Equal([Aired(D0.AddDays(7), 12, 12, 7.1)], airings);
    }

    [Fact]
    public void AnAnimeWithNoPointsCouldHoldNoEpisodes()
    {
        Assert.False(ScoreHistoryBuilder.CouldHoldEpisodes("tv", 12, airedTo: null, []));
        Assert.True(ScoreHistoryBuilder.CouldHoldEpisodes("tv", 12, airedTo: null, [P(D0, 7.0)]));
    }

    // ---- a series' line ----

    // As of the day of its last point unless a test says otherwise, so anything dated later is still to come.
    private static ScoreHistoryDto Series(IReadOnlyList<ScoreHistoryEntry> mainLine, DateOnly? today = null) =>
        ScoreHistoryBuilder.BuildSeries(mainLine, today ?? mainLine.SelectMany(e => e.Points).Select(p => p.Date).DefaultIfEmpty(D0).Max());

    // Finished, with no known last-episode date, unless a test says otherwise.
    private static ScoreHistoryEntry Entry(
        int id, DateOnly? airedFrom, bool hasAired, params ScoreHistoryPointDto[] points) =>
        new(id, $"Anime {id}", id % 2 == 0 ? $"English {id}" : null, $"https://img/{id}.jpg", "tv",
            airedFrom, AiredTo: null, hasAired, CurrentlyAiring: false, points);

    [Fact]
    public void ANewSeasonMovesTheLineOnItsFirstEpisodeDateNotOnItsFirstRecord()
    {
        // The spec's worked example: S1 8.10 and S2 7.90 are recorded on 30.10, so the line reads 8.00.
        // S3's first episode airs on 4 January and its first score, 7.40, is detected on 7 January.
        var jan4 = new DateOnly(2027, 1, 4);
        var jan7 = new DateOnly(2027, 1, 7);
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.10)),
            Entry(2, new DateOnly(2022, 4, 1), true, P(D0, 7.90)),
            Entry(3, jan4, true, P(jan7, 7.40)),
        ]);

        Assert.Equal([P(D0, 8.00), P(jan4, 7.80)], line.Points); // 7 January repeats 7.80 and is dropped
        var marker = Assert.Single(line.Markers);
        Assert.Equal((3, jan4), (marker.AnimeId, marker.Date));
    }

    [Fact]
    public void ALateFirstRecordIsNoChange()
    {
        // Two entries aired years ago; the second's first record comes a week after the first's.
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0)),
            Entry(2, new DateOnly(2021, 4, 1), true, P(D0.AddDays(7), 7.0)),
        ]);

        Assert.Equal([P(D0, 7.5)], line.Points);
        Assert.False(ScoreHistoryBuilder.HasChanged(line.Points));
    }

    [Fact]
    public void AFreshInstallsStaggeredFirstRecordsMakeOnePoint()
    {
        // Each main-line entry's first score is recorded at a different time during setup,
        // some of it past midnight, and no score has moved since.
        var line = Series([
            Entry(1, new DateOnly(2019, 1, 1), true, P(D0, 8.4)),
            Entry(2, new DateOnly(2020, 1, 1), true, P(D0, 7.9)),
            Entry(3, new DateOnly(2021, 1, 1), true, P(D0.AddDays(1), 8.1)),
            Entry(4, new DateOnly(2022, 1, 1), true, P(D0.AddDays(1), 8.6)),
        ]);

        Assert.Single(line.Points);
        Assert.False(ScoreHistoryBuilder.HasChanged(line.Points));
        Assert.Empty(line.Markers);
    }

    [Fact]
    public void AnEntryWithNoFirstEpisodeDateJoinsOnItsFirstPoint()
    {
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0)),
            Entry(2, airedFrom: null, hasAired: true, P(D0.AddDays(5), 6.0)),
        ]);

        Assert.Equal([P(D0, 8.0), P(D0.AddDays(5), 7.0)], line.Points);
    }

    [Fact]
    public void AFirstRecordEarlierThanTheFirstEpisodeDateJoinsOnTheRecord()
    {
        // MyAnimeList's start date for the entry sits later than the day its first score was recorded.
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0)),
            Entry(2, D0.AddDays(10), true, P(D0.AddDays(5), 6.0)),
        ]);

        Assert.Equal([P(D0, 8.0), P(D0.AddDays(5), 7.0)], line.Points);
    }

    [Fact]
    public void AnEntryWithNoPointsCountsNowhere()
    {
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0), P(D0.AddDays(3), 8.2)),
            Entry(2, new DateOnly(2021, 4, 1), hasAired: false), // announced with a score on MyAnimeList, but nothing recorded
        ]);

        Assert.Equal([P(D0, 8.0), P(D0.AddDays(3), 8.2)], line.Points);
    }

    [Fact]
    public void AMainLineWithNoPointsAtAllHasNoLine()
    {
        var line = Series([Entry(1, new DateOnly(2020, 4, 1), true), Entry(2, null, false)]);

        Assert.Empty(line.Points);
        Assert.Empty(line.Markers);
        Assert.False(ScoreHistoryBuilder.HasChanged(line.Points));
    }

    [Fact]
    public void ATieRoundsAwayFromZeroAndRepeatsAreDroppedAfterRounding()
    {
        // 8.25 and 8.00 average exactly 8.125, which a banker's round would print as 8.12.
        // The raw means then differ (8.125, 8.13) but both read 8.13, so the second is a repeat.
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.25)),
            Entry(2, new DateOnly(2021, 4, 1), true, P(D0, 8.00), P(D0.AddDays(1), 8.01)),
        ]);

        Assert.Equal([P(D0, 8.13)], line.Points);
    }

    [Fact]
    public void TheFigureIsTheSeriesPagesOwnMeanRoundedToTwoDecimals()
    {
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.31)),
            Entry(2, new DateOnly(2021, 4, 1), true, P(D0, 7.62)),
            Entry(3, new DateOnly(2022, 4, 1), true, P(D0, 7.99)),
        ]);

        Assert.Equal([P(D0, 7.97)], line.Points); // (8.31 + 7.62 + 7.99) / 3 = 7.9733...
    }

    [Fact]
    public void AnEntryKeepsItsLatestScoreUntilItMovesAgain()
    {
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0), P(D0.AddDays(10), 9.0)),
            Entry(2, new DateOnly(2021, 4, 1), true, P(D0.AddDays(4), 6.0)),
        ]);

        // 30.10: 8.0 and 2's carried-back 6.0 = 7.0; its own point on day 4 repeats it; day 10: 9.0 and 6.0.
        Assert.Equal([P(D0, 7.0), P(D0.AddDays(10), 7.5)], line.Points);
    }

    // ---- markers ----

    private static readonly DateOnly MarkedDay = D0.AddDays(20);

    private static ScoreHistoryEntry Anchor() =>
        Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 8.0), P(D0.AddDays(40), 8.2));

    [Fact]
    public void AnEntryThatAiredInsideTheSpanIsMarkedOnAPointOfTheLine()
    {
        var line = Series([Anchor(), Entry(2, MarkedDay, hasAired: true, P(MarkedDay.AddDays(2), 7.0))]);

        Assert.Equal([new ScoreHistoryMarkerDto(2, "Anime 2", "English 2", "https://img/2.jpg", "tv", MarkedDay, MarkedDay, 8.0)], line.Markers);
        Assert.Contains(line.Points, p => p.Date == MarkedDay);
        Assert.Empty(line.Airings);
        Assert.False(line.EpisodesPending);
    }

    [Fact]
    public void AMarkerHoldsTheScoreFromBeforeItsDate()
    {
        // The spec's example: a third season's own score takes the line from 7.54 to 7.50 on the date it premieres.
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(D0, 7.54)),
            Entry(2, new DateOnly(2021, 4, 1), true, P(D0, 7.54)),
            Entry(3, MarkedDay, hasAired: true, P(MarkedDay, 7.42)),
        ]);

        Assert.Equal((MarkedDay, 7.54), (Assert.Single(line.Markers).Date, line.Markers[0].Score));
        Assert.Equal([P(D0, 7.54), P(MarkedDay, 7.50)], line.Points);
    }

    [Fact]
    public void ASeasonAlreadyOnAirIsMarkedAtTheStart()
    {
        // The spec's example. Nothing comes before the start, so the marker holds the score there.
        var start = new DateOnly(2026, 10, 24);
        var premiere = new DateOnly(2026, 10, 3);
        var line = Series([
            Entry(1, new DateOnly(2020, 4, 1), true, P(start, 8.0)),
            Entry(2, premiere, hasAired: true, P(start, 7.0), P(start.AddDays(9), 7.2)) with { CurrentlyAiring = true },
        ]);

        var marker = Assert.Single(line.Markers);
        Assert.Equal((2, start, premiere, 7.5), (marker.AnimeId, marker.Date, marker.AiredFrom, marker.Score));
        Assert.Equal([P(start, 7.5), P(start.AddDays(9), 7.6)], line.Points); // the line itself starts no earlier
    }

    [Theory]
    [InlineData(-1, false)] // finished the day before the line starts
    [InlineData(0, true)] // on its first date
    [InlineData(30, true)]
    public void AnEntryFromBeforeTheStartIsMarkedUnlessItHadFinishedByThen(int endedAfterStart, bool marked)
    {
        var entry = Entry(2, D0.AddDays(-70), hasAired: true, P(D0, 7.0)) with { AiredTo = D0.AddDays(endedAfterStart) };

        Assert.Equal(marked ? [D0] : [], Series([Anchor(), entry]).Markers.Select(m => m.Date));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntryWithNoLastEpisodeDateIsOnAirOnlyWhileMyAnimeListSaysSo(bool currentlyAiring)
    {
        var entry = Entry(2, D0.AddDays(-70), hasAired: true, P(D0, 7.0)) with { CurrentlyAiring = currentlyAiring };

        Assert.Equal(currentlyAiring ? [D0] : [], Series([Anchor(), entry]).Markers.Select(m => m.Date));
    }

    [Fact]
    public void AKnownLastEpisodeDateDecidesOverALateStatus()
    {
        // MyAnimeList can go on calling a show airing for days after its last episode.
        var entry = Entry(2, D0.AddDays(-70), hasAired: true, P(D0, 7.0)) with { AiredTo = D0.AddDays(-2), CurrentlyAiring = true };

        Assert.Empty(Series([Anchor(), entry]).Markers);
    }

    [Fact]
    public void AMovieOutBeforeTheLineStartsIsNotMarked()
    {
        var movie = Entry(2, D0.AddDays(-4), hasAired: true, P(D0, 7.0)) with { MediaType = "movie" };

        Assert.Empty(Series([Anchor(), movie]).Markers);
        Assert.Empty(Series([Anchor(), movie with { AiredTo = movie.AiredFrom }]).Markers);
    }

    [Fact]
    public void AnEntryThatAiredOnTheFirstDateOfTheLineIsMarked()
    {
        var line = Series([Anchor(), Entry(2, D0, hasAired: true, P(D0, 7.0))]);

        Assert.Equal(D0, Assert.Single(line.Markers).Date);
    }

    [Fact]
    public void AnEntryThatHasNotAiredIsNotMarkedWhateverDateItIsAnnouncedFor()
    {
        var line = Series([Anchor(), Entry(2, MarkedDay, hasAired: false)]);

        Assert.Empty(line.Markers);
        Assert.DoesNotContain(line.Points, p => p.Date == MarkedDay);
    }

    [Fact]
    public void AnEntryThatCameOutAfterTheLastChangeIsMarkedAndTheLineReachesIt()
    {
        // The line last changed a month ago, and the season premiered yesterday with no score yet.
        var today = D0.AddDays(70);
        var line = Series([Anchor(), Entry(2, today.AddDays(-1), hasAired: true)], today);

        Assert.Equal((today.AddDays(-1), 8.2), (Assert.Single(line.Markers).Date, line.Markers[0].Score));
        Assert.Equal([P(D0, 8.0), P(D0.AddDays(40), 8.2), P(today.AddDays(-1), 8.2)], line.Points);
    }

    [Fact]
    public void AnEntryWaitsForAFirstEpisodeDateThatIsStillTomorrow()
    {
        // It aired here this evening, which was already tomorrow in Japan, where MyAnimeList's dates are from.
        var tomorrow = D0.AddDays(60);
        ScoreHistoryEntry[] mainLine = [Anchor(), Entry(2, tomorrow, hasAired: true)];

        Assert.Empty(Series(mainLine, today: tomorrow.AddDays(-1)).Markers);
        Assert.Equal(tomorrow, Assert.Single(Series(mainLine, today: tomorrow).Markers).Date);
    }

    [Fact]
    public void AnAiredEntryWithNoScoreYetIsMarkedAndKeepsItsRepeatedPoint()
    {
        var line = Series([Anchor(), Entry(2, MarkedDay, hasAired: true)]);

        Assert.Equal(MarkedDay, Assert.Single(line.Markers).Date);
        Assert.Equal([P(D0, 8.0), P(MarkedDay, 8.0), P(D0.AddDays(40), 8.2)], line.Points);
    }

    [Fact]
    public void TwoEntriesAiredOnOneDateAreBothMarkedOnOnePoint()
    {
        var line = Series([
            Anchor(),
            Entry(2, MarkedDay, hasAired: true),
            Entry(3, MarkedDay, hasAired: true),
        ]);

        Assert.Equal([2, 3], line.Markers.Select(m => m.AnimeId));
        Assert.Single(line.Points, p => p.Date == MarkedDay);
    }

    [Fact]
    public void MarkersOnTheStartKeepTheMainLinesOrder()
    {
        // The second had been on air for weeks when the first came out, but both stand on the line's first date.
        var line = Series([
            Anchor(),
            Entry(3, D0, hasAired: true),
            Entry(2, D0.AddDays(-20), hasAired: true) with { CurrentlyAiring = true },
        ]);

        Assert.Equal([(3, D0), (2, D0)], line.Markers.Select(m => (m.AnimeId, m.Date)));
    }

    [Fact]
    public void MarkersComeOldestFirst()
    {
        var line = Series([
            Anchor(),
            Entry(3, MarkedDay.AddDays(7), hasAired: true),
            Entry(2, MarkedDay, hasAired: true),
        ]);

        Assert.Equal([2, 3], line.Markers.Select(m => m.AnimeId));
    }
}
