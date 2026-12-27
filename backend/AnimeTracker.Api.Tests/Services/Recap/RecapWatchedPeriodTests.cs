using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Recap;

// What a period holds under What I watched (list-recaps "Dynamic time filter" and "Recap stat
// block", episode-counting): the episodes that count in it, and a completion date's watch where the
// log lacks it. Read through the real services, in the app's own time zone, with 12 episodes of 24
// minutes unless a test says otherwise.
public class RecapWatchedPeriodTests
{
    private const long Episode = 1440;

    private static Task<RecapDto> RecapAsync(
        RecapPeriod period, List<UserAnimeEntry> entries, List<ActivityLog>? log = null,
        string filter = RecapTimeFilter.Watched) =>
        new RecapService(new ListEntries(entries), new ListLog(log ?? []), new ListOrder([]), AppTime)
            .GetRecapAsync(period, filter);

    private static Task<RecapAvailabilityDto> AvailabilityAsync(List<UserAnimeEntry> entries, List<ActivityLog> log) =>
        new RecapAvailabilityService(new ListEntries(entries), new ListLog(log), AppTime).GetAvailabilityAsync();

    private static Task<List<WrappedYearDto>> WrappedYearsAsync(List<UserAnimeEntry> entries, List<ActivityLog> log) =>
        new WrappedYearsService(new ListEntries(entries), new ListLog(log), AppTime).GetYearsAsync();

    private static async Task<List<DateOnly>> CalendarDaysAsync(List<UserAnimeEntry> entries, List<ActivityLog> log)
    {
        var calendar = await new ProfileWatchingDaysService(
            new ListEntries(entries), new ListLog(log), new ListOrder([]), AppTime).GetWatchingDaysAsync();
        return calendar.Years.SelectMany(y => y.WatchingDays.Days).Select(d => d.Date).ToList();
    }

    private static List<int> Ids(RecapDto recap) => recap.Items.Select(i => i.AnimeId).Order().ToList();

    private static int DayEpisodes(RecapDto recap) => recap.Highlights.WatchingDays?.Days.Sum(d => d.Episodes) ?? 0;

    // A 12-episode anime moved to Rewatching in September and watched to its end again.
    private static List<ActivityLog> Rewatch(int animeId, int year) =>
    [
        StatusChange(animeId, On(year, 9, 1), "Completed -> Rewatching"),
        Episodes(animeId, On(year, 9, 2), 0, 12),
        Completion(animeId, On(year, 9, 2, 11)),
    ];

    // --- Which anime a period holds ---

