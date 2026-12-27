using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// What a year's story picks (redesign-wrapped-data design.md D6, D7, D11, D12, tasks.md
// 3.1-3.5), each over the 2026 period: 20 December 2025 through 19 December 2026.
public class WrappedStoryPicksTests
{
    // The year's top show where a test is about another part: it is held back from all of
    // them, and this one can't win any.
    private static UserAnimeEntry TopShow() => Finished(Anime(99, "Top Show"), 10);

    private static List<(string Genres, int AnimeId)> Cards(WrappedStoryPicks picks) =>
        picks.GenreFavourites.Select(g => (string.Join(", ", g.Genres), g.AnimeId)).ToList();

    // --- Favourites are anime I finished in the period ---

    [Fact]
    public async Task OnlyAScoredAnimeFinishedInThePeriodIsAFavourite()
    {
        // Each of these would win everything: a film and a romance, scored 10.
        static UserAnimeEntry Better(int id, WatchStatus status, DateOnly? completedAt, int? score = 10) =>
            Entry(Anime(id, mediaType: "movie", genres: ["Romance"]), score, status, completedAt);
        var day = new DateOnly(2026, 3, 10);

        var picks = await PicksAsync(
            [
                Better(1, WatchStatus.Rewatching, new DateOnly(2022, 3, 10)), // an older favourite, watched again this year
                Better(2, WatchStatus.Completed, new DateOnly(2022, 3, 10)), // and one I have finished again since
                Better(3, WatchStatus.Rewatching, null), // its completion date cleared
                Better(4, WatchStatus.Completed, new DateOnly(2025, 12, 19)),
                Better(5, WatchStatus.Completed, new DateOnly(2026, 12, 20)),
                Better(6, WatchStatus.Dropped, day),
                Better(7, WatchStatus.PlanToWatch, day),
                Better(8, WatchStatus.Completed, day, score: null),
                Entry(Anime(20), 6, WatchStatus.Completed, day),
                Entry(Anime(21), 5, WatchStatus.Completed, day),
            ],
            [
                .. new[] { 1, 2, 3 }.Select(id => StatusChange(id, On(2026, 3, 1), "Completed -> Rewatching")),
                .. new[] { 1, 2, 3, 7 }.Select(id => Episodes(id, On(2026, 3, 2), 0, 12)),
            ]);

        Assert.Equal(20, picks.TopShow!.AnimeId);
        Assert.Equal([20, 21], picks.TopFive);
        Assert.Null(picks.Movie);
        Assert.Empty(picks.GenreFavourites);
    }

    [Theory]
    [InlineData("2025-12-20", WatchStatus.Completed)]
    [InlineData("2026-12-19", WatchStatus.Completed)]
    // Being watched again, whether or not any of it is logged, and whatever I have set it to
    // since.
    [InlineData("2026-03-10", WatchStatus.Rewatching)]
    [InlineData("2026-03-10", WatchStatus.Watching)]
    [InlineData("2026-03-10", WatchStatus.OnHold)]
    public async Task ACompletionDateInsideThePeriodMakesAFavourite(string completedAt, WatchStatus status)
    {
        var picks = await PicksAsync(
            [Entry(Anime(1), 9, status, DateOnly.Parse(completedAt)), Finished(Anime(2), 8)]);

        Assert.Equal(1, picks.TopShow!.AnimeId);
        Assert.Equal([1, 2], picks.TopFive);
    }

    [Fact]
    public async Task MyRankingSettlesATieAndTheSameAnimeCanWinMoreThanOnce()
    {
        // By title the series would come first.
        var picks = await PicksAsync(
            [
                Finished(Anime(1, "A Series", genres: ["Action"]), 10),
                Finished(Anime(2, "The Film", mediaType: "movie", genres: ["Action"]), 10),
                Finished(Anime(3, "Another Film", mediaType: "movie", genres: ["Drama"]), 9),
            ],
            storedOrder: [2, 1]);

        Assert.Equal([2, 1, 3], picks.TopFive);
        Assert.Equal(2, picks.TopShow!.AnimeId);
        Assert.True(picks.TopShow.Won.Movie);
        Assert.Equal(["Action"], picks.TopShow.Won.Genres);
        Assert.Null(picks.Movie);
        Assert.Equal([("Drama", 3)], Cards(picks));
    }

