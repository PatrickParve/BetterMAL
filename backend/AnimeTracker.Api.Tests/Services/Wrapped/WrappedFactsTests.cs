using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// The Wrapped's other facts (add-year-wrapped design.md D2, D7, tasks.md 2.4): the
// opening's pictures, Hours watched, the busiest day, the longest streak, the favourite
// genre, the top studio and the hot takes, each over the 2026 Wrapped's anime.
public class WrappedFactsTests
{
    private const int Minutes24 = 1440;

    // --- The Opening's pictures ---

    [Fact]
    public async Task TheOpeningShowsSixAnimeByPeriodTimeWithTiesByRankThenTitle()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(7, "Short Favourite", totalEpisodes: 2), 10),
            Finished(Anime(6, "Three", totalEpisodes: 3), null),
            Finished(Anime(4, "Beta", totalEpisodes: 6), null),
            Finished(Anime(5, "alpha", totalEpisodes: 6), null),
            Finished(Anime(2, "Nine", totalEpisodes: 12), 9),
            Finished(Anime(3, "Ten", totalEpisodes: 12), 10),
            Finished(Anime(1, "Longest", totalEpisodes: 24), null),
        ]);

        // By time, so the best-ranked anime (7), watched least, is not among them.
        Assert.Equal([1, 3, 2, 5, 4, 6], wrapped.OpeningPictures.Select(a => a.AnimeId));
        Assert.Equal(Picture(1), wrapped.OpeningPictures[0].PictureUrl);
        Assert.Equal(7, wrapped.AnimeCount);
    }

    [Fact]
    public async Task ASingleAnimeIsTheOpeningsOnePicture()
    {
        var wrapped = await BuildAsync([Finished(Anime(1), 8)]);

        Assert.Equal(1, wrapped.AnimeCount);
        Assert.Equal([1], wrapped.OpeningPictures.Select(a => a.AnimeId));
    }

    // --- Hours watched ---

    [Fact]
    public async Task HoursComeFromTheRecapsStatBlock()
    {
        List<UserAnimeEntry> entries =
        [
            Finished(Anime(1, totalEpisodes: 12), 8),
            Finished(Anime(2, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 9),
            Entry(Anime(3, totalEpisodes: 24), null, WatchStatus.Watching, episodesWatched: 3),
        ];
        List<ActivityLog> rows = [Episodes(3, On(2026, 7, 1), 0, 3)];
        var data = await ReadAsync(2026, entries, rows);

        var wrapped = WrappedBuilder.Build(data, SeriesRankingIndex.Empty, AppTime);

        var stats = RecapStatsBuilder.Build(data.Included, data.WholeList, [], data.WatchLog, RecapTimeFilter.Watched);
        Assert.Equal(new WrappedHoursDto(stats.TimeSpentSeconds, stats.EpisodesWatched, stats.MoviesWatched), wrapped.Hours);
        Assert.Equal(new WrappedHoursDto(12L * Minutes24 + 7200 + 3L * Minutes24, 15, 1), wrapped.Hours);
    }

    [Fact]
    public async Task NoTimeSpentLeavesHoursWatchedOut()
    {
        var wrapped = await BuildAsync([Entry(Anime(1), 8, WatchStatus.Completed, new DateOnly(2026, 5, 1), episodesWatched: 0)]);

        Assert.Equal(1, wrapped.AnimeCount);
        Assert.Null(wrapped.Hours);
    }

    // --- The busiest day ---

    [Fact]
    public async Task TheBusiestDayResolvesItsAnimeInTheDaysOrder()
    {
        List<UserAnimeEntry> entries =
        [
            Entry(Anime(1, "Gamma", englishTitle: "Gamma EN"), null, WatchStatus.Watching, episodesWatched: 9),
            Entry(Anime(2, "Eight"), 8, WatchStatus.Watching, episodesWatched: 3),
            Entry(Anime(3, "Nine"), 9, WatchStatus.Watching, episodesWatched: 3),
            Entry(Anime(4, "One"), null, WatchStatus.Watching, episodesWatched: 1),
        ];
        List<ActivityLog> rows =
        [
            Episodes(1, On(2026, 9, 15), 0, 5),
            Episodes(2, On(2026, 9, 15), 0, 3),
            Episodes(3, On(2026, 9, 15), 0, 3),
            Episodes(4, On(2026, 9, 15), 0, 1),
            Episodes(1, On(2026, 9, 16), 5, 9),
        ];

        var wrapped = await BuildAsync(entries, rows);

        var day = wrapped.BusiestDay!;
        Assert.Equal((new DateOnly(2026, 9, 15), 12), (day.Date, day.Episodes));
        // Most episodes that day first, then my ranking's order (the 9 before the 8).
        Assert.Equal([1, 3, 2, 4], day.Anime.Select(a => a.AnimeId));
        Assert.Equal([5, 3, 3, 1], day.Anime.Select(a => a.Episodes));
        Assert.Equal(new WrappedDayAnimeDto(1, "Gamma", "Gamma EN", Picture(1), 5), day.Anime[0]);
    }

    [Fact]
    public async Task NoLoggedDayLeavesTheBusiestDayAndTheStreakOut()
    {
        var wrapped = await BuildAsync([Finished(Anime(1), 8), Finished(Anime(2), 7)]);

        Assert.Null(wrapped.BusiestDay);
        Assert.Null(wrapped.LongestStreak);
    }

    // --- The longest streak ---

    [Fact]
    public async Task AStreakOfOneDayIsLeftOut()
    {
        var wrapped = await BuildAsync(
            [Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 4)],
            [Episodes(1, On(2026, 3, 1), 0, 2), Episodes(1, On(2026, 3, 5), 2, 4)]);

        Assert.NotNull(wrapped.BusiestDay);
        Assert.Null(wrapped.LongestStreak);
    }

    [Fact]
    public async Task ATwoDayStreakIsKept()
    {
        var wrapped = await BuildAsync(
            [Entry(Anime(1), 8, WatchStatus.Watching, episodesWatched: 4)],
            [Episodes(1, On(2026, 3, 1), 0, 2), Episodes(1, On(2026, 3, 2), 2, 4)]);

        var streak = wrapped.LongestStreak!;
        Assert.Equal((2, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 2), 4), (streak.Days, streak.Start, streak.End, streak.Episodes));
    }

    [Fact]
    public async Task TheLongestStreakSumsItsEpisodesAndShowsItsTopThreeAnime()
    {
        List<UserAnimeEntry> entries =
        [
            Entry(Anime(1), null, WatchStatus.Watching, episodesWatched: 6),
            Entry(Anime(2), 8, WatchStatus.Watching, episodesWatched: 4),
            Entry(Anime(3), 9, WatchStatus.Watching, episodesWatched: 4),
            Entry(Anime(4), null, WatchStatus.Watching, episodesWatched: 1),
            Entry(Anime(5), null, WatchStatus.Watching, episodesWatched: 10),
        ];
        List<ActivityLog> rows =
        [
            Episodes(1, On(2026, 3, 3), 0, 3),
            Episodes(4, On(2026, 3, 3), 0, 1),
            Episodes(1, On(2026, 3, 4), 3, 6),
            Episodes(3, On(2026, 3, 4), 0, 2),
            Episodes(2, On(2026, 3, 5), 0, 4),
            Episodes(3, On(2026, 3, 5), 2, 4),
            // A bigger day, but on its own.
            Episodes(5, On(2026, 3, 10), 0, 10),
        ];

        var wrapped = await BuildAsync(entries, rows);

        var streak = wrapped.LongestStreak!;
        Assert.Equal((3, new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 5)), (streak.Days, streak.Start, streak.End));
        Assert.Equal(15, streak.Episodes);
        // 6 episodes, then the two fours in my ranking's order (the 9 before the 8).
        Assert.Equal([1, 3, 2], streak.Anime.Select(a => a.AnimeId));
        Assert.Equal(new DateOnly(2026, 3, 10), wrapped.BusiestDay!.Date);
    }

    // --- The favourite genre and the top studio ---

    [Fact]
    public async Task TheFavouriteGenreIsTheMostWatched()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, genres: ["Action"]), null),
            Finished(Anime(2, genres: ["Action"]), null),
            Finished(Anime(3, genres: ["Action", "Shounen"]), null),
            Finished(Anime(4, genres: ["Drama"]), 10),
            Finished(Anime(5, genres: ["Drama"]), 10),
        ]);

        Assert.Equal(("Action", 3), (wrapped.FavouriteGenre!.Name, wrapped.FavouriteGenre.AnimeCount));
    }

    [Fact]
    public async Task TheTopStudioIsTheMostWatchedEvenWithNoneOfItsAnimeScored()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, studios: ["MAPPA"]), null),
            Finished(Anime(2, studios: ["MAPPA"]), null),
            Finished(Anime(3, studios: ["MAPPA"]), null),
            Finished(Anime(4, studios: ["Wit Studio"]), 9),
            Finished(Anime(5, studios: ["Wit Studio"]), 9),
        ]);

        var studio = wrapped.TopStudio!;
        Assert.Equal(("MAPPA", 3), (studio.Name, studio.AnimeCount));
        Assert.Null(studio.ScoreRank);
    }

    [Fact]
    public async Task NoGenreOrStudioLeavesThoseSlidesOut()
    {
        var wrapped = await BuildAsync([Finished(Anime(1), 8)]);

        Assert.Null(wrapped.FavouriteGenre);
        Assert.Null(wrapped.TopStudio);
    }

    // --- The hot takes ---

    [Fact]
    public async Task TheHotTakesAreTheRecapsInItsOrder()
    {
        // Ten ordinary scores, enough to measure disagreement against, and two disagreements.
        (int My, double Mal)[] scores =
        [
            (7, 7.4), (7, 7.6), (8, 8.0), (8, 7.8), (6, 7.0), (6, 7.2), (7, 7.5), (8, 8.1), (7, 7.3), (6, 6.9),
            (3, 8.8), (10, 6.1),
        ];
        List<UserAnimeEntry> entries = [.. scores.Select((s, i) => Finished(Anime(i + 1, malScore: s.Mal), s.My))];
        var data = await ReadAsync(2026, entries);

        var wrapped = WrappedBuilder.Build(data, SeriesRankingIndex.Empty, AppTime);

        var stats = RecapStatsBuilder.Build(data.Included, data.WholeList, [], data.WatchLog, RecapTimeFilter.Watched);
        Assert.Equal(stats.HotTakes, wrapped.HotTakes);
        Assert.Equal([11, 12], wrapped.HotTakes.Select(t => t.AnimeId));
    }
}
