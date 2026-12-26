using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// year-wrapped "A series' time in the period" (add-year-wrapped design.md D6, tasks.md 2.3):
// SeriesRankingIndex.PeriodTimeSeries over the period's per-anime time, and the story's top
// series from it. Every anime here runs 24 minutes an episode unless it says otherwise.
public class WrappedTopSeriesTests
{
    private const int Minutes24 = 1440;

    [Fact]
    public async Task ASecondSeasonAndAFilmBothCountOnceTheMainLineHasTime()
    {
        // The first season (100) is not on my list; the second season and the film are.
        var season2 = Finished(Anime(101, "Show 2nd Season"), 8);
        var film = Finished(Anime(102, "Show Movie", mediaType: "movie", totalEpisodes: 1, durationSeconds: 6000), 8);
        // 13 episodes: more than the second season alone, less than the season and the film.
        var lone = Finished(Anime(200, "Lone Show", totalEpisodes: 13), 7);
        var series = StoredSeries(
            Member(100, 100, isMainLine: true, order: 0, title: "Show"),
            Member(100, 101, isMainLine: true, order: 1, title: "Show 2nd Season"),
            Member(100, 102, isMainLine: false, order: 0, title: "Show Movie"));

        var facts = await FactsAsync([season2, film, lone], series: series);

        var top = facts.TopSeries!;
        Assert.Equal("Show", top.Title);
        Assert.Equal(12L * Minutes24 + 6000, top.Seconds);
        // A film is one episode, in the count as in the time.
        Assert.Equal(13, top.Episodes);
        Assert.Equal([101, 102], top.AnimeIds);
    }

    [Fact]
    public async Task ASeriesWithOnlyASideStoryWatchedDoesNotQualify()
    {
        var sideStory = Finished(Anime(101, "Side Story", totalEpisodes: 24), 8);
        var lone = Finished(Anime(200, "Lone Show"), 7);
        var series = StoredSeries(
            Member(100, 100, isMainLine: true, title: "Main Show"),
            Member(100, 101, isMainLine: false, title: "Side Story"));

        var facts = await FactsAsync([sideStory, lone], series: series);

        Assert.Equal("Lone Show", facts.TopSeries!.Title);
        Assert.Equal([200], facts.TopSeries.AnimeIds);
    }

    [Fact]
    public void AnAnimeSharedByTwoSeriesCountsInBoth()
    {
        var index = StoredSeries(
            Member(10, 10, isMainLine: true),
            Member(10, 30, isMainLine: true, order: 1),
            Member(20, 20, isMainLine: true),
            Member(20, 30, isMainLine: false));
        var times = new Dictionary<int, (long Seconds, int Episodes)> { [10] = (1000, 1), [20] = (500, 1), [30] = (3000, 2) };

        var results = index.PeriodTimeSeries(animeId => times.GetValueOrDefault(animeId));

        Assert.Equal((4000L, 3), (results.Single(r => r.SeriesId == 10).Seconds, results.Single(r => r.SeriesId == 10).Episodes));
        Assert.Equal((3500L, 3), (results.Single(r => r.SeriesId == 20).Seconds, results.Single(r => r.SeriesId == 20).Episodes));
        Assert.Equal([10, 20], results.Select(r => r.SeriesId));
    }

