using System.Data;
using System.Data.Common;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;

namespace AnimeTracker.Api.Tests.Services.Tmdb;

// TmdbArtworkService.GetStoredPicturesAsync, the read behind a year's Wrapped
// (redesign-wrapped-data tasks.md 1.3, design.md D3, D8 and D9): many anime at once,
// their posters and backdrops in the orders the Wrapped picks from, and their
// never-fetched sets. Every test runs over a client that fails when it is called,
// since the read never asks TMDB for anything.
public class TmdbStoredPicturesTests
{
    private static DbContextOptions<AnimeTrackerDbContext> CreateOptions() =>
        new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

    private static FakeTmdbClient RefusingClient() => new()
    {
        BeforeAnswer = key => throw new InvalidOperationException($"TMDB was asked for {key}"),
    };

    private static async Task<Dictionary<int, StoredTmdbPictures>> ReadAsync(
        DbContextOptions<AnimeTrackerDbContext> options, int[] animeIds, string apiKey = "test-key", FakeCustomIdMappings? custom = null)
    {
        using var db = new AnimeTrackerDbContext(options);
        var client = RefusingClient();
        var pictures = await ArtworkService(db, client, apiKey, custom: custom).GetStoredPicturesAsync(animeIds);
        Assert.Empty(client.Calls);
        return pictures;
    }

    private static List<string> Files(IEnumerable<TmdbPictureDto> pictures) =>
        pictures.Select(p => p.Url[ImageBase.Length..]).ToList();

    // A stored backdrop of a width of its own. TmdbTestData's are all 2,000 wide.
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

    private static TmdbTvImageSet Show(int tvId, params TmdbTvImage[] images) =>
        new() { TvId = tvId, FetchedAt = DateTimeOffset.UtcNow, Images = [.. images] };

    private static TmdbMovieImageSet Film(int movieId, params TmdbMovieImage[] images) =>
        new() { MovieId = movieId, FetchedAt = DateTimeOffset.UtcNow, Images = [.. images] };

    // --- Posters (D8) ---

