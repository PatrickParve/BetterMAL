using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.Tmdb;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// The pictures of a year's story (redesign-wrapped-data design.md D8, D9 and D10, tasks.md
// 4.1 and 4.2) as the builder picks them from what is stored. The orders the stored pictures
// arrive in are TmdbStoredPicturesTests' business, and WrappedStoryServiceTests goes through both.
public class WrappedStoryPicturesTests
{
    private static string File(string name) => $"{TmdbTestData.ImageBase}/{name}.jpg";

    private static StoredTmdbPictures Stored(
        string show = "tv/100", string[]? posters = null, string[]? backdrops = null, TmdbSetKey[]? neverFetched = null) => new(
        show,
        [.. (posters ?? []).Select(name => new TmdbPictureDto(File(name), TmdbImageKind.Poster, 2000, 3000))],
        [.. (backdrops ?? []).Select(name => new TmdbPictureDto(File(name), TmdbImageKind.Backdrop, 3840, 2160))],
        [.. neverFetched ?? []]);

    // The pictures of a story that holds the given entries, in their order.
    private static async Task<WrappedStoryPictures> PicturesAsync(
        List<UserAnimeEntry> entries, Dictionary<int, StoredTmdbPictures>? tmdb = null, Dictionary<int, List<string>>? mal = null,
        List<ActivityLog>? rows = null, SeriesRankingIndex? series = null) =>
        WrappedStoryPictures.Build(
            entries.Select(e => e.AnimeId).ToList(), await ReadAsync(2026, entries, rows),
            await PicksAsync(entries, rows, series: series), tmdb ?? [], mal ?? []);

    // --- Which anime are answers ---

    // A year in which every part is answered by an anime of its own, and four anime (15-18)
    // that answer none: the streak's, and three that only their genre and their months hold,
    // the first and the last I finished among them.
    private static (List<UserAnimeEntry> Entries, List<ActivityLog> Rows, SeriesRankingIndex Series) AnAnimeForEveryPart()
    {
        static UserAnimeEntry Watching(int id, int episodes) => Entry(Anime(id), null, WatchStatus.Watching, episodesWatched: episodes);
        List<UserAnimeEntry> entries =
        [
            Finished(Anime(1, malScore: 8.6), 10),
            Finished(Anime(2, malScore: 8.4), 9),
            Finished(Anime(3, malScore: 8.3), 9),
            Finished(Anime(4, malScore: 8.5), 9),
            Finished(Anime(5, malScore: 8.2), 9),
            Finished(Anime(6, mediaType: "movie", totalEpisodes: 1, malScore: 7.2), 7),
            Finished(Anime(7, genres: ["Drama"], malScore: 7.9), 8),
            Entry(Anime(8, airedFrom: new DateOnly(2026, 1, 8), malScore: 7.8), 8, WatchStatus.Completed, new DateOnly(2027, 2, 1)),
            Entry(Anime(9, totalEpisodes: 2, malScore: 8.0), 8, WatchStatus.Completed, new DateOnly(2020, 2, 1)),
            Finished(Anime(10, studios: ["Bones"]), null),
            Finished(Anime(11, studios: ["Bones"]), null),
            Finished(Anime(12, totalEpisodes: 100), null),
            Watching(13, 10),
            Finished(Anime(14, malScore: 8.9), 3),
            Watching(15, 2),
            Finished(Anime(16, genres: ["Comedy"]), null),
            Finished(Anime(17, genres: ["Comedy"]), null, new DateOnly(2025, 12, 20)),
            Finished(Anime(18, genres: ["Comedy"]), null, new DateOnly(2026, 12, 19)),
        ];
        List<ActivityLog> rows =
        [
            Episodes(13, On(2026, 8, 1), 0, 10),
            StatusChange(9, On(2026, 9, 1), "Completed -> Rewatching"), Episodes(9, On(2026, 9, 1, 11), 0, 2),
            Completion(9, On(2026, 9, 1, 11)),
            Episodes(15, On(2026, 10, 1), 0, 1), Episodes(15, On(2026, 10, 2), 1, 2),
        ];
        return (entries, rows, StoredSeries(Member(12, 12, isMainLine: true)));
    }