    [Fact]
    public async Task ASharedAnimeCountsTowardEverySeriesWhoseMainLineHasTime()
    {
        // The shared film's time makes series 20 the top series, ahead of a lone anime
        // that beats series 20's own main line alone.
        var shared = Finished(Anime(30, "Shared Film", mediaType: "movie", totalEpisodes: 1, durationSeconds: 9000), 8);
        var main20 = Finished(Anime(20, "Twenty", totalEpisodes: 2), 8);
        var lone = Finished(Anime(40, "Lone", totalEpisodes: 6), 8);
        var series = StoredSeries(
            Member(10, 10, isMainLine: true, title: "Ten"),
            Member(10, 30, isMainLine: false, title: "Shared Film"),
            Member(20, 20, isMainLine: true, title: "Twenty"),
            Member(20, 30, isMainLine: false, title: "Shared Film"));

        var facts = await FactsAsync([shared, main20, lone], series: series);

        // Series 10's main line has no time, so it does not qualify; series 20's does.
        Assert.Equal("Twenty", facts.TopSeries!.Title);
        Assert.Equal(2L * Minutes24 + 9000, facts.TopSeries.Seconds);
        Assert.Equal(3, facts.TopSeries.Episodes);
        Assert.Equal([30, 20], facts.TopSeries.AnimeIds);
    }

    [Fact]
    public async Task AFilmWithNoStoredSeriesIsATopSeriesOfOneEpisode()
    {
        var film = Finished(Anime(1, "Lone Film", mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 9);
        var shortShow = Finished(Anime(2, "Short Show", totalEpisodes: 3), 7);

        var facts = await FactsAsync([film, shortShow]);

        var top = facts.TopSeries!;
        Assert.Equal(("Lone Film", 7200L, 1), (top.Title, top.Seconds, top.Episodes));
        // The hours still list the film apart from the episodes.
        Assert.Equal(new WrappedStoryHoursDto(7200 + 3L * Minutes24, 3, 1), facts.Hours);
    }

    [Fact]
    public async Task EqualTimesGoToTheTitleAlphabetically()
    {
        // The same time; "alpha" comes before "Beta" ignoring case, though not by code point.
        var beta = Finished(Anime(1, "Beta"), 8);
        var alpha = Finished(Anime(2, "alpha"), 8);

        var facts = await FactsAsync([beta, alpha]);

        Assert.Equal("alpha", facts.TopSeries!.Title);
    }

    [Fact]
    public async Task TheTimeIsThePeriodsNotTheWholeLists()
    {
        // Seen in full twice before 2026 and three episodes of it logged in 2026.
        var longHistory = Entry(Anime(1, "Long History", totalEpisodes: 24), 9, WatchStatus.Completed,
            new DateOnly(2020, 1, 1), episodesWatched: 24, rewatchCount: 2);
        // Five episodes, all in 2026.
        var thisYear = Entry(Anime(2, "This Year"), 7, WatchStatus.Watching, episodesWatched: 5);

        var facts = await FactsAsync(
            [longHistory, thisYear],
            [Episodes(1, On(2026, 2, 1), 0, 3), Episodes(2, On(2026, 3, 1), 0, 5)]);

        Assert.Equal("This Year", facts.TopSeries!.Title);
        Assert.Equal(5L * Minutes24, facts.TopSeries.Seconds);
        Assert.Equal(5, facts.TopSeries.Episodes);
    }

    [Fact]
    public async Task TheSeriesChosenTitleIsUsed()
    {
        var member = Finished(Anime(1, "Root Title", englishTitle: "Root EN"), 8);
        var series = StoredSeries(Member(1, 1, isMainLine: true, title: "Root Title", englishTitle: "Root EN",
            selectedTitle: "Chosen Title"));

        var facts = await FactsAsync([member], series: series);

        Assert.Equal(("Chosen Title", null), (facts.TopSeries!.Title, facts.TopSeries.EnglishTitle));
    }

    [Fact]
    public async Task WithNoChoiceTheSeriesIsNamedByItsRoot()
    {
        var sequel = Finished(Anime(2, "Sequel"), 8);
        var series = StoredSeries(
            Member(1, 1, isMainLine: true, title: "Root Title", englishTitle: "Root EN"),
            Member(1, 2, isMainLine: true, order: 1, title: "Sequel"));

        var facts = await FactsAsync([sequel], series: series);

        Assert.Equal(("Root Title", "Root EN"), (facts.TopSeries!.Title, facts.TopSeries.EnglishTitle));
    }
}