    [Fact]
    public async Task WhatIWatchedIsWhatIFinishedInThePeriodAndEveryAnimeWithAnEpisodeInIt()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2022),
            [
                Entry(Anime(1), completedAt: new DateOnly(2022, 3, 1)),
                Entry(Anime(2), status: WatchStatus.Dropped, completedAt: new DateOnly(2022, 4, 1), episodesWatched: 3),
                Entry(Anime(3), status: WatchStatus.Watching, episodesWatched: 5),
                Entry(Anime(4), status: WatchStatus.Watching, episodesWatched: 5),
                Entry(Anime(5), completedAt: new DateOnly(2021, 12, 31)),
            ],
            [Episodes(3, On(2022, 6, 1), 0, 5)]);

        Assert.Equal([1, 2, 3], Ids(recap));
        Assert.Equal((3, 1, 1), (recap.Stats.AnimeCounted, recap.Stats.Completed, recap.Stats.Dropped));
        Assert.Equal(12 + 3 + 5, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task AMissingStartDateChangesNothing()
    {
        var started = Entry(Anime(1), completedAt: new DateOnly(2022, 3, 1));
        started.StartedAt = new DateOnly(2022, 2, 1);
        var notStarted = Entry(Anime(2), completedAt: new DateOnly(2022, 3, 1));

        var recap = await RecapAsync(RecapPeriod.Yearly(2022), [started, notStarted]);

        Assert.Equal([1, 2], Ids(recap));
        Assert.Equal(24, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task APlannedAnimeWithACompletionDateIsNotCounted()
    {
        var planned = Entry(
            Anime(1, airedFrom: new DateOnly(2026, 1, 8)), 8, WatchStatus.PlanToWatch, new DateOnly(2026, 4, 1),
            episodesWatched: 0, rewatchCount: 1);

        var watched = await RecapAsync(RecapPeriod.Yearly(2026), [planned]);
        var aired = await RecapAsync(RecapPeriod.Yearly(2026), [planned], filter: RecapTimeFilter.Aired);

        Assert.Empty(watched.Items);
        Assert.Empty(aired.Items);
        Assert.Equal((0, 0), (watched.WatchedCount, watched.AiredCount));
        Assert.Equal((0, 0L), (watched.Stats.EpisodesWatched, watched.Stats.TimeSpentSeconds));
        Assert.Empty(await WrappedYearsAsync([planned], []));
    }

    [Fact]
    public async Task NothingIsEstimatedFromBeforeTheLog()
    {
        var entry = Entry(Anime(1, airedFrom: new DateOnly(2015, 1, 8)), completedAt: new DateOnly(2020, 3, 1), rewatchCount: 3);
        entry.StartedAt = new DateOnly(2015, 2, 1);

        var recap = await RecapAsync(RecapPeriod.Yearly(2015), [entry]);

        Assert.Empty(recap.Items);
    }

    // --- The episodes of a period ---

    [Fact]
    public async Task OnlyThePeriodsOwnEpisodesCount()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2024),
            [Entry(Anime(1, totalEpisodes: null), status: WatchStatus.Watching, episodesWatched: 29)],
            [Episodes(1, On(2023, 5, 1), 0, 20), Episodes(1, On(2024, 5, 1), 20, 29)]);

        Assert.Equal(9, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task ShowsIHaveNotFinishedCountWhatIWatchedOfThem()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [
                Entry(Anime(1), status: WatchStatus.Watching, episodesWatched: 9),
                // Dropped with no completion date.
                Entry(Anime(2), status: WatchStatus.Dropped, episodesWatched: 4),
            ],
            [Episodes(1, On(2026, 3, 1), 0, 9), Episodes(2, On(2026, 3, 2), 0, 4)]);

        Assert.Equal([1, 2], Ids(recap));
        Assert.Equal((13, 13 * Episode), (recap.Stats.EpisodesWatched, recap.Stats.TimeSpentSeconds));
    }

    [Fact]
    public async Task ACorrectionUndoneTheSameDaySubtractsNothing()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Anime(1), status: WatchStatus.Watching, episodesWatched: 9)],
            [
                Episodes(1, On(2026, 3, 1), 0, 9),
                Episodes(1, On(2026, 3, 2, 10), 9, 8),
                Episodes(1, On(2026, 3, 2, 11), 8, 9),
            ]);

        Assert.Equal(9, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task AnEpisodeTakenBackOnALaterDayIsTakenOff()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Anime(1), status: WatchStatus.Watching, episodesWatched: 8)],
            [
                Episodes(1, On(2026, 3, 2), 0, 8),
                // Monday, and Tuesday.
                Episodes(1, On(2026, 3, 9), 8, 9),
                Episodes(1, On(2026, 3, 10), 9, 8),
            ]);

        Assert.Equal((8, 8 * Episode), (recap.Stats.EpisodesWatched, recap.Stats.TimeSpentSeconds));
        Assert.Equal(8, DayEpisodes(recap));
    }

    [Fact]
    public async Task AnEpisodeMarkedAgainCountsOnce()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Anime(1, totalEpisodes: 24), status: WatchStatus.Watching)],
            [
                Episodes(1, On(2026, 3, 1), 0, 10),
                Episodes(1, On(2026, 3, 2, 10), 10, 9), Episodes(1, On(2026, 3, 2, 11), 9, 16),
                Episodes(1, On(2026, 3, 3, 10), 16, 15), Episodes(1, On(2026, 3, 3, 11), 15, 20),
                Episodes(1, On(2026, 3, 4, 10), 20, 19), Episodes(1, On(2026, 3, 4, 11), 19, 24),
            ]);

        Assert.Equal(24, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task AYearLoggedBeforeEpisodesWereCountedThisWayFollowsTheRuleOnItsFirstRead()
    {
        // Stored rows alone, read from the database as they are: nothing is rebuilt first.
        using var db = CreateDb();
        await SeedAsync(
            db,
            [Entry(Anime(1), status: WatchStatus.Watching, episodesWatched: 11)],
            [Episodes(1, On(2024, 3, 1), 0, 12), Episodes(1, On(2024, 3, 2), 12, 11)]);

        var recap = await new RecapService(
                new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), AppTime)
            .GetRecapAsync(RecapPeriod.Yearly(2024), RecapTimeFilter.Watched);

        Assert.Equal(11, recap.Stats.EpisodesWatched);
    }

    // --- Taken back ---

    [Fact]
    public async Task AnAnimeWhoseEveryEpisodeWasTakenBackIsInNothingOfThatYear()
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), status: WatchStatus.Watching, episodesWatched: 0)];
        List<ActivityLog> log = [Episodes(1, On(2026, 3, 1), 0, 2), Episodes(1, On(2026, 5, 1), 2, 0)];

        var recap = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);
        var story = await FactsAsync(entries, log);

        Assert.Empty(recap.Items);
        Assert.Empty(story.ByTime);
        Assert.Null(story.Hours);
        Assert.Empty(await CalendarDaysAsync(entries, log));
    }

    [Fact]
    public async Task TakenBackButCompletedInTheYearItCountsWholeOnItsCompletionDate()
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: new DateOnly(2026, 4, 1))];
        List<ActivityLog> log = [Episodes(1, On(2026, 3, 1), 0, 12), Episodes(1, On(2026, 5, 1), 12, 0)];

        var recap = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);
        var story = await FactsAsync(entries, log);

        Assert.Equal([1], Ids(recap));
        Assert.Equal(12, recap.Stats.EpisodesWatched);
        Assert.Equal(12, story.Hours!.Episodes);
        Assert.Empty(await CalendarDaysAsync(entries, log));
    }

    [Fact]
    public async Task AYearLeftWithNothingIsOfferedNowhereAsWatched()
    {
        // Watched in 2025 and taken back in 2026; the anime aired in 2025.
        List<UserAnimeEntry> entries =
        [
            Entry(Anime(1, airedFrom: new DateOnly(2025, 1, 8)), status: WatchStatus.Watching, episodesWatched: 0),
            Entry(Anime(2), completedAt: new DateOnly(2024, 5, 1)),
        ];
        List<ActivityLog> log = [Episodes(1, On(2025, 3, 1), 0, 3), Episodes(1, On(2026, 2, 1), 3, 0)];

        var availability = await AvailabilityAsync(entries, log);
        var recap = await RecapAsync(RecapPeriod.Yearly(2025), entries, log);

        var year2025 = Assert.Single(availability.Years, y => y.Year == 2025);
        Assert.Equal((0, 1), (year2025.WatchedCount, year2025.AiredCount));
        Assert.DoesNotContain(availability.Years, y => y.Year == 2026 && y.WatchedCount > 0);
        Assert.Empty(recap.Items);
        Assert.Equal((0, 1), (recap.WatchedCount, recap.AiredCount));
        Assert.Equal([new WrappedYearDto(2024, 1)], await WrappedYearsAsync(entries, log));
        Assert.Empty(await CalendarDaysAsync(entries, log));
    }

    // --- The completion date and the rewatch count ---

    [Theory]
    [InlineData(WatchStatus.Watching)]
    [InlineData(WatchStatus.Rewatching)]
    [InlineData(WatchStatus.OnHold)]
    public async Task AnAnimeIAmWatchingAgainStaysWholeWhereIFirstFinishedIt(WatchStatus status)
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), status: status, completedAt: new DateOnly(2025, 7, 1), episodesWatched: 2)];
        List<ActivityLog> log =
        [
            StatusChange(1, On(2026, 9, 1), "Completed -> Rewatching"),
            Episodes(1, On(2026, 9, 2), 0, 2),
        ];

        var first = await RecapAsync(RecapPeriod.Yearly(2025), entries, log);
        var second = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);

        Assert.Equal([1], Ids(first));
        Assert.Equal(12, first.Stats.EpisodesWatched);
        Assert.Equal([1], Ids(second));
        Assert.Equal(2, second.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task ARewatchInTheLogCountsInItsOwnYearAndNotOnTheCompletionDateToo()
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: new DateOnly(2024, 7, 1), rewatchCount: 1)];
        var log = Rewatch(1, 2026);

        var finished = await RecapAsync(RecapPeriod.Yearly(2024), entries, log);
        var between = await RecapAsync(RecapPeriod.Yearly(2025), entries, log);
        var rewatched = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);
        var range = await RecapAsync(RecapPeriod.MultiYear(2024, 2026), entries, log);

        Assert.Equal((12, 0, 12), (finished.Stats.EpisodesWatched, between.Stats.EpisodesWatched, rewatched.Stats.EpisodesWatched));
        Assert.Equal((1, 0, 1), (finished.Items.Count, between.Items.Count, rewatched.Items.Count));
        // A range holds what its years hold, and the anime once.
        Assert.Equal(1, range.Stats.AnimeCounted);
        Assert.Equal((24, 24 * Episode), (range.Stats.EpisodesWatched, range.Stats.TimeSpentSeconds));
        Assert.Equal(
            finished.Stats.TimeSpentSeconds + between.Stats.TimeSpentSeconds + rewatched.Stats.TimeSpentSeconds,
            range.Stats.TimeSpentSeconds);
    }

    [Theory]
    [InlineData(3, 36)] // the first watch and the two rewatches the log lacks
    [InlineData(1, 12)]
    [InlineData(0, 12)] // more in the log than in the count
    public async Task OnlyTheRewatchesTheLogLacksCountOnTheCompletionDate(int rewatchCount, int expected)
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2024),
            [Entry(Anime(1), completedAt: new DateOnly(2024, 7, 1), rewatchCount: rewatchCount)],
            Rewatch(1, 2026));

        Assert.Equal(expected, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task TheStoredRewatchCountIsNotReadTwiceWhenTheLogHoldsBothViewings()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Anime(1), completedAt: new DateOnly(2026, 3, 1), rewatchCount: 1)],
            [Episodes(1, On(2026, 3, 1), 0, 12), .. Rewatch(1, 2026)]);

        Assert.Equal(24, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task FinishedAndRewatchedInOneYearCountsBothViewings()
    {
        // Completed in March, before the log began.
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Anime(1), completedAt: new DateOnly(2026, 3, 1), rewatchCount: 1)],
            Rewatch(1, 2026));

        Assert.Equal(24, recap.Stats.EpisodesWatched);
    }

    [Fact]
    public async Task ACompletionDateWhoseViewingTheLogHoldsStillPlacesTheAnimeInItsYear()
    {
        // Ten of twelve in December, and Completed chosen in January without marking the last two.
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: new DateOnly(2027, 1, 5))];
        List<ActivityLog> log = [Episodes(1, On(2026, 12, 1), 0, 10)];

        var before = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);
        var after = await RecapAsync(RecapPeriod.Yearly(2027), entries, log);

        Assert.Equal(10, before.Stats.EpisodesWatched);
        Assert.Equal([1], Ids(after));
        Assert.Equal(0, after.Stats.EpisodesWatched);
    }

    // --- Larger steps, and episodes filled in with a finish date ---

    [Fact]
    public async Task ABigStepToTheEndCountsWholeInTheYearAndItsLastEpisodeOnTheDay()
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1, totalEpisodes: 201), completedAt: new DateOnly(2027, 1, 5))];
        List<ActivityLog> log = [Episodes(1, On(2027, 1, 5), 138, 201), Completion(1, On(2027, 1, 5), "Completed from OnHold")];

        var recap = await RecapAsync(RecapPeriod.Yearly(2027), entries, log);
        var story = await FactsAsync(entries, log, year: 2027);

        Assert.Equal((63, 63 * Episode), (recap.Stats.EpisodesWatched, recap.Stats.TimeSpentSeconds));
        Assert.Equal(63, story.Hours!.Episodes);
        var day = Assert.Single(recap.Highlights.WatchingDays!.Days);
        Assert.Equal((new DateOnly(2027, 1, 5), 1), (day.Date, day.Episodes));
        Assert.True(Assert.Single(day.Anime).Finished);
        Assert.Equal(1, recap.Highlights.BiggestDay!.Episodes);
    }

    [Theory]
    [InlineData(52, 0)] // over the day's limit: the finish date counts it whole
    [InlineData(24, 24)] // within it: the log does
    public async Task CompletedFrom0ItCountsOnceWhicheverHoldsIt(int episodes, int onTheDay)
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1, totalEpisodes: episodes), completedAt: new DateOnly(2027, 1, 5))];
        List<ActivityLog> log = [Episodes(1, On(2027, 1, 5), 0, episodes), Completion(1, On(2027, 1, 5), "Completed from PlanToWatch")];

        var recap = await RecapAsync(RecapPeriod.Yearly(2027), entries, log);

        Assert.Equal((episodes, onTheDay), (recap.Stats.EpisodesWatched, DayEpisodes(recap)));
    }

    [Fact]
    public async Task AnAnimeAddedWhereIWasCountsFromItsNextEpisode()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2027),
            [Entry(Anime(1, totalEpisodes: 201), status: WatchStatus.Watching, episodesWatched: 139)],
            [Episodes(1, On(2027, 1, 5), 0, 138), Episodes(1, On(2027, 1, 12), 138, 139)]);

        Assert.Equal((1, 1), (recap.Stats.EpisodesWatched, DayEpisodes(recap)));
    }

    [Fact]
    public async Task AWholeRewatchInOneStepCountsInTheYearBesideTheFirstWatch()
    {
        List<UserAnimeEntry> entries =
            [Entry(Anime(1, totalEpisodes: 201), completedAt: new DateOnly(2027, 1, 2), rewatchCount: 1)];
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2027),
            entries,
            [
                StatusChange(1, On(2027, 3, 1), "Completed -> Rewatching"),
                Episodes(1, On(2027, 3, 2), 0, 201), Completion(1, On(2027, 3, 2), "Completed from Rewatching"),
                CountSet(1, On(2027, 3, 2), 1),
            ]);

        Assert.Equal((201 + 201, 1), (recap.Stats.EpisodesWatched, DayEpisodes(recap)));
    }

    [Fact]
    public async Task AYearWhoseOnlyStepWasHeldBackHasARecapAndAWrappedButNoCalendar()
    {
        List<UserAnimeEntry> entries =
            [Entry(Anime(1, totalEpisodes: 201), status: WatchStatus.Watching, episodesWatched: 190)];
        List<ActivityLog> log = [Episodes(1, On(2027, 1, 5), 138, 190)];

        var recap = await RecapAsync(RecapPeriod.Yearly(2027), entries, log);
        var story = await FactsAsync(entries, log, year: 2027);

        Assert.Equal((2027, 1), Assert.Single((await AvailabilityAsync(entries, log)).Years.Select(y => (y.Year, y.WatchedCount))));
        Assert.Equal([new WrappedYearDto(2027, 1)], await WrappedYearsAsync(entries, log));
        Assert.Equal([1], Ids(recap));
        Assert.Equal(52, recap.Stats.EpisodesWatched);
        Assert.Equal(52, story.Hours!.Episodes);
        Assert.Null(recap.Highlights.WatchingDays);
        Assert.Null(recap.Highlights.BiggestDay);
        Assert.Null(story.WatchingDays);
        Assert.Empty(await CalendarDaysAsync(entries, log));
    }

    [Fact]
    public async Task FinishedEarlierInTheYearTheEpisodesFilledInCountOnNoDay()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2027),
            [Entry(Anime(1), completedAt: new DateOnly(2027, 2, 10))],
            [
                Episodes(1, On(2027, 1, 5), 0, 5),
                Episodes(1, On(2027, 3, 1), 5, 12), Completion(1, On(2027, 3, 1), "Completed from Watching"),
                FinishDate(1, On(2027, 3, 1), "2027-02-10"),
            ]);

        Assert.Equal(12, recap.Stats.EpisodesWatched);
        Assert.Equal([(new DateOnly(2027, 1, 5), 5)], recap.Highlights.WatchingDays!.Days.Select(d => (d.Date, d.Episodes)));
    }

    [Theory]
    [InlineData(null, 5, 7)] // 28 December, which is in the 2027 Wrapped
    [InlineData("2026-12-10", 12, 0)] // corrected to a day in the 2026 one
    public async Task FinishedLastYearTheEpisodesFilledInAreInTheYearsOfTheFinishDate(string? corrected, int in2026, int in2027)
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: DateOnly.Parse(corrected ?? "2026-12-28"))];
        List<ActivityLog> log =
        [
            Episodes(1, On(2026, 12, 1), 0, 5),
            Episodes(1, On(2027, 1, 5), 5, 12), Completion(1, On(2027, 1, 5), "Completed from Watching"),
            FinishDate(1, On(2027, 1, 5), "2026-12-28"),
            .. corrected is null ? Array.Empty<ActivityLog>() : [FinishDate(1, On(2027, 1, 6), corrected)],
        ];

        var before = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);
        var after = await RecapAsync(RecapPeriod.Yearly(2027), entries, log);

        Assert.Equal(12, before.Stats.EpisodesWatched);
        Assert.Empty(after.Items);
        Assert.Equal(in2026, (await FactsAsync(entries, log)).Hours!.Episodes);
        Assert.Equal(in2027, (await FactsAsync(entries, log, year: 2027)).Hours?.Episodes ?? 0);
        Assert.Equal([new DateOnly(2026, 12, 1)], await CalendarDaysAsync(entries, log));
    }

    [Fact]
    public async Task CompletedFrom0WithAnOlderFinishDateItCountsInThatYearAlone()
    {
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: new DateOnly(2019, 5, 3))];
        List<ActivityLog> log =
        [
            Episodes(1, On(2027, 1, 5), 0, 12), Completion(1, On(2027, 1, 5), "Completed from PlanToWatch"),
            FinishDate(1, On(2027, 1, 5), "2019-05-03"),
        ];

        Assert.Equal(12, (await RecapAsync(RecapPeriod.Yearly(2019), entries, log)).Stats.EpisodesWatched);
        Assert.Empty((await RecapAsync(RecapPeriod.Yearly(2027), entries, log)).Items);
        Assert.Equal([2019], (await AvailabilityAsync(entries, log)).Years.Select(y => y.Year));
        Assert.Empty(await CalendarDaysAsync(entries, log));
    }

    [Fact]
    public async Task ARewatchFilledInWithAFinishDateCountsOnItBesideTheFirstWatch()
    {
        List<ActivityLog> log =
        [
            StatusChange(1, On(2027, 1, 4), "Completed -> Rewatching"),
            Episodes(1, On(2027, 3, 1), 0, 12), Completion(1, On(2027, 3, 1), "Completed from Rewatching"),
            FinishDate(1, On(2027, 3, 1), "2027-02-10"), CountSet(1, On(2027, 3, 1), 1),
        ];
        List<UserAnimeEntry> entries = [Entry(Anime(1), completedAt: new DateOnly(2027, 2, 10), rewatchCount: 1)];

        // As many whether the log has the first watch or not.
        Assert.Equal(24, (await RecapAsync(RecapPeriod.Yearly(2027), entries, log)).Stats.EpisodesWatched);
        Assert.Equal(24, (await RecapAsync(
            RecapPeriod.Yearly(2027), entries, [Episodes(1, On(2027, 1, 2), 0, 12), .. log])).Stats.EpisodesWatched);
    }

    // --- Films ---

    private static AnimeMetadata Film(int id) => Anime(id, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200);

    [Fact]
    public async Task AFilmWatchedTwiceIsOneFilmWithBothViewingsInItsTime()
    {
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Film(1), completedAt: new DateOnly(2026, 3, 1), rewatchCount: 1)],
            [
                Episodes(1, On(2026, 3, 1), 0, 1),
                StatusChange(1, On(2026, 5, 1), "Completed -> Rewatching"),
                Episodes(1, On(2026, 5, 2), 0, 1),
                Completion(1, On(2026, 5, 2, 11)),
            ]);

        Assert.Equal((1, 0, 14400L), (recap.Stats.MoviesWatched, recap.Stats.EpisodesWatched, recap.Stats.TimeSpentSeconds));
    }

    [Fact]
    public async Task AFilmIHaveStartedOverStillCountsWhereTheLogHasIt()
    {
        // Watched in March, then moved to Rewatching: the count stands at 0 again.
        var recap = await RecapAsync(
            RecapPeriod.Yearly(2026),
            [Entry(Film(1), status: WatchStatus.Rewatching, episodesWatched: 0)],
            [
                Episodes(1, On(2026, 3, 1), 0, 1),
                StatusChange(1, On(2026, 4, 1), "Completed -> Rewatching"), Episodes(1, On(2026, 4, 1), 1, 0),
            ]);

        Assert.Equal((1, 7200L), (recap.Stats.MoviesWatched, recap.Stats.TimeSpentSeconds));
    }

    // --- What aired ---

    [Fact]
    public async Task WhatAiredStillComesFromMyListWhileTheWatchingDaysShowTheLog()
    {
        List<UserAnimeEntry> entries =
            [Entry(Anime(1, airedFrom: new DateOnly(2026, 1, 8)), completedAt: new DateOnly(2026, 4, 1))];
        List<ActivityLog> log = [Episodes(1, On(2026, 3, 1), 0, 11)];

        var aired = await RecapAsync(RecapPeriod.Yearly(2026), entries, log, RecapTimeFilter.Aired);
        var watched = await RecapAsync(RecapPeriod.Yearly(2026), entries, log);

        Assert.Equal((12, 11), (aired.Stats.EpisodesWatched, DayEpisodes(aired)));
        Assert.Equal((11, 11), (watched.Stats.EpisodesWatched, DayEpisodes(watched)));
    }
}