    [Fact]
    public async Task ASeasonsPostersComeBeforeAFilmsAndAFilmsBeforeTheShows()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 2, movieIds: [901, 900]);
            seed.TmdbTvImageSets.Add(TvSet(100, Fresh,
                Poster("/show-a.jpg", null, 0), Poster("/show-b.jpg", "ja", 1), Backdrop("/wide.jpg", null)));
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 2, Fresh,
                Poster("/season-c.jpg", null, 2), Poster("/season-a.jpg", "en", 0), Poster("/season-b.jpg", "ja", 1)));
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 1, Fresh, Poster("/another-season.jpg", "ja")));
            seed.TmdbMovieImageSets.Add(MovieSet(900, Fresh, Poster("/film-900.jpg", "ja")));
            seed.TmdbMovieImageSets.Add(MovieSet(901, Fresh, Poster("/film-901.jpg", "ja")));
        });

        var pictures = (await ReadAsync(options, [1]))[1];

        // TMDB's order inside each set, whatever the language, and the films in the mapping's order.
        Assert.Equal(
            ["/season-a.jpg", "/season-b.jpg", "/season-c.jpg", "/film-901.jpg", "/film-900.jpg", "/show-a.jpg", "/show-b.jpg"],
            Files(pictures.Posters));
        Assert.All(pictures.Posters, p => Assert.Equal(TmdbImageKind.Poster, p.Kind));
        Assert.Equal(new TmdbPictureDto($"{ImageBase}/season-a.jpg", TmdbImageKind.Poster, 2000, 3000), pictures.Posters[0]);
    }

    [Fact]
    public async Task APosterOfTheSeasonAndTheShowIsGivenOnceAmongTheSeasons()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1);
            seed.TmdbTvImageSets.Add(TvSet(100, Fresh, Poster("/both.jpg", "ja", 0), Poster("/show.jpg", "ja", 1)));
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 1, Fresh, Poster("/season.jpg", "ja", 0), Poster("/both.jpg", "ja", 1)));
        });

        Assert.Equal(["/season.jpg", "/both.jpg", "/show.jpg"], Files((await ReadAsync(options, [1]))[1].Posters));
    }

    [Fact]
    public async Task SeasonZeroGivesNoPosterOfItsOwn()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 0);
            seed.TmdbTvImageSets.Add(TvSet(100, Fresh, Poster("/show.jpg", "ja")));
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 0, Fresh, Poster("/specials.jpg", "ja")));
            AddAnime(seed, 2, tvId: 200, season: 0);
            seed.TmdbTvImageSets.Add(TvSet(200, Fresh));
        });

        var pictures = await ReadAsync(options, [1, 2]);

        Assert.Equal(["/show.jpg"], Files(pictures[1].Posters));
        Assert.Empty(pictures[2].NeverFetched); // nor is it waited for
    }

    // --- Backdrops (D9) ---

    [Fact]
    public async Task ABackdropWithoutTextComesBeforeABetterRatedOneWithIt()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100);
            seed.TmdbTvImageSets.Add(Show(100,
                OfShow(100, "/en.jpg", "en", 3840, 0),
                OfShow(100, "/ja.jpg", "ja", 3840, 1),
                OfShow(100, "/no-text.jpg", null, 3840, 2)));
        });

        Assert.Equal(["/no-text.jpg", "/ja.jpg", "/en.jpg"], Files((await ReadAsync(options, [1]))[1].Backdrops));
    }

    [Fact]
    public async Task AWideBackdropComesBeforeABetterRatedNarrowOne()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100);
            seed.TmdbTvImageSets.Add(Show(100,
                OfShow(100, "/1280.jpg", null, 1280, 0),
                OfShow(100, "/1799.jpg", null, 1799, 1),
                OfShow(100, "/1800.jpg", null, 1800, 2), // the narrowest that is wide enough
                OfShow(100, "/3840.jpg", null, 3840, 3),
                OfShow(100, "/ja-3840.jpg", "ja", 3840, 4)));
        });

        var backdrops = (await ReadAsync(options, [1]))[1].Backdrops;

        // Text outranks width: a narrow one without text is still before a wide one with it.
        Assert.Equal(["/1800.jpg", "/3840.jpg", "/1280.jpg", "/1799.jpg", "/ja-3840.jpg"], Files(backdrops));
        Assert.Equal([1800, 3840, 1280, 1799, 3840], backdrops.Select(b => b.Width));
    }

    [Fact]
    public async Task AFilmsBackdropsComeBeforeTheShowsAndTmdbsOrderHoldsInsideEach()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1, movieIds: [900]);
            seed.TmdbTvImageSets.Add(Show(100,
                OfShow(100, "/show-1.jpg", null, 3840, 1),
                OfShow(100, "/show-0.jpg", null, 1920, 0),
                OfShow(100, "/show-narrow.jpg", null, 1280, 2)));
            seed.TmdbMovieImageSets.Add(Film(900,
                OfFilm(900, "/film-9.jpg", null, 3840, 9),
                OfFilm(900, "/film-8.jpg", null, 1920, 8),
                OfFilm(900, "/film-narrow.jpg", null, 1280, 7),
                OfFilm(900, "/film-ja.jpg", "ja", 3840, 6)));
        });

        Assert.Equal(
            ["/film-8.jpg", "/film-9.jpg", "/show-0.jpg", "/show-1.jpg", "/film-narrow.jpg", "/show-narrow.jpg", "/film-ja.jpg"],
            Files((await ReadAsync(options, [1]))[1].Backdrops));
    }

    [Fact]
    public async Task ABackdropTwoFilmsShareIsGivenOnce()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, movieIds: [900, 901]);
            seed.TmdbMovieImageSets.Add(Film(900, OfFilm(900, "/both.jpg", null, 3840, 0)));
            seed.TmdbMovieImageSets.Add(Film(901, OfFilm(901, "/own.jpg", null, 3840, 0), OfFilm(901, "/both.jpg", null, 3840, 1)));
        });

        Assert.Equal(["/both.jpg", "/own.jpg"], Files((await ReadAsync(options, [1]))[1].Backdrops));
    }

    // --- Which show, and whose mapping ---

    [Fact]
    public async Task AnAnimeNamesItsShowOrElseItsFirstFilmAndWithoutATmdbIdIsAbsent()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1);
            AddAnime(seed, 2, tvId: 100, season: 2, movieIds: [900]);
            AddAnime(seed, 3, movieIds: [901, 900]);
            AddAnime(seed, 4, imdbIds: ["tt1"]);
            AddAnime(seed, 5, withMapping: false);
        });

        var pictures = await ReadAsync(options, [1, 2, 3, 4, 5]);

        Assert.Equal(["tv/100", "tv/100", "movie/901"], new[] { 1, 2, 3 }.Select(id => pictures[id].Show));
        Assert.Equal([1, 2, 3], pictures.Keys.Order());
    }

    [Fact]
    public async Task ACorrectedMappingGivesTheCorrectedShowsPictures()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1);    // corrected to another show
            AddAnime(seed, 2, withMapping: false);       // the source has no id for it
            AddAnime(seed, 3, tvId: 100, season: 1);    // as the source has it
            seed.TmdbTvImageSets.Add(TvSet(100, Fresh, Poster("/wrong.jpg", "ja"), Backdrop("/wrong-wide.jpg", null)));
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 1, Fresh, Poster("/wrong-season.jpg", "ja")));
            seed.TmdbTvImageSets.Add(TvSet(200, Fresh, Poster("/right.jpg", "ja"), Backdrop("/right-wide.jpg", null)));
            seed.TmdbSeasonImageSets.Add(SeasonSet(200, 2, Fresh, Poster("/right-season.jpg", "ja")));
        });
        var custom = new FakeCustomIdMappings(
            FakeCustomIdMappings.Override(1, tv: 200, season: 2), FakeCustomIdMappings.Fill(2, tv: 200, season: 3));

        var pictures = await ReadAsync(options, [1, 2, 3], custom: custom);

        Assert.Equal("tv/200", pictures[1].Show);
        Assert.Equal(["/right-season.jpg", "/right.jpg"], Files(pictures[1].Posters));
        Assert.Equal(["/right-wide.jpg"], Files(pictures[1].Backdrops));
        Assert.Equal(["/right.jpg"], Files(pictures[2].Posters));
        Assert.Equal([TmdbSetKey.Season(200, 3)], pictures[2].NeverFetched);
        Assert.Equal(["/wrong-season.jpg", "/wrong.jpg"], Files(pictures[3].Posters));
    }

    // --- Never fetched, and never asking ---

    [Fact]
    public async Task ASetStoredEmptyOrLongAgoIsNotNeverFetched()
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1, movieIds: [900]);
            seed.TmdbTvImageSets.Add(TvSet(100, Fresh)); // fetched, and TMDB had nothing
            seed.TmdbSeasonImageSets.Add(SeasonSet(100, 1, TimeSpan.FromDays(400), Poster("/old.jpg", "ja")));
            seed.TmdbMovieImageSets.Add(MovieSet(900, TimeSpan.FromDays(400)));
            AddAnime(seed, 2, tvId: 200, season: 3, movieIds: [901, 902]);
            seed.TmdbMovieImageSets.Add(MovieSet(901, Fresh));
        });

        var pictures = await ReadAsync(options, [1, 2]);

        Assert.Empty(pictures[1].NeverFetched);
        Assert.Equal(["/old.jpg"], Files(pictures[1].Posters)); // used, however old
        Assert.Equal([TmdbSetKey.Tv(200), TmdbSetKey.Season(200, 3), TmdbSetKey.Movie(902)], pictures[2].NeverFetched);
        Assert.Empty(pictures[2].Posters);
        Assert.Empty(pictures[2].Backdrops);
    }

    [Theory]
    [InlineData("test-key", true)]
    [InlineData("", false)]
    public async Task NoRequestLeavesWithOrWithoutAKeyAndWithoutOneNothingIsToFetch(string apiKey, bool reported)
    {
        var options = CreateOptions();
        await SeedAsync(options, seed =>
        {
            AddAnime(seed, 1, tvId: 100, season: 1);
            seed.TmdbTvImageSets.Add(TvSet(100, TimeSpan.FromDays(400), Poster("/stored.jpg", "ja"), Backdrop("/wide.jpg", null)));
        });

        var pictures = (await ReadAsync(options, [1], apiKey))[1]; // over a client that fails when called

        Assert.Equal(["/stored.jpg"], Files(pictures.Posters)); // what is stored outlives the key
        Assert.Equal(["/wide.jpg"], Files(pictures.Backdrops));
        Assert.Equal(reported ? [TmdbSetKey.Season(100, 1)] : [], pictures.NeverFetched);
    }

    // --- How many queries ---

    [Fact]
    public async Task FiveAnimeAndAHundredAndFiftyTakeTheSameFourQueries()
    {
        var five = await QueriesForAsync(5);
        var many = await QueriesForAsync(150);

        Assert.Equal(["AnimeIdMappings", "TmdbTvImageSets", "TmdbSeasonImageSets", "TmdbMovieImageSets"], five);
        Assert.Equal(five, many);
    }

    // The tables the read's queries select from, in order: one entry for each command the
    // app's own database provider would send, over a connection that is never opened. Every
    // answer is empty, so the ids come from the custom mapping: a show, a season and a film
    // of its own for each anime.
    private static async Task<List<string>> QueriesForAsync(int count)
    {
        var sent = new CommandRecorder();
        var options = new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseNpgsql("Host=never-opened")
            .AddInterceptors(sent, new ConnectionNeverOpened())
            .Options;
        var ids = Enumerable.Range(1, count).ToArray();
        var custom = new FakeCustomIdMappings(
            [.. ids.Select(id => FakeCustomIdMappings.Fill(id, tv: 1000 + id, season: 1, movies: [5000 + id]))]);

        var pictures = await ReadAsync(options, ids, custom: custom);

        Assert.Equal(3 * count, pictures.Values.Sum(p => p.NeverFetched.Count)); // every set was looked for
        return sent.Tables;
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Tables { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Tables.Add(command.CommandText.Split("FROM \"")[1].Split('"')[0]);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader()));
        }
    }

    private sealed class ConnectionNeverOpened : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }
}
