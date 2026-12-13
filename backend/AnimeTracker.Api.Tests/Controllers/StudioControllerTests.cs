using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Tests.Services.Airing;
using AnimeTracker.Api.Tests.Services.Search;
using AnimeTracker.Api.Tests.Services.Studios;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Controllers;

// StudioController (studio-links "A studio link opens the studio's AniList page",
// add-genre-and-studio-stats task 2.6): a plain GET answers with a 302 to the studio's
// own page when its id is known and to AniList's studio search otherwise, so a studio
// link is never broken.
public class StudioControllerTests
{
    private static Task<(StudioController Controller, ScriptedAniListClient AniList, AnimeTrackerDbContext Db)> CreateAsync(
        params (string Name, int? Id)[] stored) =>
        CreateAsync(new ScriptedMalStudioClient(), stored);

    private static async Task<(StudioController Controller, ScriptedAniListClient AniList, AnimeTrackerDbContext Db)> CreateAsync(
        ScriptedMalStudioClient mal, params (string Name, int? Id)[] stored)
    {
        var db = AiringRefreshTestKit.CreateDb();
        foreach (var (name, id) in stored)
            db.StudioLinks.Add(new StudioLink { Name = name, AniListStudioId = id });
        await db.SaveChangesAsync();

        var aniList = new ScriptedAniListClient();
        var resolver = new StudioLinkResolver(db, aniList, new StudioLinkStore(db), NullLogger<StudioLinkResolver>.Instance);
        var pages = new StudioPageService(db, new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db));
        var malResolver = new MalStudioLinkResolver(db, mal, new FakeAnimeSearchIndex(), NullLogger<MalStudioLinkResolver>.Instance);
        var controller = new StudioController(resolver, pages, malResolver)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        return (controller, aniList, db);
    }

    [Fact]
    public async Task AKnownStudioRedirectsToItsOwnPage()
    {
        var (controller, aniList, db) = await CreateAsync(("MAPPA", 569));
        using var _ = db;

        var result = Assert.IsType<RedirectResult>(await controller.Open("MAPPA", CancellationToken.None));

        Assert.Equal("https://anilist.co/studio/569", result.Url);
        Assert.False(result.Permanent); // a 302: what the link leads to changes as the app learns
        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task AnUnmatchedStudioRedirectsToTheSearchWithTheNameEncoded()
    {
        var (controller, aniList, db) = await CreateAsync(("Kyoto Animation & Co", null));
        using var _ = db;

        var result = Assert.IsType<RedirectResult>(await controller.Open("Kyoto Animation & Co", CancellationToken.None));

        Assert.Equal("https://anilist.co/search/studios?search=Kyoto%20Animation%20%26%20Co", result.Url);
        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task AStudioNobodyCreditsRedirectsToTheSearchWithAnAccentedNameEncoded()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;

        var result = Assert.IsType<RedirectResult>(await controller.Open("Diomedéa", CancellationToken.None));

        Assert.Equal("https://anilist.co/search/studios?search=Diomed%C3%A9a", result.Url);
        Assert.Empty(aniList.StudioReads); // no stored anime credits it, so there is nothing to ask about
    }

    [Fact]
    public async Task AnUnknownStudioIsFoundAndSentToItsPage()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 10, Title = "Anime 10", Studios = ["MAPPA"] });
        await db.SaveChangesAsync();
        aniList.Add(10).Studios = [new AniListStudio(569, "MAPPA")];

        var result = Assert.IsType<RedirectResult>(await controller.Open("MAPPA", CancellationToken.None));

        Assert.Equal("https://anilist.co/studio/569", result.Url);
        Assert.Single(aniList.StudioReads);
    }

    [Fact]
    public async Task TheRedirectIsNeverCached()
    {
        var (controller, _, db) = await CreateAsync(("MAPPA", 569));
        using var _ = db;

        await controller.Open("MAPPA", CancellationToken.None);

        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankNameIsABadRequest(string? name)
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.Open(name, CancellationToken.None));

        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task ANameOverTwoHundredCharactersIsABadRequest()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.Open(new string('x', 201), CancellationToken.None));
        Assert.IsType<RedirectResult>(await controller.Open(new string('x', 200), CancellationToken.None));

        Assert.Empty(aniList.StudioReads);
    }

    // --- GET api/studios/page (add-studio-pages task 2.3, design.md D3) ---

    // What the browser receives: the body as ASP.NET Core writes it, with its web defaults and
    // Program.cs's enum converter.
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static JsonElement Wire(IActionResult result) =>
        JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value, WireJson)).RootElement.Clone();

    [Fact]
    public async Task ThePageCarriesEveryFieldByItsJsonName()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;
        var mine = new AnimeMetadata
        {
            Id = 40748, Title = "Jujutsu Kaisen", EnglishTitle = "Jujutsu Kaisen EN", PictureUrl = "https://img.test/40748.jpg",
            MediaType = "tv", AiringStatus = "finished_airing", AiredFrom = new DateOnly(2020, 10, 3), MalTotalEpisodes = 24,
            TotalEpisodes = 24, MalScore = 8.56, PopularityRank = 21, Rating = "r", Studios = ["MAPPA", "Studio B"],
            AverageEpisodeDurationSeconds = 1440,
        };
        var notMine = new AnimeMetadata { Id = 1, Title = "Rx One", Rating = "rx", Studios = ["MAPPA"] };
        db.AnimeMetadata.AddRange(mine, notMine);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 40748, Anime = mine, Status = WatchStatus.Completed, MyScore = 9, EpisodesWatched = 24, RewatchCount = 1,
        });
        await db.SaveChangesAsync();

        var page = Wire(await controller.Page("MAPPA", CancellationToken.None));

        Assert.Equal("MAPPA", page.GetProperty("name").GetString());
        var anime = page.GetProperty("anime").EnumerateArray().ToDictionary(a => a.GetProperty("animeId").GetInt32());
        var item = anime[40748];
        Assert.Equal("Jujutsu Kaisen", item.GetProperty("title").GetString());
        Assert.Equal("Jujutsu Kaisen EN", item.GetProperty("englishTitle").GetString());
        Assert.Equal("https://img.test/40748.jpg", item.GetProperty("pictureUrl").GetString());
        Assert.Equal("tv", item.GetProperty("mediaType").GetString());
        Assert.Equal("finished_airing", item.GetProperty("airingStatus").GetString());
        Assert.Equal("2020-10-03", item.GetProperty("airedFrom").GetString());
        Assert.Equal(24, item.GetProperty("totalEpisodes").GetInt32());
        Assert.Equal(8.56, item.GetProperty("malScore").GetDouble());
        Assert.Equal(21, item.GetProperty("popularityRank").GetInt32());
        Assert.False(item.GetProperty("isHentai").GetBoolean());
        Assert.Equal(["MAPPA", "Studio B"], item.GetProperty("studios").EnumerateArray().Select(x => x.GetString()));
        var entry = item.GetProperty("entry");
        Assert.Equal("Completed", entry.GetProperty("status").GetString());
        Assert.Equal(9, entry.GetProperty("myScore").GetInt32());
        Assert.Equal(24, entry.GetProperty("episodesWatched").GetInt32());
        Assert.Equal(1, entry.GetProperty("rewatchCount").GetInt32());
        Assert.Equal(1, entry.GetProperty("myRank").GetInt32());
        Assert.True(anime[1].GetProperty("isHentai").GetBoolean());
        Assert.Equal(JsonValueKind.Null, anime[1].GetProperty("entry").ValueKind);

        var figures = page.GetProperty("mine");
        Assert.Equal(1, figures.GetProperty("watchedCount").GetInt32());
        Assert.Equal(1, figures.GetProperty("scoredCount").GetInt32());
        Assert.Equal(9.0, figures.GetProperty("meanScore").GetDouble());
        Assert.Equal(8.56, figures.GetProperty("malMean").GetDouble());
        Assert.True(figures.GetProperty("malMeanSettled").GetBoolean());
        Assert.Equal(1, figures.GetProperty("countRank").GetInt32());
        Assert.Equal(1, figures.GetProperty("scoreRank").GetInt32());
        Assert.Equal(9.0, figures.GetProperty("weightedScore").GetDouble());
        Assert.Equal(2, figures.GetProperty("studioCount").GetInt32());
        Assert.Equal(2, figures.GetProperty("ratedStudioCount").GetInt32());
        Assert.Equal(48 * 1440, figures.GetProperty("watchedSeconds").GetInt64());
        Assert.Equal(1, figures.GetProperty("timeRank").GetInt32());
        Assert.Equal(2, figures.GetProperty("timedStudioCount").GetInt32());

        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task TheRankingCarriesEveryFieldByItsJsonName()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;
        var anime = new AnimeMetadata
        {
            Id = 40748, Title = "Jujutsu Kaisen", EnglishTitle = "Jujutsu Kaisen EN", PictureUrl = "https://img.test/40748.jpg",
            MediaType = "tv", MalTotalEpisodes = 24, TotalEpisodes = 24, Studios = ["MAPPA"], AverageEpisodeDurationSeconds = 1440,
        };
        var other = new AnimeMetadata { Id = 2, Title = "Other", Studios = ["Bones"], AverageEpisodeDurationSeconds = 1440 };
        db.AnimeMetadata.AddRange(anime, other);
        db.UserAnimeEntries.AddRange(
            new UserAnimeEntry { AnimeId = 40748, Anime = anime, Status = WatchStatus.Completed, MyScore = 9, EpisodesWatched = 24 },
            new UserAnimeEntry { AnimeId = 2, Anime = other, Status = WatchStatus.Watching, EpisodesWatched = 0 });
        await db.SaveChangesAsync();

        var studios = Wire(await controller.Ranking(CancellationToken.None)).GetProperty("studios").EnumerateArray().ToList();

        Assert.Equal(["MAPPA", "Bones"], studios.Select(s => s.GetProperty("name").GetString()));
        var mappa = studios[0];
        Assert.Equal(1, mappa.GetProperty("animeCount").GetInt32());
        Assert.Equal(1, mappa.GetProperty("scoredCount").GetInt32());
        Assert.Equal(JsonValueKind.Number, mappa.GetProperty("weightedScore").ValueKind);
        Assert.Equal(1, mappa.GetProperty("countRank").GetInt32());
        Assert.Equal(1, mappa.GetProperty("scoreRank").GetInt32());
        Assert.Equal(24 * 1440, mappa.GetProperty("watchedSeconds").GetInt64());
        Assert.Equal(1, mappa.GetProperty("timeRank").GetInt32());
        var poster = Assert.Single(mappa.GetProperty("posters").EnumerateArray());
        Assert.Equal(40748, poster.GetProperty("animeId").GetInt32());
        Assert.Equal("https://img.test/40748.jpg", poster.GetProperty("pictureUrl").GetString());
        var bones = studios[1];
        Assert.Equal(JsonValueKind.Null, bones.GetProperty("scoreRank").ValueKind);
        Assert.Equal(JsonValueKind.Null, bones.GetProperty("weightedScore").ValueKind);
        Assert.Equal(0, bones.GetProperty("watchedSeconds").GetInt64());
        Assert.Equal(JsonValueKind.Null, bones.GetProperty("timeRank").ValueKind);

        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task APageOfAStudioNothingCreditsIsAnEmptyListNotAnError()
    {
        var (controller, aniList, db) = await CreateAsync();
        using var _ = db;

        var page = Wire(await controller.Page("Production +h. / Sub", CancellationToken.None));

        Assert.Equal("Production +h. / Sub", page.GetProperty("name").GetString());
        Assert.Empty(page.GetProperty("anime").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("mine").GetProperty("countRank").ValueKind);
        Assert.Empty(aniList.StudioReads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task APageWithABlankNameIsABadRequest(string? name)
    {
        var (controller, _, db) = await CreateAsync();
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.Page(name, CancellationToken.None));
    }

    [Fact]
    public async Task APageNameOverTwoHundredCharactersIsABadRequest()
    {
        var (controller, _, db) = await CreateAsync();
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.Page(new string('x', 201), CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.Page(new string('x', 200), CancellationToken.None));
    }

    // --- GET api/studios/open-mal (add-studio-pages task 2.6, design.md D11) ---

    [Fact]
    public async Task AKeptMyAnimeListIdRedirectsToTheStudiosPageWithNoRequest()
    {
        var mal = new ScriptedMalStudioClient();
        var (controller, aniList, db) = await CreateAsync(mal);
        using var _ = db;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 10, Title = "Anime 10", Studios = ["MAPPA"], MalStudioIds = [569] });
        await db.SaveChangesAsync();

        var result = Assert.IsType<RedirectResult>(await controller.OpenMal("MAPPA", CancellationToken.None));

        Assert.Equal("https://myanimelist.net/anime/producer/569", result.Url);
        Assert.False(result.Permanent);
        Assert.Empty(mal.Calls);
        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task AStudioNothingStoredCreditsRedirectsToTheListOfStudios()
    {
        var mal = new ScriptedMalStudioClient();
        var (controller, _, db) = await CreateAsync(mal);
        using var _ = db;

        var result = Assert.IsType<RedirectResult>(await controller.OpenMal("Diomedéa", CancellationToken.None));

        Assert.Equal("https://myanimelist.net/anime/producer", result.Url);
        Assert.Empty(mal.Calls);
    }

    [Fact]
    public async Task AFirstClickAsksOnceAndTheSecondMakesNoRequest()
    {
        var mal = new ScriptedMalStudioClient();
        mal.Answer(10, (569, "MAPPA"));
        var (controller, aniList, db) = await CreateAsync(mal);
        using var _ = db;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 10, Title = "Anime 10", Studios = ["MAPPA"] });
        await db.SaveChangesAsync();

        var first = Assert.IsType<RedirectResult>(await controller.OpenMal("MAPPA", CancellationToken.None));
        var second = Assert.IsType<RedirectResult>(await controller.OpenMal("MAPPA", CancellationToken.None));

        Assert.Equal("https://myanimelist.net/anime/producer/569", first.Url);
        Assert.Equal("https://myanimelist.net/anime/producer/569", second.Url);
        Assert.Equal([10], mal.Calls);
        Assert.Empty(aniList.StudioReads);
    }

    [Fact]
    public async Task AFailedReadRedirectsToTheListOfStudios()
    {
        var mal = new ScriptedMalStudioClient { Failure = new HttpRequestException("down") };
        var (controller, _, db) = await CreateAsync(mal);
        using var _ = db;
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 10, Title = "Anime 10", Studios = ["MAPPA"] });
        await db.SaveChangesAsync();

        var result = Assert.IsType<RedirectResult>(await controller.OpenMal("MAPPA", CancellationToken.None));

        Assert.Equal("https://myanimelist.net/anime/producer", result.Url);
        Assert.Equal([10], mal.Calls);
    }

    [Fact]
    public async Task TheMyAnimeListRedirectIsNeverCached()
    {
        var (controller, _, db) = await CreateAsync();
        using var _ = db;

        await controller.OpenMal("MAPPA", CancellationToken.None);

        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AMyAnimeListLinkWithABlankNameIsABadRequest(string? name)
    {
        var mal = new ScriptedMalStudioClient();
        var (controller, _, db) = await CreateAsync(mal);
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.OpenMal(name, CancellationToken.None));
        Assert.Empty(mal.Calls);
    }

    [Fact]
    public async Task AMyAnimeListLinkNameOverTwoHundredCharactersIsABadRequest()
    {
        var mal = new ScriptedMalStudioClient();
        var (controller, _, db) = await CreateAsync(mal);
        using var _ = db;

        Assert.IsType<BadRequestObjectResult>(await controller.OpenMal(new string('x', 201), CancellationToken.None));
        Assert.IsType<RedirectResult>(await controller.OpenMal(new string('x', 200), CancellationToken.None));
        Assert.Empty(mal.Calls);
    }
}