    [Fact]
    public async Task EveryAnimeThatAnswersAPartIsMarkedAndNoOther()
    {
        var (entries, rows, series) = AnAnimeForEveryPart();

        var picks = await PicksAsync(entries, rows, series: series);
        Assert.Equal([1, 2, 3, 4, 5], picks.TopFive);
        Assert.Equal((1, 6, 14), (picks.TopShow!.AnimeId, picks.Movie!.AnimeId, picks.Take!.AnimeId));
        Assert.Equal([7], picks.GenreFavourites.Select(g => g.AnimeId));
        Assert.Equal([8], picks.Seasons.Select(s => s.AnimeId));
        Assert.Equal([9], picks.Rewatched!.Anime.Select(a => a.AnimeId));
        Assert.Equal([10, 11], picks.Studio!.AnimeIds);
        Assert.Equal([12], picks.TopSeries!.AnimeIds);
        Assert.Equal([13], picks.BusiestDay!.Anime.Select(a => a.AnimeId));
        Assert.Equal([15], picks.Streak!.AnimeIds);
        Assert.Equal([16, 17, 18], picks.Genre!.AnimeIds.Order());
        Assert.Equal((17, 18), (picks.Months!.First!.AnimeId, picks.Months.Last!.AnimeId));

        var pictures = await PicturesAsync(entries, rows: rows, series: series);

        Assert.Equal(Enumerable.Range(1, 18), pictures.ByAnime.Keys);
        Assert.Equal(Enumerable.Range(1, 14), pictures.ByAnime.Where(a => a.Value.IsAnswer).Select(a => a.Key));
    }

    // --- Other pictures ---

    [Fact]
    public async Task OtherPicturesAreGivenOfTheAnswersAndOfTheStreaksAnimeAlone()
    {
        var (entries, rows, series) = AnAnimeForEveryPart();
        // The even ones have TMDB's, the odd ones MyAnimeList's.
        var pictures = await PicturesAsync(
            entries,
            entries.Where(e => e.AnimeId % 2 == 0).ToDictionary(e => e.AnimeId, e => Stored(posters: [$"poster-{e.AnimeId}"])),
            entries.Where(e => e.AnimeId % 2 == 1).ToDictionary(e => e.AnimeId, e => new List<string> { $"https://mal/{e.AnimeId}-b.jpg" }),
            rows, series);

        Assert.All(Enumerable.Range(1, 15), id => Assert.Equal(
            [id % 2 == 0 ? File($"poster-{id}") : $"https://mal/{id}-b.jpg"], pictures.ByAnime[id].OtherPictures));
        Assert.All(Enumerable.Range(16, 3), id => Assert.Empty(pictures.ByAnime[id].OtherPictures));
    }

    [Fact]
    public async Task TmdbsPostersAreGivenAndNeverMyAnimeListsWhenBothExist()
    {
        var pictures = await PicturesAsync(
            [Finished(Anime(1), 9)],
            new() { [1] = Stored(posters: ["b", "a"], backdrops: ["wide"]) },
            new() { [1] = ["https://mal/other.jpg"] });

        Assert.Equal([File("b"), File("a")], pictures.ByAnime[1].OtherPictures);
    }

    [Fact]
    public async Task MyAnimeListsPicturesAreGivenWhereTmdbHasNoPoster()
    {
        List<string> stored = ["https://mal/b.jpg", "https://mal/a.jpg"];
        var chosen = Finished(Anime(4), 9);
        chosen.Anime.PictureUrl = File("chosen");

        var pictures = await PicturesAsync(
            [Finished(Anime(1), 9), Finished(Anime(2), 9), Finished(Anime(3), 9), chosen, Finished(Anime(5), 9)],
            new()
            {
                // 1 has no TMDB id at all.
                [2] = Stored(backdrops: ["wide"]),
                [3] = Stored(neverFetched: [TmdbSetKey.Tv(100)]),
                // Its only poster is its own picture already.
                [4] = Stored(posters: ["chosen"]),
                [5] = Stored(),
            },
            new() { [1] = stored, [2] = stored, [3] = stored, [4] = stored });

        Assert.All([1, 2, 3, 4], id => Assert.Equal(stored, pictures.ByAnime[id].OtherPictures));
        // And with none stored anywhere, its own picture is all there is.
        Assert.Empty(pictures.ByAnime[5].OtherPictures);
    }

    [Fact]
    public async Task NoPictureIsTheOwnOneOfAnyAnimeInMyList()
    {
        static UserAnimeEntry WithPicture(UserAnimeEntry entry, string? url)
        {
            entry.Anime.PictureUrl = url;
            return entry;
        }

        List<UserAnimeEntry> entries =
        [
            WithPicture(Finished(Anime(1), 10), File("own-1")),
            WithPicture(Finished(Anime(2), 9), "https://mal/2.webp"),
            WithPicture(Finished(Anime(3), 9), null),
            // Nothing the period holds.
            WithPicture(Entry(Anime(4), null, WatchStatus.PlanToWatch, episodesWatched: 0), File("own-4")),
            WithPicture(Entry(Anime(5), null, WatchStatus.PlanToWatch, episodesWatched: 0), "https://mal/5.jpg"),
        ];
        var pictures = await PicturesAsync(
            entries,
            new() { [1] = Stored(posters: ["own-1", "p1", "own-4", "OWN-4", "p2"], backdrops: ["own-4", "w1", "own-1", "w2"]) },
            new()
            {
                // The same picture as the other file it comes in.
                [2] = ["https://mal/2.jpg", "https://mal/5.webp", "https://mal/2b.jpg"],
                [3] = ["https://mal/2.jpg", "https://mal/3.jpg"],
            });

        Assert.Equal([File("p1"), File("p2")], pictures.ByAnime[1].OtherPictures);
        Assert.Equal([File("w1"), File("w2")], pictures.ByAnime[1].Landscapes.Select(l => l.Url));
        Assert.Equal(["https://mal/2b.jpg"], pictures.ByAnime[2].OtherPictures);
        Assert.Equal(["https://mal/3.jpg"], pictures.ByAnime[3].OtherPictures);
    }

