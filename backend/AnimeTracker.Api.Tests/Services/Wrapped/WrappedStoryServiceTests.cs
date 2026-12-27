using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// A year's story as it is read (redesign-wrapped-data design.md D2-D4, tasks.md 4.1-4.3): the
// real repositories, artwork service and catalogue reader over one database, with a TMDB
// client that fails when it is asked for anything.
public class WrappedStoryServiceTests
{
    private static Task<WrappedStoryDto> StoryAsync(
        AnimeTrackerDbContext db, int year = 2026, WrappedScoreVisibility? scores = null, IAnimeThemesReads? themes = null) =>
        StoryServiceOver(db, themes).GetStoryAsync(year, scores ?? ScoresHidden);

    private static WrappedStoryAnimeDto AnimeOf(WrappedStoryDto story, int id) => story.Anime.Single(a => a.AnimeId == id);

    // A stored backdrop, of a width of its own.
    private static TmdbTvImage OfShow(int tvId, string path, string? language, int width, int position) => new()
    {
        TvId = tvId, FilePath = path, Kind = TmdbImageKind.Backdrop, Language = language,
        Width = width, Height = width * 9 / 16, Position = position,
    };

    private static TmdbMovieImage OfFilm(int movieId, string path, string? language, int width, int position) => new()
    {
        MovieId = movieId, FilePath = path, Kind = TmdbImageKind.Backdrop, Language = language,
        Width = width, Height = width * 9 / 16, Position = position,
    };

    private static void Map(AnimeTrackerDbContext db, int animeId, int? tvId = null, int? season = null, int[]? movieIds = null) =>
        db.AnimeIdMappings.Add(new AnimeIdMapping
        {
            AnimeId = animeId, TmdbTvId = tvId, TmdbSeasonNumber = season, TmdbMovieIds = [.. movieIds ?? []], ImdbIds = [],
        });

    // --- The period, and my list as it stands ---

    [Fact]
    public async Task ACompletionOn19DecemberCountsInItsYearAndOneOn20DecemberInTheNext()
    {
        using var db = CreateDb();
        await SeedAsync(db,
        [
            Finished(Anime(1, "Nineteenth"), 8, new DateOnly(2026, 12, 19)),
            Finished(Anime(2, "Twentieth"), 8, new DateOnly(2026, 12, 20)),
        ]);

        Assert.Equal([1], (await StoryAsync(db, 2026)).Anime.Select(a => a.AnimeId));
        Assert.Equal([2], (await StoryAsync(db, 2027)).Anime.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task EpisodesAt2330On19DecemberAnd0010On20DecemberFallOnEitherSide()
    {
        using var db = CreateDb();
        await SeedAsync(db,
            [
                Entry(Anime(1, "Late Evening"), null, WatchStatus.Watching, episodesWatched: 3),
                Entry(Anime(2, "Just After Midnight"), null, WatchStatus.Watching, episodesWatched: 2),
            ],
            [
                // 23:30 on 19 December in Helsinki is 21:30 UTC; 00:10 on the 20th is 22:10 UTC on the 19th.
                Episodes(1, On(2026, 12, 19, hourUtc: 21, minuteUtc: 30), 0, 3),
                Episodes(2, On(2026, 12, 19, hourUtc: 22, minuteUtc: 10), 0, 2),
            ]);

        var (story2026, story2027) = (await StoryAsync(db, 2026), await StoryAsync(db, 2027));

        Assert.Equal([1], story2026.Anime.Select(a => a.AnimeId));
        Assert.Equal((3, new DateOnly(2026, 12, 19)), (story2026.Hours!.Episodes, story2026.BusiestDay!.Date));
        Assert.Equal([2], story2027.Anime.Select(a => a.AnimeId));
        Assert.Equal((2, new DateOnly(2026, 12, 20)), (story2027.Hours!.Episodes, story2027.BusiestDay!.Date));
    }

    [Fact]
    public async Task AnEditShowsTheNextTimeTheStoryIsRead()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Finished(Anime(1), 7), Finished(Anime(2), 8)]);
        Assert.Equal(2, (await StoryAsync(db)).TopShow!.AnimeId);

        var entry = await db.UserAnimeEntries.SingleAsync(e => e.AnimeId == 1);
        entry.MyScore = 10;
        await db.SaveChangesAsync();

