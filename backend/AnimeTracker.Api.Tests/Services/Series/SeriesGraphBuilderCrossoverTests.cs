using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesEntity = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.Series;

// Songs and PVs never glue two franchises together
// (fix-series-links-followed-breaks-and-settings-dot design.md D7, task 7.1).
// The fixture is the real Nisekoi/Monogatari case: the Nisekoimonogatari PV is
// linked by `other` to Nisekoi and to Bakemonogatari, from both sides, and
// nothing else joins the two franchises.
public class SeriesGraphBuilderCrossoverTests
{
    private const int Bakemonogatari = 5081;
    private const int Nisemonogatari = 11597;
    private const int Nisekoi = 18897;
    private const int Nisekoi2 = 27787;
    private const int NisekoiOva = 21181;
    private const int NisekoiOva2 = 28891;
    private const int Nisekoimonogatari = 30514;

    private static readonly int[] NisekoiIds = [Nisekoi, Nisekoi2, NisekoiOva, NisekoiOva2];
    private static readonly int[] MonogatariIds = [Bakemonogatari, Nisemonogatari];

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, string mediaType, int year) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = mediaType,
        AiredFrom = new DateOnly(year, 1, 1),
    };

    private static void Relate(AnimeMetadata from, AnimeMetadata to, string relationType) =>
        from.RelatedAnime.Add(new AnimeRelatedAnime
        {
            AnimeId = from.Id,
            RelatedAnimeId = to.Id,
            RelationType = relationType,
            Title = to.Title,
            MediaType = to.MediaType,
        });

    private static void RelateBothWays(AnimeMetadata a, AnimeMetadata b, string aToB, string bToA)
    {
        Relate(a, b, aToB);
        Relate(b, a, bToA);
    }

    private static SeriesGraphBuilder CreateBuilder(AnimeTrackerDbContext db, IMetadataRefreshService? refreshService = null) =>
        new(db, refreshService ?? new NotFoundRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance);

    /// <summary>Two Monogatari seasons, Nisekoi's two seasons and two OVAs, and
    /// the crossover PV. <paramref name="withNisemonogatari"/> false leaves the
    /// second Monogatari season uncached, so a build from Bakemonogatari with no
    /// fetch budget is partial.</summary>
    private static void SeedNisekoiAndMonogatari(AnimeTrackerDbContext db, bool withNisemonogatari = true)
    {
        var bakemonogatari = Anime(Bakemonogatari, "tv", 2009);
        var nisemonogatari = Anime(Nisemonogatari, "tv", 2012);
        var nisekoi = Anime(Nisekoi, "tv", 2014);
        var nisekoi2 = Anime(Nisekoi2, "tv", 2015);
        var nisekoiOva = Anime(NisekoiOva, "ova", 2013);
        var nisekoiOva2 = Anime(NisekoiOva2, "ova", 2015);
        var pv = Anime(Nisekoimonogatari, "pv", 2014);

        RelateBothWays(bakemonogatari, nisemonogatari, "sequel", "prequel");
        RelateBothWays(nisekoi, nisekoi2, "sequel", "prequel");
        RelateBothWays(nisekoi, nisekoiOva, "side_story", "parent_story");
        RelateBothWays(nisekoi2, nisekoiOva2, "side_story", "parent_story");
        RelateBothWays(pv, nisekoi, "other", "other");
        RelateBothWays(pv, bakemonogatari, "other", "other");

        db.AnimeMetadata.AddRange(bakemonogatari, nisekoi, nisekoi2, nisekoiOva, nisekoiOva2, pv);
        if (withNisemonogatari)
            db.AnimeMetadata.Add(nisemonogatari);
    }

    private static async Task<List<int>> BuildAndReadMemberIdsAsync(AnimeTrackerDbContext db, int seedAnimeId)
    {
        var series = await CreateBuilder(db).BuildAsync(seedAnimeId, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);
        Assert.NotNull(series);
        return await db.SeriesMembers.AsNoTracking()
            .Where(m => m.SeriesId == series!.Id)
            .Select(m => m.AnimeId)
            .OrderBy(id => id)
            .ToListAsync();
    }

    [Fact]
    public async Task ABuildFromBakemonogatariHoldsNoNisekoiEntryAndNotThePv()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db);
        await db.SaveChangesAsync();

        var memberIds = await BuildAndReadMemberIdsAsync(db, Bakemonogatari);

        Assert.Equal(MonogatariIds.Order(), memberIds);
    }

    [Fact]
    public async Task ABuildFromNisekoiHoldsNoMonogatariEntry()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db);
        await db.SaveChangesAsync();

        var memberIds = await BuildAndReadMemberIdsAsync(db, Nisekoi);

        Assert.Equal(NisekoiIds.Order(), memberIds);
    }

    [Fact]
    public async Task ABuildFromTheCrossoverPvStoresNoSeries()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db);
        await db.SaveChangesAsync();

        var result = await CreateBuilder(db).BuildWithResultAsync(
            Nisekoimonogatari, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        Assert.Null(result.Series);
        Assert.True(result.SeedIsCrossover);
        Assert.False(result.TraversalIncomplete);
        Assert.Empty(await db.Series.ToListAsync());
        Assert.Empty(await db.SeriesMembers.ToListAsync());
    }

    // A series stored under the old rules holds the PV (and Nisekoi) as story
    // members. The PV's own build takes its row out and leaves the series to
    // re-derive, so its detail page stops pointing there.
    [Fact]
    public async Task ABuildFromTheCrossoverPvTakesItOutOfASeriesStoredBefore()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db);
        var builtAt = DateTimeOffset.UtcNow.AddDays(-1);
        db.Series.Add(new SeriesEntity { Id = Bakemonogatari, BuiltAt = builtAt, SelectedTitle = "Monogatari" });
        var order = 0;
        foreach (var animeId in MonogatariIds.Concat(NisekoiIds).Append(Nisekoimonogatari))
        {
            db.SeriesMembers.Add(new SeriesMember
            {
                SeriesId = Bakemonogatari, AnimeId = animeId, IsMainLine = order < 2, Order = order++, IsPrimary = true,
                MembershipKind = nameof(MembershipKind.Core),
            });
        }
        await db.SaveChangesAsync();

        var result = await CreateBuilder(db).BuildWithResultAsync(
            Nisekoimonogatari, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        Assert.True(result.SeedIsCrossover);
        var stored = await db.Series.AsNoTracking().SingleAsync();
        Assert.Equal(Bakemonogatari, stored.Id);
        Assert.Equal("Monogatari", stored.SelectedTitle);
        Assert.Equal(DateTimeOffset.MinValue, stored.BuiltAt);
        Assert.False(await db.SeriesMembers.AnyAsync(m => m.AnimeId == Nisekoimonogatari));
        Assert.Equal(6, await db.SeriesMembers.CountAsync(m => m.SeriesId == Bakemonogatari));
    }

    // A song tied to the first and second season of one franchise is no
    // crossover: the two seasons are joined by a path that avoids it.
    [Fact]
    public async Task ASongSharedByTwoSeasonsOfOneFranchiseStaysAMember()
    {
        using var db = CreateDb();
        var season1 = Anime(1, "tv", 2020);
        var season2 = Anime(2, "tv", 2021);
        var song = Anime(3, "music", 2020);
        RelateBothWays(season1, season2, "sequel", "prequel");
        RelateBothWays(song, season1, "other", "other");
        RelateBothWays(song, season2, "other", "other");
        db.AnimeMetadata.AddRange(season1, season2, song);
        await db.SaveChangesAsync();

        Assert.Equal([1, 2, 3], await BuildAndReadMemberIdsAsync(db, season1.Id));
        Assert.Equal([1, 2, 3], await BuildAndReadMemberIdsAsync(db, song.Id));
    }

    // With Nisemonogatari uncached and no fetch budget, the build is partial:
    // the PV is kept, since a season not yet reached can't make a franchise's
    // own song look like a crossover. It still carries the build nowhere.
    [Fact]
    public async Task APartialTraversalKeepsACompanionWhoseFarEndWasNotReached()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db, withNisemonogatari: false);
        await db.SaveChangesAsync();

        var series = await CreateBuilder(db).BuildAsync(Bakemonogatari, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        Assert.NotNull(series);
        Assert.True(series!.IsPartial);
        var memberIds = await db.SeriesMembers.AsNoTracking().Where(m => m.SeriesId == series.Id).Select(m => m.AnimeId).ToListAsync();
        Assert.Equal([Bakemonogatari, Nisekoimonogatari], memberIds.Order());
    }

    // A crossover is no version neighbour either, even when a member names it
    // with a version relation.
    [Fact]
    public async Task ACrossoverIsNotFoldedBackInAsAVersionNeighbour()
    {
        using var db = CreateDb();
        SeedNisekoiAndMonogatari(db);
        await db.SaveChangesAsync();
        db.AnimeRelatedAnime.Add(new AnimeRelatedAnime
        {
            AnimeId = Bakemonogatari, RelatedAnimeId = Nisekoimonogatari, RelationType = "alternative_setting", Title = "PV",
        });
        await db.SaveChangesAsync();

        var memberIds = await BuildAndReadMemberIdsAsync(db, Bakemonogatari);

        Assert.Equal(MonogatariIds.Order(), memberIds);
    }

    private sealed class NotFoundRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new AnimeMetadataNotFoundException(animeId);
    }
}