    [Fact]
    public async Task TheFavouriteMovieIsTheBestRankedFilm()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            Finished(Anime(1, mediaType: "movie"), 7),
            Finished(Anime(2, mediaType: "movie"), 8),
            Finished(Anime(3), 9),
        ]);

        Assert.Equal(new WrappedStoryMovieDto(2), picks.Movie);
        Assert.False(picks.TopShow!.Won.Movie);
    }

    [Theory]
    [InlineData(1, new int[0])]
    [InlineData(2, new[] { 1, 2 })]
    [InlineData(3, new[] { 1, 2, 3 })]
    [InlineData(6, new[] { 1, 2, 3, 4, 5 })]
    public async Task TheTopFiveHoldsTheFirstFiveAndIsLeftOutBelowTwo(int favourites, int[] topFive)
    {
        var picks = await PicksAsync(
            [.. Enumerable.Range(1, favourites).Select(id => Finished(Anime(id), 11 - id)), Finished(Anime(50), null)]);

        Assert.Equal(topFive, picks.TopFive);
        Assert.Equal(1, picks.TopShow!.AnimeId);
    }

    [Fact]
    public async Task NothingScoredPicksNothing()
    {
        var picks = await PicksAsync(
            [
                Finished(Anime(1, mediaType: "movie", genres: ["Romance"], studios: ["Bones"], airedFrom: new DateOnly(2026, 1, 5)), null),
                Entry(Anime(2), null, WatchStatus.Rewatching, new DateOnly(2019, 1, 1), episodesWatched: 2),
            ],
            [StatusChange(2, On(2026, 2, 1), "Completed -> Rewatching"), Episodes(2, On(2026, 2, 2), 0, 2)]);

        Assert.Null(picks.TopShow);
        Assert.Null(picks.Movie);
        Assert.Null(picks.Take);
        Assert.Null(picks.Rewatched);
        Assert.Empty(picks.TopFive);
        Assert.Empty(picks.Seasons);
        Assert.Empty(picks.GenreFavourites);
        // What needs no score is still told, and nothing is held back from it.
        Assert.Equal(("Romance", 1), (picks.Genre!.Name, picks.Genre.Count));
        Assert.Equal([1], picks.Genre.FrontIds);
        Assert.Equal([1], picks.Studio!.AnimeIds);
        Assert.Equal(1, picks.Months!.First!.AnimeId);
    }

    // --- Genre favourites ---

    [Fact]
    public async Task AGenresFavouriteIsItsBestRankedAnimeWhenScored8OrHigher()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            Finished(Anime(1, genres: ["Romance"]), 8),
            Finished(Anime(2, genres: ["Romance"]), 9),
            Finished(Anime(3, genres: ["Isekai"]), 7),
            Finished(Anime(4, genres: ["Drama"]), 8),
            // Not the genre as MyAnimeList names it.
            Finished(Anime(5, genres: ["drama"]), 9),
        ]);

        Assert.Equal([("Romance", 2), ("Drama", 4), ("drama", 5)], Cards(picks));
    }

    [Fact]
    public async Task TheFiveKeepTheirOrderAndAnAnimeThatWonTwoComesOnceWithBoth()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            Finished(Anime(1, genres: ["Drama"]), 9),
            Finished(Anime(2, genres: ["Fantasy", "Isekai"]), 9),
            Finished(Anime(3, genres: ["Fantasy", "Action"]), 8),
            Finished(Anime(4, genres: ["Romance"]), 8),
        ]);

        Assert.Equal([("Romance", 4), ("Action", 3), ("Isekai, Fantasy", 2), ("Drama", 1)], Cards(picks));
    }

    // --- Another genre where one of the five has no favourite ---

    // Anime of one genre, one for each score.
    private static IEnumerable<UserAnimeEntry> OfGenre(string genre, int firstId, params int?[] scores) =>
        scores.Select((score, i) => Finished(Anime(firstId + i, genres: [genre]), score));

    [Fact]
    public async Task OtherGenresFollowTheFiveTheMostWatchedFirstAndNeverADemographic()
    {
        // The less watched have the better favourites and the earlier names.
        var picks = await PicksAsync(
        [
            TopShow(),
            .. OfGenre("Seinen", 60, 9, 9, 9, 9, 9),
            .. OfGenre("Sports", 10, 8, 7, 7, 7),
            .. OfGenre("Mystery", 20, 8, 7, 7),
            .. OfGenre("Drama", 30, 8),
            .. OfGenre("Adventure", 40, 9, 9),
        ]);

        Assert.Equal([("Drama", 30), ("Sports", 10), ("Mystery", 20), ("Adventure", 40)], Cards(picks));
    }

    [Fact]
    public async Task GenresWatchedAsOftenFollowTasteStatsOrder()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            .. OfGenre("Adult Cast", 10, 8, 8),
            .. OfGenre("Music", 20, 9, 8),
            .. OfGenre("Gore", 30, 9, 8),
            .. OfGenre("Space", 40, 9, 9),
        ]);

        // The higher weighted score first, and then the name.
        Assert.Equal([("Space", 40), ("Gore", 30), ("Music", 20), ("Adult Cast", 10)], Cards(picks));
    }

    [Fact]
    public async Task AGenreWhoseBestIsA7OrHasWonAlreadyIsPassedOver()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            Finished(Anime(1, genres: ["Action", "Sci-Fi"]), 9),
            // Sci-Fi's next best is high enough, and doesn't count.
            .. OfGenre("Sci-Fi", 10, 8, 8, 8, 8),
            .. OfGenre("Slice of Life", 20, 7, 7, 7, 7),
            Finished(Anime(30, genres: ["Sports", "Team Sports"]), 9),
            .. OfGenre("Sports", 31, 8, 8),
            // Won by an added genre already.
            Finished(Anime(33, genres: ["Team Sports"]), 8),
            .. OfGenre("Mystery", 40, 8),
        ]);

        Assert.Equal([("Action", 1), ("Sports", 30), ("Mystery", 40)], Cards(picks));
    }

    [Fact]
    public async Task AGenreTheTopShowWonIsNoGap()
    {
        var picks = await PicksAsync(
        [
            Finished(Anime(1, genres: ["Action", "Fantasy"]), 10),
            Finished(Anime(2, genres: ["Romance"]), 9),
            Finished(Anime(3, genres: ["Isekai"]), 9),
            Finished(Anime(4, genres: ["Drama"]), 9),
            .. OfGenre("Comedy", 10, 9, 9),
        ]);

        Assert.Equal([("Romance", 2), ("Isekai", 3), ("Drama", 4)], Cards(picks));
        Assert.Equal(["Action", "Fantasy"], picks.TopShow!.Won.Genres);
    }

    [Fact]
    public async Task TwoGenresThatShareAFavouriteLeaveNoGap()
    {
        var picks = await PicksAsync(
        [
            TopShow(),
            Finished(Anime(1, genres: ["Isekai", "Fantasy"]), 9),
            Finished(Anime(2, genres: ["Romance"]), 9),
            Finished(Anime(3, genres: ["Action"]), 9),
            Finished(Anime(4, genres: ["Drama"]), 9),
            .. OfGenre("Comedy", 10, 9, 9),
        ]);

        Assert.Equal([("Romance", 2), ("Action", 3), ("Isekai, Fantasy", 1), ("Drama", 4)], Cards(picks));
    }

    [Fact]
    public async Task TheTopShowCanWinAnAddedGenreAndFillsItsPlace()
    {
        var picks = await PicksAsync(
        [
            Finished(Anime(1, genres: ["Mystery"]), 10),
            Finished(Anime(2, genres: ["Romance"]), 9),
            Finished(Anime(3, genres: ["Action"]), 9),
            Finished(Anime(4, genres: ["Isekai"]), 9),
            Finished(Anime(5, genres: ["Fantasy"]), 9),
            .. OfGenre("Mystery", 10, 8),
            .. OfGenre("Comedy", 20, 9),
        ]);

        // Mystery takes Drama's place, so Comedy has none.
        Assert.Equal([("Romance", 2), ("Action", 3), ("Isekai", 4), ("Fantasy", 5)], Cards(picks));
        Assert.Equal(["Mystery"], picks.TopShow!.Won.Genres);
    }

    [Theory]
    [InlineData(7, 5)]
    [InlineData(5, 5)]
    [InlineData(3, 3)]
    public async Task AListWithNoneOfTheFiveGetsAsManyOthersAsThereAreUpToFive(int genres, int given)
    {
        var picks = await PicksAsync(
            [TopShow(), .. Enumerable.Range(1, genres).SelectMany(n => OfGenre($"Genre {n}", n * 10, [.. Enumerable.Repeat<int?>(8, 10 - n)]))]);

        Assert.Equal(Enumerable.Range(1, given).Select(n => ($"Genre {n}", n * 10)), Cards(picks));
    }

    // --- Season favourites ---

    [Fact]
    public async Task ASeasonsFavouriteIsTheBestRankedOfMyWholeListWheneverIFinishedIt()
    {
        var picks = await PicksAsync(
            [
                // Finished this year, and of no season of it.
                Finished(Anime(1, airedFrom: new DateOnly(2012, 10, 5)), 10),
                Finished(Anime(2, airedFrom: new DateOnly(2026, 1, 8)), 8),
                Entry(Anime(3, airedFrom: new DateOnly(2026, 2, 1)), 9, WatchStatus.Completed, new DateOnly(2027, 2, 1)),
                Finished(Anime(4, airedFrom: new DateOnly(2026, 4, 3)), 8),
                Entry(Anime(5, airedFrom: new DateOnly(2026, 5, 1)), 9, WatchStatus.Watching, episodesWatched: 3),
                // Scored, but only planned: my ranking doesn't hold it, and summer has no other.
                Entry(Anime(6, airedFrom: new DateOnly(2026, 7, 1)), 10, WatchStatus.PlanToWatch, episodesWatched: 0),
                Entry(Anime(7, airedFrom: new DateOnly(2026, 8, 1)), null, WatchStatus.Completed, new DateOnly(2026, 9, 1)),
                Entry(Anime(8, airedFrom: new DateOnly(2026, 10, 1)), 4, WatchStatus.Dropped, new DateOnly(2026, 11, 1)),
                Finished(Anime(9, airedFrom: new DateOnly(2025, 10, 1)), 9),
            ]);

        Assert.Equal([new("winter", 3), new("spring", 5), new("fall", 8)], picks.Seasons);
        Assert.Null(picks.TopShow!.Won.Season);
    }

    [Fact]
    public async Task AnAnimeBelongsToTheSeasonItIsFiledUnderAndElseToItsFirstAirDates()
    {
        // None of them finished in the period, so none is the top show.
        static UserAnimeEntry Aired(int id, int score, DateOnly? airedFrom) =>
            Entry(Anime(id, airedFrom: airedFrom), score, WatchStatus.Completed, new DateOnly(2027, 5, 1));

        var picks = await PicksAsync(
            [
                Aired(1, 10, new DateOnly(2026, 6, 29)), // two days early for the summer it opened
                Aired(2, 8, new DateOnly(2026, 5, 3)),
                Aired(3, 10, new DateOnly(2026, 9, 29)),
                Aired(4, 10, new DateOnly(2026, 1, 1)), // last year's fall, which it closed
                Aired(5, 8, null),
                Aired(6, 9, null),
            ],
            filedSeasons: new()
            {
                [1] = (2026, "summer"), [3] = (2026, "fall"), [4] = (2025, "fall"), [5] = (2026, "winter"),
            });

        Assert.Equal([new("winter", 5), new("spring", 2), new("summer", 1), new("fall", 3)], picks.Seasons);
    }

    // --- Anime I rewatched ---

    private static readonly DateTimeOffset LogBegan = On(2026, 7, 9);

    // An anime scored 9, moved to Rewatching on the given day of 2026 and watched to its end
    // again the day after.
    private static List<ActivityLog> WatchedAgain(int animeId, int month, int day) =>
    [
        StatusChange(animeId, On(2026, month, day), "Completed -> Rewatching"),
        Episodes(animeId, On(2026, month, day), 12, 0),
        Episodes(animeId, On(2026, month, day + 1), 0, 12),
        Completion(animeId, On(2026, month, day + 1)),
    ];

    [Fact]
    public async Task AnAnimeFinishedInThePeriodHasItsStoredCountThoughTheLogMissedIt()
    {
        var picks = await PicksAsync(
            [TopShow(), Entry(Anime(1), 9, WatchStatus.Completed, new DateOnly(2025, 12, 21), rewatchCount: 5)],
            logStart: LogBegan);

        Assert.Equal(1, picks.Rewatched!.Count);
        Assert.Equal([new(1, 5)], picks.Rewatched.Anime);
    }

    [Fact]
    public async Task AnAnimeFinishedBeforeThePeriodIsNamedWithoutANumber()
    {
        var picks = await PicksAsync(
            [
                TopShow(),
                Entry(Anime(1), 9, WatchStatus.Completed, new DateOnly(2024, 5, 1), rewatchCount: 2),
                // Its completion date cleared, so nothing says when I finished it first.
                Entry(Anime(2), 8, WatchStatus.Completed, null, rewatchCount: 1),
                // Not rewatched this year at all.
                Entry(Anime(3), 9, WatchStatus.Completed, new DateOnly(2024, 5, 1), rewatchCount: 3),
            ],
            [.. WatchedAgain(1, 8, 1), .. WatchedAgain(2, 8, 5), Episodes(3, On(2026, 9, 1), 11, 12)]);

        Assert.Equal(2, picks.Rewatched!.Count);
        Assert.Equal([new(1, null), new(2, null)], picks.Rewatched.Anime);
    }

    [Fact]
    public async Task AnAnimeRewatchedAgainAfterThePeriodHasTheLastCountLoggedUpToItsEnd()
    {
        // Eleven in the evening of 19 December here, and an hour later the 20th.
        var (lastEvening, nextDay) = (On(2026, 12, 19, 21), On(2026, 12, 19, 22));
        static UserAnimeEntry InMarch(int id, int storedCount) =>
            Entry(Anime(id), 9, WatchStatus.Completed, new DateOnly(2026, 3, 1), rewatchCount: storedCount);

        var picks = await PicksAsync(
            [TopShow(), InMarch(1, 6), InMarch(2, 9), InMarch(3, 3), InMarch(4, 7), InMarch(5, 1)],
            [
                CountSet(1, On(2026, 8, 1), 4),
                CountSet(1, On(2026, 8, 20), 5),
                StatusChange(1, On(2027, 2, 1), "Completed -> Rewatching"),
                // The number set later is of a later year.
                CountSet(2, On(2026, 8, 1), 2),
                CountSet(2, nextDay, 9),
                // Set on the last evening: nothing happened to it since.
                CountSet(3, lastEvening, 3),
                // Moved to Rewatching both times, with never a number.
                .. WatchedAgain(4, 9, 1),
                StatusChange(4, nextDay, "Completed -> Rewatching"),
                // Rewatched only after the period.
                CountSet(5, On(2027, 1, 5), 1),
            ],
            logStart: LogBegan);

        Assert.Equal([new(1, 5), new(2, 2), new(3, 3), new(4, null)], picks.Rewatched!.Anime);
        Assert.Equal(4, picks.Rewatched.Count);
    }

    [Theory]
    [InlineData("2026-07-09T10:00Z", false)]
    // Eleven in the evening of the period's last day here, and an hour later the next.
    [InlineData("2024-12-19T21:00Z", true)]
    [InlineData("2024-12-19T22:00Z", false)]
    [InlineData(null, false)]
    public async Task ACountIsKnownWhenTheLogBeganByThePeriodsLastDay(string? began, bool known)
    {
        var picks = await PicksAsync(
            [
                Entry(Anime(99), 10, WatchStatus.Completed, new DateOnly(2024, 6, 1)),
                Entry(Anime(1), 9, WatchStatus.Completed, new DateOnly(2024, 6, 1), rewatchCount: 1),
            ],
            year: 2024, logStart: began is null ? null : DateTimeOffset.Parse(began));

        if (known)
            Assert.Equal([new(1, 1)], picks.Rewatched!.Anime);
        else
            Assert.Null(picks.Rewatched);
    }

    [Fact]
    public async Task AnAnimeScored7IsNotToldAndTheOthersStandInMyRankingsOrder()
    {
        var picks = await PicksAsync(
            [
                TopShow(),
                Entry(Anime(1), 7, WatchStatus.Completed, new DateOnly(2026, 3, 1), rewatchCount: 4),
                Entry(Anime(2), 8, WatchStatus.Completed, new DateOnly(2026, 3, 1), rewatchCount: 1),
                Entry(Anime(3), 7, WatchStatus.Completed, new DateOnly(2020, 3, 1)),
                Entry(Anime(4), 9, WatchStatus.Completed, new DateOnly(2020, 3, 1)),
                Entry(Anime(5), 9, WatchStatus.Completed, new DateOnly(2020, 3, 1)),
                Entry(Anime(6), null, WatchStatus.Completed, new DateOnly(2020, 3, 1)),
            ],
            [.. WatchedAgain(3, 8, 1), .. WatchedAgain(4, 8, 3), .. WatchedAgain(5, 8, 5), .. WatchedAgain(6, 8, 7)],
            storedOrder: [5, 4]);

        Assert.Equal([new(5, null), new(4, null), new(2, 1)], picks.Rewatched!.Anime);
    }

    [Fact]
    public async Task AnAnimeMovedToRewatchingAfterThePeriodIsNotRewatchedInIt()
    {
        var picks = await PicksAsync(
            [TopShow(), Entry(Anime(1), 9, WatchStatus.Rewatching, new DateOnly(2026, 3, 1), episodesWatched: 2)],
            [StatusChange(1, On(2027, 1, 5), "Completed -> Rewatching"), Episodes(1, On(2027, 1, 6), 0, 2)],
            logStart: LogBegan);

        // Still finished in the period, with nothing to say of a rewatch.
        Assert.Contains(1, picks.TopFive);
        Assert.Null(picks.Rewatched);
    }

    [Fact]
    public async Task ARewatchIHaveNotFinishedIsNone()
    {
        var picks = await PicksAsync(
            [
                TopShow(),
                Entry(Anime(1), 9, WatchStatus.Rewatching, new DateOnly(2026, 3, 1), episodesWatched: 2),
                // Moved to Rewatching with nothing watched since: the period doesn't hold it.
                Entry(Anime(2), 9, WatchStatus.Rewatching, new DateOnly(2020, 3, 1), episodesWatched: 0),
                // Backed out of after 2 episodes.
                Entry(Anime(3), 9, WatchStatus.Completed, new DateOnly(2020, 3, 1)),
                // Set back to Completed a month later, with nothing watched. It is in the period
                // for its first watch.
                Entry(Anime(4), 9, WatchStatus.Completed, new DateOnly(2026, 3, 1)),
            ],
            [
                StatusChange(1, On(2026, 10, 1), "Completed -> Rewatching"), Episodes(1, On(2026, 10, 1), 12, 0),
                Episodes(1, On(2026, 10, 2), 0, 2),
                StatusChange(2, On(2026, 11, 30), "Completed -> Rewatching"), Episodes(2, On(2026, 11, 30), 12, 0),
                StatusChange(3, On(2026, 8, 1), "Completed -> Rewatching"),
                Episodes(3, On(2026, 8, 2), 0, 2),
                StatusChange(3, On(2026, 8, 3), "Rewatching -> Completed"),
                StatusChange(4, On(2026, 8, 1), "Completed -> Rewatching"),
                Completion(4, On(2026, 9, 1)),
            ]);

        Assert.Null(picks.Rewatched);
    }

    [Fact]
    public async Task ARewatchBegunInOneYearAndFinishedInTheNextIsTheNextOnes()
    {
        List<UserAnimeEntry> entries = [TopShow(), Entry(Anime(1), 9, WatchStatus.Completed, new DateOnly(2020, 3, 1))];
        List<ActivityLog> log =
        [
            StatusChange(1, On(2027, 12, 10), "Completed -> Rewatching"),
            Episodes(1, On(2027, 12, 11), 0, 11),
            Episodes(1, On(2028, 1, 5), 11, 12), Completion(1, On(2028, 1, 5), "Completed from Rewatching"),
            CountSet(1, On(2028, 1, 5), 1),
        ];

        Assert.Null((await PicksAsync(entries, log, year: 2027)).Rewatched);
        Assert.Equal([new(1, null)], (await PicksAsync(entries, log, year: 2028)).Rewatched!.Anime);
    }

    [Theory]
    // Eleven in the evening of the 2026 period's last day here, and an hour later the next.
    [InlineData(21, 2026)]
    [InlineData(22, 2027)]
    public async Task ARewatchIsOfThePeriodItsLastDayHereIsIn(int hourUtc, int year)
    {
        List<UserAnimeEntry> entries = [TopShow(), Entry(Anime(1), 9, WatchStatus.Completed, new DateOnly(2020, 3, 1))];
        List<ActivityLog> log =
        [
            StatusChange(1, On(2026, 12, 19, 8), "Completed -> Rewatching"),
            Episodes(1, On(2026, 12, 19, hourUtc), 0, 12), Completion(1, On(2026, 12, 19, hourUtc)),
        ];

        foreach (var asked in new[] { 2026, 2027 })
            Assert.Equal(asked == year, (await PicksAsync(entries, log, year: asked)).Rewatched is not null);
    }

    [Fact]
    public void ALoggedCountIsReadBackAndNoOtherDetailIsOne()
    {
        Assert.Equal(12, ActivityDetail.ParseRewatchCount(ActivityDetail.RewatchCount(12)));
        Assert.Equal(0, ActivityDetail.ParseRewatchCount(ActivityDetail.RewatchCount(0)));
        Assert.All(
            [ActivityDetail.Episode(12), ActivityDetail.Score(9), ActivityDetail.StatusChange(WatchStatus.Completed, WatchStatus.Rewatching), null],
            detail => Assert.Null(ActivityDetail.ParseRewatchCount(detail)));
    }

    // --- The favourite genre ---

    // The order design.md D7 gives a set, worked out apart from the builder.
    private static List<int> InHashOrder(string purpose, IEnumerable<int> animeIds) => animeIds
        .Select(id => (Id: id, Hash: SHA256.HashData(Encoding.ASCII.GetBytes($"2026:{purpose}:{id}"))))
        .OrderBy(x => BitConverter.ToString(x.Hash), StringComparer.Ordinal)
        .Select(x => x.Id)
        .ToList();

    // As many action anime as asked for, each scored a little lower than the one before.
    private static List<UserAnimeEntry> ActionAnime(int count) =>
        [.. Enumerable.Range(1, count).Select(id => Finished(Anime(id, genres: ["Action"]), Math.Max(1, 10 - (id / 2))))];

    [Fact]
    public async Task TheGenresAnimeStandInAnOrderThatMeansNothingTheTopShowAmongThem()
    {
        var picks = await PicksAsync([.. ActionAnime(12), Finished(Anime(50, genres: ["Drama"]), 10)]);

        var genre = picks.Genre!;
        Assert.Equal(("Action", 12), (genre.Name, genre.Count));
        Assert.Equal(InHashOrder("wall", Enumerable.Range(1, 12)), genre.AnimeIds);
        // The same worked out with Python's hashlib, so not with this test's own reading.
        Assert.Equal([4, 1, 9, 10, 7, 8, 11, 5, 6, 3, 12, 2], genre.AnimeIds);
    }

    [Fact]
    public async Task OneMoreAnimeStandsSomewhereAmongTheOthersWhichKeepTheirOrder()
    {
        var before = (await PicksAsync(ActionAnime(12))).Genre!.AnimeIds;
        var after = (await PicksAsync(ActionAnime(13))).Genre!.AnimeIds;

        Assert.Equal(13, after.Count);
        Assert.Equal(before, after.Where(id => id != 13));
    }

    [Fact]
    public async Task TheGenresFrontAnimeAreNeverTheTopFiveAndTheBestRankedWithASongLeadsThem()
    {
        // The Top 5 are 1, 50, 2, 3 and 4, and 4 has a song too.
        List<UserAnimeEntry> entries = [.. ActionAnime(12), Finished(Anime(50, genres: ["Drama"]), 10)];

        var picks = await PicksAsync(entries, storedOrder: [1, 50], animeWithSongs: [4, 7, 9, 12]);

        Assert.Equal([1, 50, 2, 3, 4], picks.TopFive);
        Assert.Equal([7, .. InHashOrder("front", [5, 6, 8, 9, 10, 11, 12])], picks.Genre!.FrontIds);
    }

    [Fact]
    public async Task WithNoSongsTheBestRankedLeadsTheGenresFrontAnime()
    {
        var picks = await PicksAsync(ActionAnime(12));

        Assert.Equal([1, 2, 3, 4, 5], picks.TopFive);
        Assert.Equal([6, .. InHashOrder("front", [7, 8, 9, 10, 11, 12])], picks.Genre!.FrontIds);
    }

    [Theory]
    [InlineData(5)]
    // Too few for a Top 5, and still the top show's.
    [InlineData(1)]
    public async Task AGenreOnlyTheTopFiveCarriesHasNoFrontAnime(int count)
    {
        var picks = await PicksAsync(ActionAnime(count), animeWithSongs: [1, 2, 3, 4, 5]);

        Assert.Equal(count, picks.Genre!.AnimeIds.Count);
        Assert.Empty(picks.Genre.FrontIds);
    }

    // --- The top studio ---

    [Fact]
    public async Task TheStudiosFirstAnimeIsTheBestRankedOutsideTheTopFive()
    {
        static UserAnimeEntry By(string studio, int id, int? score) => Finished(Anime(id, studios: [studio]), score);

        var picks = await PicksAsync(
        [
            By("Bones", 1, 10), By("Bones", 2, 9), By("Trigger", 3, 9), By("Trigger", 4, 9), By("Trigger", 5, 9),
            By("Bones", 6, 7), By("Bones", 7, null), By("Bones", 8, 6), By("Trigger", 9, 8),
        ]);

        Assert.Equal([1, 2, 3, 4, 5], picks.TopFive);
        // Five with the top show, which it doesn't name.
        Assert.Equal(("Bones", 5), (picks.Studio!.Name, picks.Studio.Count));
        Assert.Equal([6, 2, 8, 7], picks.Studio.AnimeIds);
    }

    [Fact]
    public async Task AStudioWithAllItsAnimeInTheTopFiveKeepsMyRankingsOrder()
    {
        var picks = await PicksAsync(
            [.. Enumerable.Range(1, 4).Select(id => Finished(Anime(id, studios: ["Bones"]), 11 - id))]);

        Assert.Equal(4, picks.Studio!.Count);
        Assert.Equal([2, 3, 4], picks.Studio.AnimeIds);
    }

    [Fact]
    public async Task TheMostWatchedGenreAndStudioAreToldThoughNoneOfTheirAnimeIsScored()
    {
        var picks = await PicksAsync(
        [
            .. Enumerable.Range(1, 3).Select(id => Finished(Anime(id, genres: ["Action", "Shounen"], studios: ["Bones"]), null)),
            .. Enumerable.Range(4, 2).Select(id => Finished(Anime(id, genres: ["Drama"], studios: ["Trigger"]), 10)),
            Finished(Anime(6, genres: ["Shounen"]), null),
        ]);

        // Shounen is carried by more, and is no genre.
        Assert.Equal(("Action", 3), (picks.Genre!.Name, picks.Genre.Count));
        Assert.Equal(("Bones", 3), (picks.Studio!.Name, picks.Studio.Count));
    }

    [Fact]
    public async Task NoGenreAndNoStudioLeaveThosePartsOut()
    {
        var picks = await PicksAsync([Finished(Anime(1, genres: ["Shounen"]), 9), Finished(Anime(2), 8)]);

        Assert.Null(picks.Genre);
        Assert.Null(picks.Studio);
    }

    // --- The hottest take ---

    // Ten ordinary scores to measure a disagreement against, and three disagreements: one I
    // haven't finished (11), then one I dropped (12), then a smaller one (13).
    private static (List<UserAnimeEntry> Entries, List<ActivityLog> Rows) Disagreements(bool finishedOnes = true)
    {
        (int My, double Mal)[] ordinary =
            [(7, 7.4), (7, 7.6), (8, 8.0), (8, 7.8), (6, 7.0), (6, 7.2), (7, 7.5), (8, 8.1), (7, 7.3), (6, 6.9)];
        List<UserAnimeEntry> entries =
        [
            TopShow(),
            .. ordinary.Select((s, i) => Finished(Anime(i + 1, malScore: s.Mal), s.My)),
            Entry(Anime(11, malScore: 8.9), 1, WatchStatus.Watching, episodesWatched: 3),
        ];
        if (finishedOnes)
        {
            entries.Add(Entry(Anime(12, malScore: 8.7), 2, WatchStatus.Dropped, new DateOnly(2026, 5, 1)));
            entries.Add(Finished(Anime(13, malScore: 6.2), 9));
        }

        return (entries, [Episodes(11, On(2026, 8, 1), 0, 3)]);
    }

    [Theory]
    [InlineData(true, true, 12, 2, 8.7)]
    [InlineData(false, true, 11, 1, 8.9)]
    [InlineData(false, false, 11, 1, 8.9)]
    public async Task TheHottestTakeIsTheFirstWhoseScoreMayBeShown(
        bool hidden, bool completedShown, int animeId, int myScore, double malScore)
    {
        var (entries, rows) = Disagreements();

        var picks = await PicksAsync(entries, rows, scores: new(hidden, completedShown));

        Assert.Equal(new WrappedStoryTakeDto(animeId, myScore, malScore), picks.Take);
        Assert.False(picks.TopShow!.Won.Take);
    }

    [Fact]
    public async Task ATakeWhoseScoreIsHiddenLeavesNoTakeWhenThereIsNoOther()
    {
        var (entries, rows) = Disagreements(finishedOnes: false);

        Assert.Null((await PicksAsync(entries, rows, scores: ScoresHidden)).Take);
        Assert.Equal(11, (await PicksAsync(entries, rows, scores: ScoresShown)).Take!.AnimeId);
    }

    // With the app's setting for completed and dropped shows off, theirs are hidden like all
    // others (score-visibility "Setting off keeps completed and dropped scores hidden").
    [Fact]
    public async Task NoTakeIsToldWhileEveryScoreIsHidden()
    {
        var (entries, rows) = Disagreements();

        Assert.Null((await PicksAsync(entries, rows, scores: new(Hidden: true, CompletedShown: false))).Take);
    }

    // --- Holding back the top show ---

    // An id nothing else in a story can look like, so it can be searched for.
    private const int Hero = 424242;

    [Fact]
    public async Task ATopShowThatWinsEverythingIsNamedByNoPartBeforeItsOwn()
    {
        var april21 = new DateOnly(2026, 4, 21);
        List<UserAnimeEntry> entries =
        [
            Entry(
                Anime(Hero, "Hero", mediaType: "movie", totalEpisodes: 24, genres: ["Action", "Fantasy"], studios: ["Bones"],
                    airedFrom: new DateOnly(2026, 4, 5), malScore: 5.9),
                10, WatchStatus.Completed, april21, rewatchCount: 5),
            Finished(Anime(2, genres: ["Action", "Romance"], studios: ["Bones"], malScore: 8.2), 9, april21),
            Finished(Anime(3, genres: ["Action"], studios: ["Bones"], malScore: 7.9), 8, new DateOnly(2026, 5, 1)),
            Finished(Anime(4, genres: ["Fantasy"], airedFrom: new DateOnly(2026, 5, 1), malScore: 7.8), 8, new DateOnly(2026, 5, 2)),
            Finished(Anime(5, airedFrom: new DateOnly(2026, 1, 9), malScore: 7.9), 8, new DateOnly(2026, 5, 3)),
            Finished(Anime(6, mediaType: "movie", totalEpisodes: 1, malScore: 7.8), 8, new DateOnly(2026, 5, 4)),
            // Rewatched too, and long finished.
            Entry(Anime(7, malScore: 8.0), 8, WatchStatus.Completed, new DateOnly(2020, 5, 4)),
            // A smaller disagreement than the top show's.
            Finished(Anime(8, malScore: 8.1), 4, new DateOnly(2026, 5, 5)),
            .. Enumerable.Range(9, 4).Select(id => Finished(Anime(id, malScore: 7.4), 7, new DateOnly(2026, 5, 6))),
        ];
        List<ActivityLog> rows =
        [
            Episodes(Hero, On(2026, 4, 20), 0, 14), Episodes(3, On(2026, 4, 20), 0, 2),
            Episodes(2, On(2026, 4, 21, 9), 0, 3), Episodes(Hero, On(2026, 4, 21, 8), 14, 24),
            .. WatchedAgain(7, 9, 1),
        ];
        var series = StoredSeries(Member(Hero, Hero, isMainLine: true), Member(Hero, 70, isMainLine: true, order: 1));

        var picks = await PicksAsync(entries, rows, series: series);

        // Whatever is told before it, but for the small pictures of a whole set.
        var before = JsonSerializer.Serialize(picks with
        {
            TopShow = null,
            TopFive = [],
            Months = picks.Months! with { Months = [] },
            Genre = picks.Genre! with { AnimeIds = [] },
        });
        Assert.DoesNotContain($"{Hero}", before);

        Assert.Equal(Hero, picks.TopShow!.AnimeId);
        Assert.Equal(Hero, picks.TopFive[0]);
        var won = picks.TopShow.Won;
        Assert.Equal((true, "spring", true, true, 5), (won.Movie, won.Season, won.Take, won.Series, won.Times));
        Assert.Equal(["Action", "Fantasy"], won.Genres);

        // What it won is left out, though each has another it could have gone to.
        Assert.Null(picks.TopSeries);
        Assert.Null(picks.Take);
        Assert.Null(picks.Movie);
        Assert.Equal([new("winter", 5)], picks.Seasons);
        Assert.Equal([("Romance", 2)], Cards(picks));

        // What it is one of keeps the others and the true count.
        Assert.Equal((16, 16 * 24, 2), (picks.BusiestDay!.Episodes, picks.BusiestDay.Minutes, picks.BusiestDay.Count));
        Assert.Equal([new(3, 2, 48)], picks.BusiestDay.Anime);
        Assert.Equal(29, picks.Streak!.Episodes);
        Assert.Equal([2, 3], picks.Streak.AnimeIds);
        Assert.Equal(new WrappedStoryBingeDto(april21, 2, 3), picks.Streak.Binge);
        Assert.Equal(3, picks.Studio!.Count);
        Assert.Equal([2, 3], picks.Studio.AnimeIds);
        Assert.Equal(2, picks.Rewatched!.Count);
        Assert.Equal([new(7, null)], picks.Rewatched.Anime);
        Assert.Equal(3, picks.Genre!.Count);
        Assert.Equal(new WrappedStoryFinishDto(2, april21), picks.Months!.First);

        // And the whole sets hold it.
        Assert.Equal([Hero, 2], picks.Months.Months[4].AnimeIds);
        Assert.Contains(Hero, picks.Genre.AnimeIds);
        Assert.Contains(Hero, (await FactsAsync(entries, rows, series: series)).ByTime.Select(t => t.AnimeId));
    }

    [Fact]
    public async Task TheTopShowsSeriesNamesItsOtherAnimeAndAnotherNamesake()
    {
        var picks = await PicksAsync(
            [
                Finished(Anime(Hero, "Saga", totalEpisodes: 12), 10),
                Finished(Anime(2, "Saga 2", totalEpisodes: 6), 8),
                Finished(Anime(3, "Saga 3", totalEpisodes: 24), 8),
            ],
            series: StoredSeries(
                Member(Hero, Hero, isMainLine: true, title: "Saga"), Member(Hero, 2, isMainLine: true, order: 1),
                Member(Hero, 3, isMainLine: true, order: 2)));

        var series = picks.TopSeries!;
        Assert.Equal(("Saga", 3, 42), (series.Title, series.Count, series.Episodes));
        Assert.Equal([3, 2], series.AnimeIds);
        Assert.Equal(3, series.NamesakeId);
        Assert.False(picks.TopShow!.Won.Series);
    }

    [Fact]
    public async Task AnotherAnimeOfTheSameDayStandsInForTheLastFinished()
    {
        var (first, last) = (new DateOnly(2026, 2, 1), new DateOnly(2026, 12, 13));

        var picks = await PicksAsync(
            [Finished(Anime(Hero), 10, last), Finished(Anime(2), 7, first), Finished(Anime(3), 7, last), Finished(Anime(4), 8, last)],
            [Episodes(3, On(2026, 12, 13, 9), 0, 12), Episodes(Hero, On(2026, 12, 13, 18), 0, 12)]);

        Assert.Equal(new WrappedStoryFinishDto(2, first), picks.Months!.First);
        Assert.Equal(new WrappedStoryFinishDto(3, last), picks.Months.Last);
    }

    [Theory]
    [InlineData("2026-02-01", "2026-06-01", null, 2)]
    [InlineData("2026-06-01", "2026-02-01", 2, null)]
    public async Task AnEndOfTheYearThatIsTheTopShowsAloneIsLeftOut(string topShowsDay, string othersDay, int? first, int? last)
    {
        var picks = await PicksAsync(
            [Finished(Anime(Hero), 10, DateOnly.Parse(topShowsDay)), Finished(Anime(2), 8, DateOnly.Parse(othersDay))]);

        Assert.Equal(first, picks.Months!.First?.AnimeId);
        Assert.Equal(last, picks.Months.Last?.AnimeId);
        Assert.Equal(2, picks.Months.Months.Sum(m => m.AnimeIds.Count));
    }

    [Theory]
    // The only other one is the first, and not the last as well.
    [InlineData(2, 2, null)]
    [InlineData(3, 2, 3)]
    // The top show alone: its month is still told.
    [InlineData(1, null, null)]
    public async Task AYearFinishedInOneDayNamesNoAnimeTwice(int finished, int? first, int? last)
    {
        var picks = await PicksAsync([.. Enumerable.Range(1, finished).Select(id => Finished(Anime(id), 11 - id))]);

        Assert.Equal(first, picks.Months!.First?.AnimeId);
        Assert.Equal(last, picks.Months.Last?.AnimeId);
        Assert.Equal(Enumerable.Range(1, finished), picks.Months.Months[6].AnimeIds);
    }

    [Fact]
    public async Task ADayAndAStreakOfTheTopShowAloneAreToldAndNameNoAnime()
    {
        var picks = await PicksAsync(
            [Finished(Anime(Hero), 10), Finished(Anime(2), 8)],
            [Episodes(Hero, On(2026, 5, 30), 0, 5), Episodes(Hero, On(2026, 5, 31), 5, 12)]);

        Assert.Equal((new DateOnly(2026, 5, 31), 7, 168, 1),
            (picks.BusiestDay!.Date, picks.BusiestDay.Episodes, picks.BusiestDay.Minutes, picks.BusiestDay.Count));
        Assert.Empty(picks.BusiestDay.Anime);
        Assert.Equal((new DateOnly(2026, 5, 30), 12, 2), (picks.Streak!.Start, picks.Streak.Episodes, picks.Streak.Days.Count));
        Assert.Empty(picks.Streak.AnimeIds);
        Assert.Null(picks.Streak.Binge);
    }

    [Fact]
    public async Task AStudioAndARewatchOfTheTopShowAloneAreLeftOut()
    {
        var picks = await PicksAsync(
            [Entry(Anime(Hero, studios: ["Bones"]), 10, WatchStatus.Completed, new DateOnly(2026, 3, 1), rewatchCount: 2), Finished(Anime(2), 8)],
            logStart: LogBegan);

        Assert.Null(picks.Studio);
        Assert.Null(picks.Rewatched);
        Assert.Equal(2, picks.TopShow!.Won.Times);
    }

    [Fact]
    public async Task ATopShowThatWonNothingElseSaysSo()
    {
        var picks = await PicksAsync(
            [
                TopShow(),
                // Longer, a film, of a genre and of a season.
                Finished(Anime(1, mediaType: "movie", totalEpisodes: 50, genres: ["Drama"], airedFrom: new DateOnly(2026, 1, 9)), 9),
            ],
            [Episodes(1, On(2026, 5, 1), 0, 50), StatusChange(99, On(2026, 9, 1), "Completed -> Rewatching"), Episodes(99, On(2026, 9, 2), 0, 12)]);

        var won = picks.TopShow!.Won;
        // It was rewatched, and how often isn't known.
        Assert.Equal((false, null, false, false, null), (won.Movie, won.Season, won.Take, won.Series, won.Times));
        Assert.Empty(won.Genres);
        Assert.Equal(new WrappedStoryMovieDto(1), picks.Movie);
        Assert.Equal([("Drama", 1)], Cards(picks));
        Assert.Equal([new("winter", 1)], picks.Seasons);
    }
}