        var story = await StoryAsync(db);
        Assert.Equal((1, 10), (story.TopShow!.AnimeId, AnimeOf(story, 1).MyScore));
    }

    // --- The anime of a story ---

    [Fact]
    public async Task AStoryHoldsThePeriodsAnimeByTimeAndThenThoseOnlyAPartNames()
    {
        using var db = CreateDb();
        await SeedAsync(
            db,
            [
                Finished(Anime(1, "Short", totalEpisodes: 3, englishTitle: "Short, in English"), 10),
                Finished(Anime(2, totalEpisodes: 24), null),
                Finished(Anime(3), 8),
                // Finished in the period and being watched again since, with nothing logged: its finish date
                // puts it in the period, a whole run long.
                Entry(Anime(4), 7, WatchStatus.Rewatching, new DateOnly(2026, 3, 1), episodesWatched: 0),
                // A season's favourites, finished after the period or not at all.
                Entry(Anime(5, airedFrom: new DateOnly(2026, 1, 8)), 9, WatchStatus.Completed, new DateOnly(2027, 1, 1)),
                Entry(Anime(6, airedFrom: new DateOnly(2026, 4, 8)), 6, WatchStatus.Dropped),
                // Nothing names these.
                Entry(Anime(7, airedFrom: new DateOnly(2026, 1, 9)), 8, WatchStatus.Completed, new DateOnly(2027, 1, 2)),
                Entry(Anime(8), null, WatchStatus.PlanToWatch, episodesWatched: 0),
            ]);

        var story = await StoryAsync(db);

        Assert.Equal((2026, new DateOnly(2025, 12, 20), new DateOnly(2026, 12, 19), 4), (story.Year, story.Start, story.End, story.AnimeCount));
        Assert.Equal([2, 3, 4, 1], story.ByTime.Select(t => t.AnimeId));
        Assert.Equal([2, 3, 4, 1, 5, 6], story.Anime.Select(a => a.AnimeId));
        Assert.Equal([new("winter", 5), new("spring", 6)], story.Seasons);

        var topShow = AnimeOf(story, 1);
        Assert.Equal(("Short", "Short, in English", Picture(1), 10, 1), (topShow.Title, topShow.EnglishTitle, topShow.PictureUrl, topShow.MyScore, topShow.Rank));
        // One I never scored has no place in my ranking, and the others have theirs in all of it.
        Assert.Equal((null, null), (AnimeOf(story, 2).MyScore, AnimeOf(story, 2).Rank));
        Assert.Equal([3, 2, 5, 6], new[] { 3, 5, 4, 6 }.Select(id => AnimeOf(story, id).Rank!.Value));
    }

    [Fact]
    public async Task EveryAnimeAPartNamesIsInTheStoryOnce()
    {
        using var db = CreateDb();
        await SeedAYearAsync(db);

        var story = await StoryAsync(db);

        // Every number a part gives as an anime's id, read from the story as it is sent.
        var named = new HashSet<int>();
        void Collect(JsonElement element, string name)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                    Collect(property.Value, property.Name);
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray())
                    Collect(item, name);
            else if (name is "AnimeId" or "AnimeIds" or "FrontIds" or "NamesakeId" or "TopFive")
                named.Add(element.GetInt32());
        }
        Collect(JsonSerializer.SerializeToElement(story with { Anime = [] }), "");

        Assert.Equal(story.Anime.Select(a => a.AnimeId).Distinct(), story.Anime.Select(a => a.AnimeId));
        Assert.Equal(story.Anime.Select(a => a.AnimeId).Order(), named.Order());
    }

    [Fact]
    public async Task AYearWithNothingWatchedSaysSoAndNothingElse()
    {
        using var db = CreateDb();
        await SeedAsync(db,
        [
            // Belongs to a season of 2009, and wasn't watched in it.
            Entry(Anime(1, airedFrom: new DateOnly(2009, 1, 9)), 10, WatchStatus.Completed, new DateOnly(2020, 1, 1)),
            // Only planned, whatever date it carries.
            Entry(Anime(2), 9, WatchStatus.PlanToWatch, new DateOnly(2009, 5, 1), episodesWatched: 0),
        ]);

        var story = await StoryAsync(db, 2009);

        Assert.Equal(
            JsonSerializer.Serialize(new WrappedStoryDto(
                2009, new DateOnly(2008, 12, 20), new DateOnly(2009, 12, 19), 0, [], [], null, null, null, null, null, null, null, null,
                null, [], [], null, null, null, [], 0)),
            JsonSerializer.Serialize(story));
    }

    // --- What the picks need read ---

    [Fact]
    public async Task ThePicksFollowTheStoredSeasonsTheWholeLogAndTheHiddenScores()
    {
        using var db = CreateDb();
        (int My, double Mal)[] ordinary =
            [(7, 7.4), (7, 7.6), (8, 8.0), (8, 7.8), (6, 7.0), (6, 7.2), (7, 7.5), (8, 8.1), (7, 7.3), (6, 6.9)];
        await SeedAsync(
            db,
            [
                Finished(Anime(20), 10),
                .. ordinary.Select((s, i) => Finished(Anime(i + 1, malScore: s.Mal), s.My)),
                Entry(Anime(11, malScore: 8.9), 1, WatchStatus.Watching, episodesWatched: 3),
                Entry(Anime(12, malScore: 8.7), 2, WatchStatus.Dropped, new DateOnly(2026, 5, 1)),
                // Aired two days before the season it is filed under.
                Finished(Anime(13, airedFrom: new DateOnly(2026, 9, 29)), 8),
                Entry(Anime(14), 9, WatchStatus.Completed, new DateOnly(2026, 3, 1), rewatchCount: 4),
            ],
            [
                Episodes(11, On(2026, 8, 1), 0, 3),
                CountSet(14, On(2026, 8, 2), 3), StatusChange(14, On(2027, 1, 5), "Completed -> Rewatching"),
            ]);
        db.SeasonAnimeListings.Add(new SeasonAnimeListing { AnimeId = 13, Year = 2026, Season = "fall" });
        await db.SaveChangesAsync();

        var hidden = await StoryAsync(db);
        var shown = await StoryAsync(db, scores: ScoresShown);

        Assert.Equal([new("fall", 13)], hidden.Seasons);
        Assert.Equal([new(14, 3)], hidden.Rewatched!.Anime);
        Assert.Equal(12, hidden.Take!.AnimeId);
        Assert.Equal(11, shown.Take!.AnimeId);
    }

    // --- Pictures ---

    [Fact]
    public async Task LandscapesComeWithoutTextFirstThenTheWideThenTheFilmsThenTheBestRated()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Finished(Anime(1), 9)]);
        Map(db, 1, tvId: 100, season: 1, movieIds: [900]);
        db.TmdbTvImageSets.Add(new TmdbTvImageSet
        {
            TvId = 100, FetchedAt = DateTimeOffset.UtcNow, Images =
            [
                OfShow(100, "/en.jpg", "en", 3840, 0), OfShow(100, "/ja.jpg", "ja", 3840, 1),
                OfShow(100, "/narrow.jpg", null, 1280, 2), OfShow(100, "/a-second.jpg", null, 3840, 4), OfShow(100, "/b-first.jpg", null, 1920, 3),
            ],
        });
        db.TmdbMovieImageSets.Add(new TmdbMovieImageSet
        {
            MovieId = 900, FetchedAt = DateTimeOffset.UtcNow,
            Images = [OfFilm(900, "/film-narrow.jpg", null, 1280, 0), OfFilm(900, "/film.jpg", null, 3840, 9)],
        });
        await db.SaveChangesAsync();

        var landscapes = AnimeOf(await StoryAsync(db), 1).Landscapes;

        Assert.Equal(
            [
                new($"{ImageBase}/film.jpg", 3840), new($"{ImageBase}/b-first.jpg", 1920), new($"{ImageBase}/a-second.jpg", 3840),
                new($"{ImageBase}/film-narrow.jpg", 1280), new($"{ImageBase}/narrow.jpg", 1280),
                new($"{ImageBase}/ja.jpg", 3840), new($"{ImageBase}/en.jpg", 3840),
            ],
            landscapes);
    }

    [Fact]
    public async Task TwoSeasonsNameOneShowAFilmAloneItselfAndAnAnimeWithoutAnIdNone()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Finished(Anime(1), 9), Finished(Anime(2), 9), Finished(Anime(3, mediaType: "movie"), 9), Finished(Anime(4), 9)]);
        Map(db, 1, tvId: 100, season: 1);
        Map(db, 2, tvId: 100, season: 2, movieIds: [901]);
        Map(db, 3, movieIds: [900]);
        db.TmdbTvImageSets.Add(TvSet(100, Fresh, Backdrop("/show.jpg", null)));
        db.TmdbMovieImageSets.Add(MovieSet(900, Fresh, Backdrop("/film.jpg", null)));
        await db.SaveChangesAsync();

        var story = await StoryAsync(db);

        Assert.Equal(["tv/100", "tv/100", "movie/900", null], new[] { 1, 2, 3, 4 }.Select(id => AnimeOf(story, id).Show));
        Assert.Equal([1, 1, 1, 0], new[] { 1, 2, 3, 4 }.Select(id => AnimeOf(story, id).Landscapes.Count));
        // Both seasons' posters and the second one's film were never fetched.
        Assert.Equal(3, story.PicturesToFetch);
    }

    [Fact]
    public async Task AnAnswersPostersAreItsSeasonsFirstAndElseMyAnimeListsPictures()
    {
        using var db = CreateDb();
        var (withPosters, without) = (Anime(1), Anime(2));
        withPosters.PictureUrls = ["https://mal/1-b.jpg"];
        without.PictureUrls = [Picture(2), "https://mal/2-b.jpg"];
        await SeedAsync(db, [Finished(withPosters, 9), Finished(without, 8)]);
        Map(db, 1, tvId: 100, season: 2, movieIds: [900]);
        Map(db, 2, tvId: 200);
        db.TmdbTvImageSets.Add(TvSet(100, Fresh, Poster("/show.jpg", "ja")));
        db.TmdbSeasonImageSets.Add(SeasonSet(100, 2, Fresh, Poster("/season.jpg", "ja")));
        db.TmdbMovieImageSets.Add(MovieSet(900, Fresh, Poster("/film.jpg", "ja")));
        await db.SaveChangesAsync();

        var story = await StoryAsync(db);

        Assert.Equal(
            [$"{ImageBase}/season.jpg", $"{ImageBase}/film.jpg", $"{ImageBase}/show.jpg"], AnimeOf(story, 1).OtherPictures);
        Assert.Equal(["https://mal/2-b.jpg"], AnimeOf(story, 2).OtherPictures);
    }

    [Fact]
    public async Task WithoutAnyTmdbPictureThereIsNoLandscapeAndEveryOtherPartIsTheSame()
    {
        async Task<WrappedStoryDto> Story(bool withTmdb)
        {
            using var db = CreateDb();
            await SeedAYearAsync(db);
            if (withTmdb)
            {
                Map(db, 1, tvId: 100, season: 1);
                Map(db, 2, tvId: 200);
                Map(db, 5, movieIds: [900]);
                db.TmdbTvImageSets.Add(TvSet(100, Fresh, Poster("/poster.jpg", "ja"), Backdrop("/show.jpg", null)));
                db.TmdbMovieImageSets.Add(MovieSet(900, Fresh, Backdrop("/film.jpg", null)));
                await db.SaveChangesAsync();
            }

            return await StoryAsync(db);
        }

        var (with, without) = (await Story(true), await Story(false));

        Assert.Equal([1, 5], with.Anime.Where(a => a.Landscapes.Count > 0).Select(a => a.AnimeId).Order());
        Assert.Equal((2, 0), (with.PicturesToFetch, without.PicturesToFetch));
        Assert.All(without.Anime, a => Assert.Empty(a.Landscapes));
        Assert.All(without.Anime, a => Assert.Null(a.Show));

        static string ButForPictures(WrappedStoryDto story) => JsonSerializer.Serialize(story with
        {
            PicturesToFetch = 0,
            Anime = story.Anime.Select(a => a with { OtherPictures = [], Show = null, Landscapes = [] }).ToList(),
        });
        Assert.Equal(ButForPictures(with), ButForPictures(without));
    }

    // --- Songs ---

    [Fact]
    public async Task EveryAnimeHasItsSongsWithAudioOpeningsFirstReadAllAtOnce()
    {
        using var db = CreateDb();
        await SeedAsync(
            db,
            [
                Finished(Anime(1), 9), Finished(Anime(2), null), Finished(Anime(3), null), Finished(Anime(4), null),
                // Only a season names it.
                Entry(Anime(5, airedFrom: new DateOnly(2026, 1, 8)), 9, WatchStatus.Completed, new DateOnly(2027, 1, 1)),
                Entry(Anime(6), 9, WatchStatus.Completed, new DateOnly(2020, 1, 1)),
            ]);
        static AnimeTheme Silent(AnimeTheme theme)
        {
            theme.AudioUrl = null;
            return theme;
        }
        db.AnimeThemes.AddRange(
            StoredThemes.Row(1, 11, AnimeThemeKind.Ending, 1),
            StoredThemes.Row(1, 12, AnimeThemeKind.Opening, 10),
            StoredThemes.Row(1, 13, AnimeThemeKind.Opening, 2, songTitle: "Second", artists: ["Someone", "Someone else"]),
            Silent(StoredThemes.Row(1, 14, AnimeThemeKind.Opening, 1)),
            StoredThemes.Row(2, 21, AnimeThemeKind.Ending, 2, songTitle: null),
            Silent(StoredThemes.Row(3, 31)),
            StoredThemes.Row(5, 51),
            StoredThemes.Row(6, 61));
        StoredThemes.MarkSynced(db);
        await db.SaveChangesAsync();
        var themes = new CountedThemes(new AnimeThemesReads(db));

        var story = await StoryAsync(db, themes: themes);

        Assert.Equal(["OP2", "OP10", "ED1"], AnimeOf(story, 1).Songs.Select(s => s.Label));
        var song = AnimeOf(story, 1).Songs[0];
        Assert.Equal((13, AnimeThemeKind.Opening, "Second", "https://a.animethemes.moe/T13.ogg"), (song.ThemeId, song.Kind, song.SongTitle, song.AudioUrl));
        Assert.Equal(["Someone", "Someone else"], song.Artists);
        Assert.Equal((AnimeThemeKind.Ending, null), (AnimeOf(story, 2).Songs.Single().Kind, AnimeOf(story, 2).Songs.Single().SongTitle));
        Assert.Empty(AnimeOf(story, 3).Songs);
        Assert.Empty(AnimeOf(story, 4).Songs);
        Assert.Equal(["OP1"], AnimeOf(story, 5).Songs.Select(s => s.Label));
        // One read, of every anime of the story and no other.
        Assert.Equal([story.Anime.Select(a => a.AnimeId)], themes.Reads);
    }

    [Fact]
    public async Task TheGenresFirstFrontAnimeIsOneWithASong()
    {
        using var db = CreateDb();
        await SeedAsync(db, [.. Enumerable.Range(1, 9).Select(id => Finished(Anime(id, genres: ["Action"]), 10 - (id / 2)))]);
        db.AnimeThemes.Add(StoredThemes.Row(8, 81));
        StoredThemes.MarkSynced(db);
        await db.SaveChangesAsync();

        var story = await StoryAsync(db);

        Assert.Equal([1, 2, 3, 4, 5], story.TopFive);
        Assert.Equal(8, story.Genre!.FrontIds[0]);
        Assert.Equal([6, 7, 9], story.Genre.FrontIds.Skip(1).Order());
    }

    // The catalogue's reader, with the ids of every read.
    private sealed class CountedThemes(IAnimeThemesReads inner) : IAnimeThemesReads
    {
        public List<IEnumerable<int>> Reads { get; } = [];

        public Task<AnimeThemesDto> GetForAnimeAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<SeriesThemesDto> GetForSeriesAsync(IReadOnlyList<int> animeIds, CancellationToken ct = default)
        {
            Reads.Add(animeIds);
            return inner.GetForSeriesAsync(animeIds, ct);
        }
    }

    // --- A year with something for every part ---

    [Fact]
    public async Task AFullYearHasEveryPart()
    {
        using var db = CreateDb();
        await SeedAYearAsync(db);

        var story = await StoryAsync(db);

        Assert.All(
            new object?[]
            {
                story.Hours, story.Months, story.Months!.First, story.Months.Last, story.TopSeries, story.WatchingDays, story.BusiestDay,
                story.Streak, story.Streak!.Binge, story.Genre, story.Studio, story.Take, story.Rewatched, story.Movie, story.TopShow,
            },
            Assert.NotNull);
        Assert.Equal((1, 2), (story.TopShow!.AnimeId, story.TopShow.Won.Times));
        Assert.Equal([2, 3], story.BusiestDay!.Anime.Select(a => a.AnimeId));
        Assert.Equal((7, 5, 6), (story.Take!.AnimeId, story.Movie!.AnimeId, story.TopSeries!.NamesakeId));
        Assert.Equal([1, 2, 3, 4, 5], story.TopFive);
        Assert.Equal(["Romance", "Drama"], story.GenreFavourites.SelectMany(g => g.Genres));
        Assert.Equal([2, 3, 4, 5, 6, 7, 9, 10], story.Anime.Where(a => a.IsAnswer && a.AnimeId != 1).Select(a => a.AnimeId).Order());
    }
}
