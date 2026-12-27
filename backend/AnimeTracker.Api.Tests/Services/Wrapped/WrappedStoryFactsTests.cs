using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// The facts of a year's story (redesign-wrapped-data design.md D4, D5, tasks.md 2.2, 2.3):
// the time spent, the months, the top series, the watching days, the busiest day and the
// longest streak, each over the 2026 period. The top show is still in all of them.
public class WrappedStoryFactsTests
{
    private const int Minutes24 = 1440;

    // --- The time spent ---

    [Fact]
    public async Task ThePeriodsAnimeStandByTheirTimeInItThenInMyRankingsOrder()
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(1, "Short Favourite", totalEpisodes: 2), 10),
                Finished(Anime(2, "Nine"), 9),
                Finished(Anime(3, "Ten"), 10),
                Finished(Anime(4, "Beta", totalEpisodes: 6), null),
                Finished(Anime(5, "alpha", totalEpisodes: 6), null),
                // Twenty of its episodes were watched before the period.
                Entry(Anime(6, "Long", totalEpisodes: 24), 10, WatchStatus.Watching, episodesWatched: 23),
            ],
            [Episodes(6, On(2026, 7, 1), 20, 23)]);

        Assert.Equal(
            [
                new(3, 12 * Minutes24), new(2, 12 * Minutes24), new(5, 6 * Minutes24), new(4, 6 * Minutes24),
                new(6, 3 * Minutes24), new(1, 2 * Minutes24),
            ],
            facts.ByTime);
    }

    [Fact]
    public async Task TheHoursCountAFilmInTheTimeAndNotInTheEpisodes()
    {
        var facts = await FactsAsync(
        [
            Finished(Anime(1), 8),
            Finished(Anime(2, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 9),
        ]);

        Assert.Equal(new WrappedStoryHoursDto(12 * Minutes24 + 7200, 12, 1), facts.Hours);
    }

    [Fact]
    public async Task NoTimeSpentLeavesTheHoursAndTheSeriesOut()
    {
        var facts = await FactsAsync([Entry(Anime(1), 8, WatchStatus.Completed, new DateOnly(2026, 5, 1), episodesWatched: 0)]);

        Assert.Equal([new(1, 0)], facts.ByTime);
        Assert.Null(facts.Hours);
        Assert.Null(facts.TopSeries);
        Assert.Empty(facts.Namesakes);
    }

    // --- The log's own count ---

    [Fact]
    public async Task WithNothingCountedOnACompletionDateEveryPartIsTheCalendars()
    {
        const int film = 7200;
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 4),
                Entry(Anime(2, mediaType: "movie", totalEpisodes: 1, durationSeconds: film), 9, WatchStatus.Watching),
                // Its completion date is an older year's.
                Entry(Anime(3), 7, WatchStatus.Rewatching, new DateOnly(2020, 3, 1), episodesWatched: 2),
                // Completed in the period, which the log holds.
                Entry(Anime(4, totalEpisodes: 2), 6, WatchStatus.Completed, new DateOnly(2026, 3, 6)),
            ],
            [
                // Two of these five are taken back, and one of the two marked again.
                Episodes(1, On(2026, 3, 1), 0, 5),
                Episodes(1, On(2026, 3, 2), 5, 3),
                Episodes(1, On(2026, 3, 3), 3, 4),
                // Marked, unmarked and marked again the next day.
                Episodes(2, On(2026, 3, 1, 11), 0, 1),
                Episodes(2, On(2026, 3, 1, 12), 1, 0),
                Episodes(2, On(2026, 3, 2), 0, 1),
                StatusChange(3, On(2026, 3, 4), "Completed -> Rewatching"), Episodes(3, On(2026, 3, 4), 12, 0),
                Episodes(3, On(2026, 3, 4, 11), 0, 3),
                Episodes(3, On(2026, 3, 5), 3, 2),
                Episodes(4, On(2026, 3, 6), 0, 2),
            ]);

        var days = facts.WatchingDays!;
        // 4 of anime 1, the film, 2 of anime 3 and 2 of anime 4.
        Assert.Equal(9, days.Episodes);
        Assert.Equal(new WrappedStoryHoursDto(8 * Minutes24 + film, 8, 1), facts.Hours);
        Assert.Equal(days.Episodes, facts.Hours!.Episodes + facts.Hours.Films);
        Assert.Equal(
            [new(2, film), new(1, 4 * Minutes24), new(3, 2 * Minutes24), new(4, 2 * Minutes24)], facts.ByTime);
        Assert.Equal((film, 1), (facts.TopSeries!.Seconds, facts.TopSeries.Episodes));
        // March is the only month with anything finished in it.
        Assert.Equal(days.Episodes, facts.Months!.BiggestEpisodes);
        Assert.Equal((new DateOnly(2026, 3, 2), 1), (facts.BusiestDay!.Date, facts.BusiestDay.Episodes));
        Assert.Equal(
            (new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 4), 3 + 1 + 1 + 2),
            (facts.Streak!.Start, facts.Streak.End, facts.Streak.Episodes));
    }

    [Fact]
    public async Task AnAnimeOnHoldInARewatchIsFinishedInTheYearIFirstFinishedIt()
    {
        List<UserAnimeEntry> entries =
            [Entry(Anime(1), 9, WatchStatus.OnHold, new DateOnly(2025, 7, 1), episodesWatched: 2)];
        List<ActivityLog> log =
        [
            StatusChange(1, On(2026, 9, 1), "Completed -> Rewatching"),
            Episodes(1, On(2026, 9, 2), 0, 2),
            StatusChange(1, On(2026, 9, 3), "Rewatching -> OnHold"),
        ];

        var first = await FactsAsync(entries, log, year: 2025);
        var second = await FactsAsync(entries, log);

        Assert.Equal([1], first.Months!.Months.SelectMany(m => m.AnimeIds));
        Assert.Equal(new WrappedStoryHoursDto(12 * Minutes24, 12, 0), first.Hours);
        Assert.Null(second.Months);
        Assert.Equal(new WrappedStoryHoursDto(2 * Minutes24, 2, 0), second.Hours);
    }

    // --- The months ---

    [Fact]
    public async Task ThereAreThirteenMonthsWhateverIsInThemFrom20DecemberTo19December()
    {
        var facts = await FactsAsync(
        [
            Finished(Anime(1), 8, new DateOnly(2025, 12, 19)),
            Finished(Anime(2), 8, new DateOnly(2025, 12, 20)),
            Finished(Anime(3), 8, new DateOnly(2025, 12, 31)),
            Finished(Anime(4), 8, new DateOnly(2026, 7, 5)),
            Finished(Anime(5), 8, new DateOnly(2026, 12, 19)),
            Finished(Anime(6), 8, new DateOnly(2026, 12, 20)),
        ]);

        var months = facts.Months!.Months;
        Assert.Equal(
            [(2025, 12), .. Enumerable.Range(1, 12).Select(month => (2026, month))],
            months.Select(m => (m.Year, m.Month)));
        Assert.Equal([2, 3], months[0].AnimeIds);
        Assert.Equal([4], months[7].AnimeIds);
        Assert.Equal([5], months[12].AnimeIds);
        Assert.Equal(4, months.Sum(m => m.AnimeIds.Count));
    }

    [Fact]
    public async Task OnlyAnAnimeNeitherDroppedNorPlannedWithItsDateInThePeriodIsFinished()
    {
        var day = new DateOnly(2026, 3, 10);
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 9, WatchStatus.Completed, day),
                // Being watched again with none of it logged: its finish date alone puts it in
                // the period.
                Entry(Anime(2), 8, WatchStatus.Rewatching, day),
                Entry(Anime(3), 8, WatchStatus.Dropped, day),
                Entry(Anime(4), 8, WatchStatus.Watching, day),
                Entry(Anime(5), 8, WatchStatus.Completed),
                Entry(Anime(6), 8, WatchStatus.Rewatching, new DateOnly(2022, 3, 10)),
                Entry(Anime(7), 8, WatchStatus.OnHold, day),
                Entry(Anime(8), 8, WatchStatus.PlanToWatch, day, episodesWatched: 0),
            ],
            [Episodes(4, On(2026, 3, 10), 0, 12), Episodes(5, On(2026, 3, 10), 0, 12), Episodes(6, On(2026, 3, 11), 0, 12)]);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7], facts.ByTime.Select(t => t.AnimeId).Order());
        // The one with an episode logged that day stands after those with none.
        Assert.Equal([1, 2, 7, 4], facts.Months!.Months[3].AnimeIds);
        Assert.Equal(4, facts.Months.Months.Sum(m => m.AnimeIds.Count));
    }

    [Fact]
    public async Task NothingFinishedLeavesTheMonthsOut()
    {
        var facts = await FactsAsync([Entry(Anime(1), 8, WatchStatus.Dropped, new DateOnly(2026, 3, 10))]);

        Assert.Single(facts.ByTime);
        Assert.Null(facts.Months);
        Assert.Empty(facts.FirstFinished);
        Assert.Empty(facts.LastFinished);
    }

    [Fact]
    public async Task AnimeFinishedOnOneDayStandByTheirLastEpisodeThatDayThoseWithNoneFirst()
    {
        var day = new DateOnly(2026, 6, 2);
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 10, WatchStatus.Completed, day),
                Entry(Anime(2), 9, WatchStatus.Rewatching, day),
                Entry(Anime(3), 6, WatchStatus.Completed, day),
                Entry(Anime(4), 8, WatchStatus.Completed, day),
                Entry(Anime(5), 10, WatchStatus.Completed, day),
            ],
            [
                Episodes(1, On(2026, 6, 2, 9), 0, 6),
                Episodes(1, On(2026, 6, 2, 18), 6, 12),
                Episodes(2, On(2026, 6, 2, 16), 0, 12),
                // Not an episode, so it doesn't make the anime a later one.
                StatusChange(2, On(2026, 6, 2, 20), "Completed -> Rewatching"),
                // The day before.
                Episodes(3, On(2026, 6, 1, 12), 0, 12),
                // Still 1 June in UTC and one in the morning of the 2nd here.
                Episodes(5, On(2026, 6, 1, 22), 0, 12),
            ]);

        // The two with nothing logged that day in my ranking's order, then by the clock.
        Assert.Equal([4, 3, 5, 2, 1], facts.Months!.Months[6].AnimeIds);
    }

    [Fact]
    public async Task ACompletionLoggedLaterInTheDayDoesNotMakeAnAnimeALaterOne()
    {
        var day = new DateOnly(2026, 6, 2);
        var facts = await FactsAsync(
            [Entry(Anime(1), 8, WatchStatus.Completed, day), Entry(Anime(2), 8, WatchStatus.Completed, day)],
            [
                Episodes(1, On(2026, 6, 2, 9), 0, 12),
                Episodes(2, On(2026, 6, 2, 12), 0, 12),
                Completion(1, On(2026, 6, 2, 18)),
            ]);

        Assert.Equal([1, 2], facts.Months!.Months[6].AnimeIds);
    }

    [Fact]
    public async Task TheLogRowsAreThePeriodsRecordsFromMidnightToMidnightHere()
    {
        // Midnight as 20 December 2025 begins and as 19 December 2026 ends, two hours ahead of UTC here.
        var first = new DateTimeOffset(2025, 12, 19, 22, 0, 0, TimeSpan.Zero);
        var past = new DateTimeOffset(2026, 12, 19, 22, 0, 0, TimeSpan.Zero);

        var data = await ReadAsync(
            2026,
            [Finished(Anime(1), 8)],
            [
                Episodes(1, first.AddSeconds(-1), 0, 1),
                Episodes(1, first, 1, 2),
                Completion(1, past.AddSeconds(-1)),
                Episodes(1, past, 2, 3),
            ]);

        Assert.Equal([first, past.AddSeconds(-1)], data.LogRows.Select(row => row.Timestamp));
    }

    [Fact]
    public async Task TheBiggestMonthHasTheMostAnimeHoweverLittleTimeTheyTook()
    {
        var facts = await FactsAsync(
        [
            Finished(Anime(1, totalEpisodes: 100), 8, new DateOnly(2026, 2, 5)),
            Finished(Anime(2, totalEpisodes: 1), 8, new DateOnly(2026, 8, 5)),
            Finished(Anime(3, totalEpisodes: 1), 8, new DateOnly(2026, 8, 6)),
        ]);

        Assert.Equal(8, facts.Months!.BiggestIndex);
    }

    [Theory]
    [InlineData(12, 24, null, 8)]
    [InlineData(24, 12, null, 2)]
    [InlineData(12, 12, null, 2)]
    // August's anime is the longer one, and I had watched all but two episodes of it before
    // the period.
    [InlineData(12, 24, 2, 2)]
    public async Task BetweenMonthsWithAsManyAnimeMoreTimeInThePeriodWinsAndThenTheEarlier(
        int februaryEpisodes, int augustEpisodes, int? augustEpisodesInThePeriod, int biggest)
    {
        List<ActivityLog> rows = augustEpisodesInThePeriod is { } logged
            ? [Episodes(2, On(2026, 8, 5), augustEpisodes - logged, augustEpisodes)]
            : [];
        var facts = await FactsAsync(
            [
                Finished(Anime(2, totalEpisodes: augustEpisodes), 8, new DateOnly(2026, 8, 5)),
                Finished(Anime(1, totalEpisodes: februaryEpisodes), 8, new DateOnly(2026, 2, 5)),
            ],
            rows);

        Assert.Equal(biggest, facts.Months!.BiggestIndex);
    }

    [Theory]
    [InlineData("2026-07-09T10:00Z", 5)]
    // Eleven in the evening of 1 August here, and an hour later the 2nd.
    [InlineData("2026-08-01T20:00Z", 5)]
    [InlineData("2026-08-01T21:00Z", null)]
    public async Task TheBiggestMonthsEpisodesAreGivenWhenTheLogBeganOnItsFirstDayOrBefore(string began, int? episodes)
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(1), 8, new DateOnly(2026, 8, 5)),
                Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 9),
            ],
            [
                Episodes(2, On(2026, 8, 10), 0, 3),
                Episodes(2, On(2026, 8, 31, 20), 3, 5),
                // September here.
                Episodes(2, On(2026, 8, 31, 21), 5, 9),
            ],
            logStart: DateTimeOffset.Parse(began));

        Assert.Equal(8, facts.Months!.BiggestIndex);
        Assert.Equal(episodes, facts.Months.BiggestEpisodes);
    }

    [Theory]
    [InlineData(20, 4)]
    [InlineData(21, null)]
    public async Task TheFirstMonthIsCoveredFromThePeriodsFirstDay(int logBeganInDecember, int? episodes)
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(1), 8, new DateOnly(2025, 12, 24)),
                Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 9),
            ],
            // The period's other December isn't this one.
            [Episodes(1, On(2025, 12, 22), 0, 4), Episodes(2, On(2026, 12, 5), 0, 9)],
            logStart: On(2025, 12, logBeganInDecember));

        Assert.Equal(0, facts.Months!.BiggestIndex);
        Assert.Equal(episodes, facts.Months.BiggestEpisodes);
    }

    [Fact]
    public async Task TheBiggestMonthHoldsTheEpisodesOfAStepHeldBackAndOfAFinishDateInIt()
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(1), 8, new DateOnly(2026, 8, 5)),
                Finished(Anime(2, totalEpisodes: 201), 8, new DateOnly(2026, 8, 20)),
                Entry(Anime(3), 8, WatchStatus.Completed, new DateOnly(2026, 8, 7)),
            ],
            [
                Episodes(3, On(2026, 7, 20), 0, 5),
                Episodes(2, On(2026, 8, 20), 138, 201), Completion(2, On(2026, 8, 20), "Completed from OnHold"),
                // Filled in in September, with a day in August as the finish date.
                Episodes(3, On(2026, 9, 1), 5, 12), Completion(3, On(2026, 9, 1), "Completed from Watching"),
                FinishDate(3, On(2026, 9, 1), "2026-08-07"),
                // No longer on my list.
                Episodes(98, On(2026, 8, 9), 0, 4),
            ],
            logStart: On(2026, 7, 9));

        Assert.Equal(8, facts.Months!.BiggestIndex);
        Assert.Equal(63 + 7, facts.Months.BiggestEpisodes);
        // On the days, August has the one that completed anime 2.
        Assert.Equal([(new DateOnly(2026, 7, 20), 5), (new DateOnly(2026, 8, 20), 1)], facts.WatchingDays!.Days.Select(d => (d.Date, d.Episodes)));
    }

    [Fact]
    public async Task AMonthWithNothingOnItsDaysStillGivesTheEpisodesHeldBack()
    {
        var facts = await FactsAsync(
            [Finished(Anime(1), 8, new DateOnly(2026, 8, 5)), Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 190)],
            [Episodes(2, On(2026, 8, 10), 138, 190)],
            logStart: On(2026, 7, 9));

        Assert.Null(facts.WatchingDays);
        Assert.Equal(52, facts.Months!.BiggestEpisodes);
    }

    [Fact]
    public async Task AMonthWithNothingLoggedInItGivesNoEpisodes()
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(1), 8, new DateOnly(2026, 8, 5)),
                Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 4),
            ],
            [Episodes(2, On(2026, 9, 10), 0, 4)],
            logStart: On(2026, 7, 9));

        Assert.Equal(8, facts.Months!.BiggestIndex);
        Assert.Null(facts.Months.BiggestEpisodes);
    }

    // --- The first and the last ---

    [Fact]
    public async Task TheFirstAndTheLastFinishedComeWithTheOthersOfTheirDays()
    {
        var firstDay = new DateOnly(2025, 12, 22);
        var lastDay = new DateOnly(2026, 12, 13);
        var facts = await FactsAsync(
            [
                Finished(Anime(1), 7, firstDay),
                Finished(Anime(2), 9, firstDay),
                Finished(Anime(3), 10, new DateOnly(2026, 6, 1)),
                Finished(Anime(4), 10, lastDay),
                Finished(Anime(5), 6, lastDay),
                Finished(Anime(6), 8, lastDay),
            ],
            [Episodes(4, On(2026, 12, 13, 12), 0, 12), Episodes(5, On(2026, 12, 13, 18), 0, 12)]);

        Assert.Equal(new WrappedStoryFinishDto(2, firstDay), facts.Months!.First);
        Assert.Equal(new WrappedStoryFinishDto(5, lastDay), facts.Months.Last);
        // The next in line first: forwards from the year's first, backwards from its last.
        Assert.Equal([new(2, firstDay), new(1, firstDay)], facts.FirstFinished);
        Assert.Equal([new(5, lastDay), new(4, lastDay), new(6, lastDay)], facts.LastFinished);
    }

    [Fact]
    public async Task TheOnlyAnimeFinishedIsTheFirstAndLeavesNoLast()
    {
        var facts = await FactsAsync([Finished(Anime(1), 8, new DateOnly(2026, 4, 2))]);

        Assert.Equal(new WrappedStoryFinishDto(1, new DateOnly(2026, 4, 2)), facts.Months!.First);
        Assert.Null(facts.Months.Last);
        Assert.Empty(facts.LastFinished);
    }

    // --- The top series ---

    [Fact]
    public async Task TheTopSeriesHasItsTimeItsEpisodesWithAFilmAsOneAndItsAnimeByTime()
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(10, "Saga"), 8),
                Finished(Anime(11, "Saga Movie", mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 8),
                Finished(Anime(12, "Saga 2", totalEpisodes: 13), 8),
                // Longer than any one of them.
                Finished(Anime(20, "Lone", totalEpisodes: 24), 8),
            ],
            series: StoredSeries(
                Member(10, 10, isMainLine: true, order: 0, title: "Saga", englishTitle: "The Saga"),
                Member(10, 11, isMainLine: false, order: 1),
                Member(10, 12, isMainLine: true, order: 2),
                // Not watched in the period.
                Member(10, 13, isMainLine: true, order: 3)));

        var series = facts.TopSeries!;
        Assert.Equal(("Saga", "The Saga"), (series.Title, series.EnglishTitle));
        Assert.Equal((25 * Minutes24 + 7200, 26, 3), (series.Seconds, series.Episodes, series.Count));
        Assert.Equal([12, 10, 11], series.AnimeIds);
    }

    [Theory]
    // No title chosen for it, so it goes by its first anime's.
    [InlineData(null, 10, 12, 11, 13)]
    [InlineData("Saga Zero", 11, 12, 13, 10)]
    [InlineData("saga zero", 11, 12, 13, 10)]
    // One anime's English title.
    [InlineData("Saga: The End", 13, 12, 11, 10)]
    // None of theirs: the one with the most time.
    [InlineData("SAGA!", 12, 11, 13, 10)]
    public async Task TheNamesakeCarriesTheSeriesTitleAndElseHasTheMostTime(string? chosenTitle, params int[] namesakes)
    {
        var facts = await FactsAsync(
            [
                Finished(Anime(10, "Saga", totalEpisodes: 3), 8),
                Finished(Anime(11, "Saga Zero", totalEpisodes: 12), 8),
                Finished(Anime(12, "Saga Next", totalEpisodes: 24, englishTitle: "Saga: The Next"), 8),
                Finished(Anime(13, "Saga Owari", totalEpisodes: 6, englishTitle: "Saga: The End"), 8),
            ],
            series: StoredSeries(
                Member(10, 10, isMainLine: true, order: 0, title: "Saga", selectedTitle: chosenTitle),
                Member(10, 11, isMainLine: true, order: 1),
                Member(10, 12, isMainLine: true, order: 2),
                Member(10, 13, isMainLine: true, order: 3)));

        Assert.Equal(namesakes[0], facts.TopSeries!.NamesakeId);
        Assert.Equal(namesakes, facts.Namesakes);
        Assert.Equal([12, 11, 13, 10], facts.TopSeries.AnimeIds);
    }

    [Fact]
    public async Task AnAnimeWithNoSeriesIsASeriesOfItsOwnAndItsNamesake()
    {
        var facts = await FactsAsync([Finished(Anime(1, "Lone", englishTitle: "Alone"), 8)]);

        var series = facts.TopSeries!;
        Assert.Equal(("Lone", "Alone", 1, 1), (series.Title, series.EnglishTitle, series.Count, series.NamesakeId));
    }

    // --- The watching days ---

    [Fact]
    public async Task TheWatchingDaysHaveTheirEpisodesInAllADayAndOnTheBusiestWeekday()
    {
        var facts = await FactsAsync(
            [Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 7)],
            [
                // A Sunday, the Monday after it and the next Sunday.
                Episodes(1, On(2026, 9, 6), 0, 3),
                Episodes(1, On(2026, 9, 7), 3, 5),
                Episodes(1, On(2026, 9, 13), 5, 7),
            ]);

        var days = facts.WatchingDays!;
        Assert.Equal(
            (3, 7, 2.3, 7, 5), (days.Count, days.Episodes, days.PerDay, days.IsoWeekday, days.WeekdayEpisodes));
        Assert.Equal(
            [new(new(2026, 9, 6), 3), new(new(2026, 9, 7), 2), new(new(2026, 9, 13), 2)], days.Days);
    }

    [Fact]
    public async Task TheWatchingDaysAreThePeriodsOwnDaysOfACountTakenFromTheWholeLog()
    {
        var facts = await FactsAsync(
            [Entry(Anime(1, totalEpisodes: 24), 8, WatchStatus.Watching, episodesWatched: 3)],
            [
                // The last day of the period before, the first and the last of this one, and the day after,
                // which takes episode 4 back.
                Episodes(1, On(2025, 12, 19), 0, 1),
                Episodes(1, On(2025, 12, 20), 1, 2),
                Episodes(1, On(2026, 12, 19), 2, 4),
                Episodes(1, On(2026, 12, 20), 4, 3),
            ]);

        Assert.Equal([new(new(2025, 12, 20), 1), new(new(2026, 12, 19), 1)], facts.WatchingDays!.Days);
    }

    [Fact]
    public async Task AYearTheLogNeverSawHasNoDaysAndEveryOtherPart()
    {
        var facts = await FactsAsync(
            [Finished(Anime(1), 8, new DateOnly(2025, 3, 1)), Finished(Anime(2), 8, new DateOnly(2025, 3, 2))],
            [Episodes(1, On(2026, 7, 9), 0, 12)],
            year: 2025);

        Assert.Null(facts.WatchingDays);
        Assert.Null(facts.BusiestDay);
        Assert.Null(facts.Streak);
        Assert.Empty(facts.Binges);
        Assert.Null(facts.Months!.BiggestEpisodes);
        Assert.Equal(new WrappedStoryHoursDto(24 * Minutes24, 24, 0), facts.Hours);
        Assert.Equal((3, 1, 2), (facts.Months.BiggestIndex, facts.Months.First!.AnimeId, facts.Months.Last!.AnimeId));
        Assert.NotNull(facts.TopSeries);
    }

    // --- The busiest day ---

    [Fact]
    public async Task TheBusiestDayHasTheMostTimeAndTheRecapsBiggestDayTheMostEpisodes()
    {
        List<UserAnimeEntry> entries =
        [
            Entry(Anime(1, totalEpisodes: 24), 8, WatchStatus.Watching, episodesWatched: 24),
            Entry(Anime(2, totalEpisodes: 25, durationSeconds: 30), 8, WatchStatus.Watching, episodesWatched: 25),
        ];
        List<ActivityLog> rows = [Episodes(2, On(2026, 8, 16), 0, 25), Episodes(1, On(2026, 8, 28), 0, 24)];

        var facts = await FactsAsync(entries, rows);

        var day = facts.BusiestDay!;
        Assert.Equal((new DateOnly(2026, 8, 28), 24, 24 * 24), (day.Date, day.Episodes, day.Minutes));
        var data = await ReadAsync(2026, entries, rows);
        var recapsDay = TasteStatsBuilder.BiggestDay(data.PeriodEpisodes, data.Included, data.RankingSnapshot)!;
        Assert.Equal((new DateOnly(2026, 8, 16), 25), (recapsDay.Date, recapsDay.Episodes));
    }

    [Fact]
    public async Task OfTwoDaysWithAsMuchTimeTheEarlierIsTheBusiest()
    {
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 2),
                Entry(Anime(2, durationSeconds: Minutes24 / 2), 8, WatchStatus.Watching, episodesWatched: 4),
            ],
            [Episodes(1, On(2026, 9, 1), 0, 2), Episodes(2, On(2026, 9, 3), 0, 4)]);

        Assert.Equal(new DateOnly(2026, 9, 1), facts.BusiestDay!.Date);
    }

    [Fact]
    public async Task TheBusiestDaysAnimeStandByTimeThenInMyRankingsOrder()
    {
        var facts = await FactsAsync(
            [
                Entry(Anime(1, durationSeconds: Minutes24 / 2), 8, WatchStatus.Watching, episodesWatched: 8),
                Entry(Anime(2), 9, WatchStatus.Watching, episodesWatched: 4),
                Entry(Anime(3, durationSeconds: 3600), 5, WatchStatus.Watching, episodesWatched: 2),
            ],
            [Episodes(1, On(2026, 9, 1), 0, 8), Episodes(2, On(2026, 9, 1), 0, 4), Episodes(3, On(2026, 9, 1), 0, 2)]);

        var day = facts.BusiestDay!;
        Assert.Equal((14, 312, 3), (day.Episodes, day.Minutes, day.Count));
        Assert.Equal([new(3, 2, 120), new(2, 4, 96), new(1, 8, 96)], day.Anime);
    }

    [Fact]
    public async Task TheMinutesOf28August2026AddUp()
    {
        // The real day: 236:30, 165:40, 94:40 and 72:00, which make 568:50.
        var facts = await FactsAsync(
            [
                Entry(Anime(1, durationSeconds: 1419), 8, WatchStatus.Watching, episodesWatched: 10),
                Entry(Anime(2, durationSeconds: 1420), 8, WatchStatus.Watching, episodesWatched: 7),
                Entry(Anime(3, durationSeconds: 1420), 8, WatchStatus.Watching, episodesWatched: 4),
                Entry(Anime(4, durationSeconds: 1440), 8, WatchStatus.Watching, episodesWatched: 3),
            ],
            [
                Episodes(1, On(2026, 8, 28), 0, 10), Episodes(2, On(2026, 8, 28), 0, 7),
                Episodes(3, On(2026, 8, 28), 0, 4), Episodes(4, On(2026, 8, 28), 0, 3),
            ]);

        var day = facts.BusiestDay!;
        Assert.Equal((24, 569), (day.Episodes, day.Minutes));
        Assert.Equal([236, 166, 95, 72], day.Anime.Select(a => a.Minutes));
        Assert.Equal(day.Minutes, day.Anime.Sum(a => a.Minutes));
    }

    [Fact]
    public async Task AMinuteEveryPartRoundsAwayGoesToTheFirstOfThem()
    {
        // Three times 24:20 makes 73:00.
        var facts = await FactsAsync(
            [
                Entry(Anime(1, durationSeconds: 1460), 7, WatchStatus.Watching, episodesWatched: 1),
                Entry(Anime(2, durationSeconds: 1460), 9, WatchStatus.Watching, episodesWatched: 1),
                Entry(Anime(3, durationSeconds: 1460), 8, WatchStatus.Watching, episodesWatched: 1),
            ],
            [Episodes(1, On(2026, 9, 1), 0, 1), Episodes(2, On(2026, 9, 1), 0, 1), Episodes(3, On(2026, 9, 1), 0, 1)]);

        Assert.Equal(73, facts.BusiestDay!.Minutes);
        Assert.Equal([new(2, 1, 25), new(3, 1, 24), new(1, 1, 24)], facts.BusiestDay.Anime);
    }

    // --- The longest streak ---

    [Fact]
    public async Task TheStreakHasItsDaysItsAnimeByEpisodesAndTheBiggestBingeInsideIt()
    {
        var facts = await FactsAsync(
            [
                Entry(Anime(1), null, WatchStatus.Watching, episodesWatched: 6),
                Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 5),
                Entry(Anime(3), 9, WatchStatus.Watching, episodesWatched: 5),
                Entry(Anime(4), null, WatchStatus.Watching, episodesWatched: 1),
                Entry(Anime(5, totalEpisodes: 14), null, WatchStatus.Watching, episodesWatched: 14),
            ],
            [
                Episodes(1, On(2026, 3, 3), 0, 3), Episodes(2, On(2026, 3, 3), 0, 1), Episodes(4, On(2026, 3, 3), 0, 1),
                Episodes(1, On(2026, 3, 4), 3, 6), Episodes(3, On(2026, 3, 4), 0, 2),
                Episodes(2, On(2026, 3, 5), 1, 5), Episodes(3, On(2026, 3, 5), 2, 5),
                // A bigger binge, on a day by itself.
                Episodes(5, On(2026, 3, 10), 0, 14),
            ]);

        var streak = facts.Streak!;
        Assert.Equal((new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 5), 17), (streak.Start, streak.End, streak.Episodes));
        Assert.Equal([new(new(2026, 3, 3), 5), new(new(2026, 3, 4), 5), new(new(2026, 3, 5), 7)], streak.Days);
        // Six episodes, then the two fives in my ranking's order.
        Assert.Equal([1, 3, 2, 4], streak.AnimeIds);
        Assert.Equal(new WrappedStoryBingeDto(new DateOnly(2026, 3, 5), 2, 4), streak.Binge);
    }

    [Fact]
    public async Task AStreakOfOneDayIsLeftOutWithItsBinge()
    {
        var facts = await FactsAsync(
            [Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 4)],
            [Episodes(1, On(2026, 3, 1), 0, 2), Episodes(1, On(2026, 3, 5), 2, 4)]);

        Assert.Equal(2, facts.WatchingDays!.Count);
        Assert.Null(facts.Streak);
        Assert.Empty(facts.Binges);
    }

    [Fact]
    public async Task OneEpisodeOfAnAnimeADayIsNoBinge()
    {
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 2),
                Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 1),
            ],
            [Episodes(1, On(2026, 3, 1), 0, 1), Episodes(2, On(2026, 3, 1), 0, 1), Episodes(1, On(2026, 3, 2), 1, 2)]);

        Assert.Equal(3, facts.Streak!.Episodes);
        Assert.Null(facts.Streak.Binge);
        Assert.Empty(facts.Binges);
    }

    [Fact]
    public async Task EqualBingesGoToTheEarlierDayAndThenToMyRanking()
    {
        var facts = await FactsAsync(
            [
                Entry(Anime(1), 5, WatchStatus.Watching, episodesWatched: 5),
                Entry(Anime(2), 10, WatchStatus.Watching, episodesWatched: 3),
                Entry(Anime(3), 8, WatchStatus.Watching, episodesWatched: 4),
            ],
            [
                Episodes(1, On(2026, 3, 1), 0, 3), Episodes(3, On(2026, 3, 1), 0, 3),
                Episodes(1, On(2026, 3, 2), 3, 5), Episodes(2, On(2026, 3, 2), 0, 3), Episodes(3, On(2026, 3, 2), 3, 4),
            ]);

        var (first, second) = (new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 2));
        Assert.Equal(new WrappedStoryBingeDto(first, 3, 3), facts.Streak!.Binge);
        // The next in line after it.
        Assert.Equal([new(first, 3, 3), new(first, 1, 3), new(second, 2, 3), new(second, 1, 2)], facts.Binges);
    }
}