    [Fact]
    public async Task TwelveOfEachAtMostTheOwnOnesNotCounted()
    {
        static string[] Names(string of, int count) => [.. Enumerable.Range(1, count).Select(n => $"{of}-{n}")];
        var chosen = Finished(Anime(1), 9);
        chosen.Anime.PictureUrl = File("poster-3");
        var other = Entry(Anime(3), null, WatchStatus.PlanToWatch, episodesWatched: 0);
        other.Anime.PictureUrl = File("wide-1");

        var pictures = await PicturesAsync(
            [chosen, Finished(Anime(2), 8), other],
            new() { [1] = Stored(posters: Names("poster", 14), backdrops: Names("wide", 14)) },
            new() { [2] = [.. Names("https://mal/2", 13)] });

        Assert.Equal(new[] { 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 }.Select(n => File($"poster-{n}")), pictures.ByAnime[1].OtherPictures);
        Assert.Equal(Enumerable.Range(2, 12).Select(n => File($"wide-{n}")), pictures.ByAnime[1].Landscapes.Select(l => l.Url));
        Assert.Equal(Names("https://mal/2", 12), pictures.ByAnime[2].OtherPictures);
    }

    // --- Landscapes and their show ---

    [Fact]
    public async Task EveryAnimeHasItsLandscapesAndNamesTheirShowAnswerOrNot()
    {
        var pictures = await PicturesAsync(
            [Finished(Anime(1), 9), Finished(Anime(2), null), Finished(Anime(3), null), Finished(Anime(4), null)],
            new()
            {
                [1] = Stored("tv/100", backdrops: ["a", "b"]),
                [2] = Stored("movie/900", backdrops: ["b", "c"]),
                [4] = Stored("tv/400"),
            });

        Assert.Equal("tv/100", pictures.ByAnime[1].Show);
        Assert.Equal([new(File("a"), 3840), new(File("b"), 3840)], pictures.ByAnime[1].Landscapes);
        Assert.False(pictures.ByAnime[2].IsAnswer);
        Assert.Equal("movie/900", pictures.ByAnime[2].Show);
        Assert.Equal([new(File("b"), 3840), new(File("c"), 3840)], pictures.ByAnime[2].Landscapes);
        // One with no TMDB id.
        Assert.Null(pictures.ByAnime[3].Show);
        Assert.Empty(pictures.ByAnime[3].Landscapes);
        // And one whose show has none stored.
        Assert.Equal("tv/400", pictures.ByAnime[4].Show);
        Assert.Empty(pictures.ByAnime[4].Landscapes);
    }

    // --- What was never fetched ---

    [Fact]
    public async Task TheSetsNeededMostAreFetchedFirstEachOnceAndASeasonOnlyForItsPosters()
    {
        var (entries, rows, series) = AnAnimeForEveryPart();
        TmdbSetKey[] SetsOf(int id) => [TmdbSetKey.Tv(100 + id), TmdbSetKey.Season(100 + id, 1), TmdbSetKey.Movie(900 + id)];
        var tmdb = entries.ToDictionary(e => e.AnimeId, e => Stored(neverFetched: SetsOf(e.AnimeId)));
        // Another season of the top show's show, all of anime 2 stored, and no TMDB id for 3.
        tmdb[17] = Stored(neverFetched: [TmdbSetKey.Tv(101), TmdbSetKey.Season(101, 2)]);
        tmdb[2] = Stored();
        tmdb.Remove(3);

        var pictures = await PicturesAsync(entries, tmdb, rows: rows, series: series);

        // The top show, the take and the season's favourite, the other answers, and the rest,
        // where the streak's anime alone needs its season's posters.
        Assert.Equal(
            [
                .. new[] { 1, 14, 8, 4, 5, 6, 7, 9, 10, 11, 12, 13, 15 }.SelectMany(SetsOf),
                TmdbSetKey.Tv(116), TmdbSetKey.Movie(916), TmdbSetKey.Tv(118), TmdbSetKey.Movie(918),
            ],
            pictures.SetsToFetch);
    }
}
