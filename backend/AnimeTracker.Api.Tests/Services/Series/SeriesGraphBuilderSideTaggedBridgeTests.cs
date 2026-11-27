using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Series;

// A side-tagged entry the sequel chain places between two main-line entries is
// main line (fix-series-links-followed-breaks-and-settings-dot design.md D8,
// task 8.1). The fixture is the Monogatari chain as MAL stores it: four
// main-line entries declare `side_story` to Koyomimonogatari (an `ona`), while
// Owarimonogatari --sequel--> Koyomimonogatari --sequel--> Owarimonogatari 2nd
// Season, and a recap names Koyomimonogatari as its full story.
public class SeriesGraphBuilderSideTaggedBridgeTests
{
    private const int Bakemonogatari = 5081;
    private const int Nisemonogatari = 11597;
    private const int NekomonogatariKuro = 15689;
    private const int SecondSeason = 17074;
    private const int Tsukimonogatari = 28025;
    private const int Owarimonogatari = 31181;
    private const int Koyomimonogatari = 32268;
    private const int Owarimonogatari2 = 35247;
    private const int Owarimonogatari2Recaps = 36796;
    private const int ZokuOwarimonogatari = 36999;

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, string mediaType, int year, int month = 1) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = mediaType,
        AiredFrom = new DateOnly(year, month, 1),
    };

    private static void Relate(AnimeMetadata from, AnimeMetadata to, string relationType) =>
        from.RelatedAnime.Add(new AnimeRelatedAnime
        {
            AnimeId = from.Id,
            RelatedAnimeId = to.Id,
            RelationType = relationType,
            Title = to.Title,
        });

    private static void Chain(params AnimeMetadata[] inOrder)
    {
        for (var i = 0; i + 1 < inOrder.Length; i++)
        {
            Relate(inOrder[i], inOrder[i + 1], "sequel");
            Relate(inOrder[i + 1], inOrder[i], "prequel");
        }
    }

    private static SeriesGraphBuilder CreateBuilder(AnimeTrackerDbContext db) =>
        new(db, new NotFoundRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance);

    private static async Task<Dictionary<int, SeriesMember>> BuildAsync(AnimeTrackerDbContext db, int seedAnimeId)
    {
        var series = await CreateBuilder(db).BuildAsync(seedAnimeId, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);
        Assert.NotNull(series);
        return await db.SeriesMembers.AsNoTracking()
            .Where(m => m.SeriesId == series!.Id)
            .ToDictionaryAsync(m => m.AnimeId);
    }

    private static List<int> MainLineInOrder(Dictionary<int, SeriesMember> members) =>
        members.Values.Where(m => m.IsMainLine).OrderBy(m => m.Order).ThenBy(m => m.AnimeId).Select(m => m.AnimeId).ToList();

    [Fact]
    public async Task KoyomimonogatariIsMainLineBetweenOwarimonogatariAndItsSecondSeason()
    {
        using var db = CreateDb();
        var bake = Anime(Bakemonogatari, "tv", 2009);
        var nise = Anime(Nisemonogatari, "tv", 2012);
        var nekoKuro = Anime(NekomonogatariKuro, "tv_special", 2012, 12);
        var second = Anime(SecondSeason, "tv", 2013);
        var tsuki = Anime(Tsukimonogatari, "tv_special", 2014);
        var owari = Anime(Owarimonogatari, "tv", 2015);
        var koyomi = Anime(Koyomimonogatari, "ona", 2016);
        var owari2 = Anime(Owarimonogatari2, "tv_special", 2017);
        var zoku = Anime(ZokuOwarimonogatari, "movie", 2018);
        var recaps = Anime(Owarimonogatari2Recaps, "tv_special", 2017);

        Chain(bake, nise, nekoKuro, second, tsuki, owari, koyomi, owari2, zoku);
        foreach (var parent in new[] { bake, nise, nekoKuro, second })
        {
            Relate(parent, koyomi, "side_story");
            Relate(koyomi, parent, "parent_story");
        }
        Relate(koyomi, tsuki, "parent_story");
        Relate(recaps, koyomi, "full_story"); // the recap is the recap, not Koyomimonogatari

        db.AnimeMetadata.AddRange(bake, nise, nekoKuro, second, tsuki, owari, koyomi, owari2, zoku, recaps);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, Bakemonogatari);

        Assert.Equal(
            [Bakemonogatari, Nisemonogatari, NekomonogatariKuro, SecondSeason, Tsukimonogatari, Owarimonogatari,
                Koyomimonogatari, Owarimonogatari2, ZokuOwarimonogatari],
            MainLineInOrder(members));
        Assert.False(members[Owarimonogatari2Recaps].IsMainLine);
    }

    [Fact]
    public async Task ASideTaggedEntryAtTheEndOfTheChainStaysAnExtra()
    {
        using var db = CreateDb();
        var season1 = Anime(1, "tv", 2018);
        var season2 = Anime(2, "tv", 2019);
        var tail = Anime(3, "ona", 2020);
        Chain(season1, season2, tail);
        Relate(season1, tail, "side_story");

        db.AnimeMetadata.AddRange(season1, season2, tail);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, season1.Id);

        Assert.Equal([1, 2], MainLineInOrder(members));
        Assert.False(members[3].IsMainLine);
    }

    [Fact]
    public async Task ASideTaggedEntryAtTheStartOfTheChainStaysAnExtra()
    {
        using var db = CreateDb();
        var head = Anime(1, "ona", 2017);
        var season1 = Anime(2, "tv", 2018);
        var season2 = Anime(3, "tv", 2019);
        Chain(head, season1, season2);
        Relate(head, season2, "parent_story");

        db.AnimeMetadata.AddRange(head, season1, season2);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, season1.Id);

        Assert.Equal([2, 3], MainLineInOrder(members));
        Assert.False(members[1].IsMainLine);
    }

    [Fact]
    public async Task ASpecialBetweenTwoSeasonsIsStillAnExtra()
    {
        using var db = CreateDb();
        var season1 = Anime(1, "tv", 2018);
        var special = Anime(2, "special", 2019);
        var season2 = Anime(3, "tv", 2020);
        Chain(season1, special, season2);
        Relate(season1, special, "side_story");

        db.AnimeMetadata.AddRange(season1, special, season2);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, season1.Id);

        Assert.Equal([1, 3], MainLineInOrder(members));
        Assert.False(members[2].IsMainLine);
    }

    [Fact]
    public async Task ARecapBetweenTwoSeasonsIsStillAnExtra()
    {
        using var db = CreateDb();
        var season1 = Anime(1, "tv", 2018);
        var recap = Anime(2, "tv_special", 2019);
        var season2 = Anime(3, "tv", 2020);
        Chain(season1, recap, season2);
        Relate(season1, recap, "side_story");
        Relate(season1, recap, "summary"); // recap is a summary of season1

        db.AnimeMetadata.AddRange(season1, recap, season2);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, season1.Id);

        Assert.Equal([1, 3], MainLineInOrder(members));
        Assert.False(members[2].IsMainLine);
    }

    // P must be eligible in its own right: two side-tagged entries in a row
    // between two seasons are not walked through.
    [Fact]
    public async Task TwoSideTaggedEntriesInARowAreNotWalkedThrough()
    {
        using var db = CreateDb();
        var season1 = Anime(1, "tv", 2018);
        var sideA = Anime(2, "ona", 2019);
        var sideB = Anime(3, "ona", 2019, 6);
        var season2 = Anime(4, "tv", 2020);
        Chain(season1, sideA, sideB, season2);
        Relate(season1, sideA, "side_story");
        Relate(season1, sideB, "side_story");

        db.AnimeMetadata.AddRange(season1, sideA, sideB, season2);
        await db.SaveChangesAsync();

        var members = await BuildAsync(db, season1.Id);

        Assert.Equal([1, 4], MainLineInOrder(members));
    }

    private sealed class NotFoundRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new AnimeMetadataNotFoundException(animeId);
    }
}
