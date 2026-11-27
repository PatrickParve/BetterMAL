using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesEntity = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.Series;

// A Core membership takes primary away from a fold elsewhere
// (fix-series-links-followed-breaks-and-settings-dot design.md D1, task 2.2),
// replayed on the Ranma history seen in the real database: the 1989 series
// (210) was built while the three 2024 seasons were lean rows, folded them in
// as primary extras, and a later build of the 2024 series never took that
// claim back.
public class SeriesGraphBuilderFoldDemotionTests
{
    private const int Ranma1989 = 210;
    private const int Ranma1989Sequel = 1007;
    private const int Ranma2024 = 59145;
    private const int Ranma2024Season2 = 60564;
    private const int Ranma2024Season3 = 63801;
    private const int LoneAlternative = 777;

    private static readonly int[] Ranma2024Seasons = [Ranma2024, Ranma2024Season2, Ranma2024Season3];

    // The re-root path opens the builder's one explicit transaction, which
    // InMemory rejects unless told to ignore it (as SeriesGraphBuilderReRootTests does).
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static AnimeMetadata Anime(int id, int year, string mediaType = "tv") => new()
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
        });

    private static SeriesGraphBuilder CreateBuilder(AnimeTrackerDbContext db) =>
        new(db, new NoOpRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance);

    private static SeriesMember Member(int seriesId, int animeId, bool isMainLine, int order,
        MembershipKind kind = MembershipKind.Core, bool isPrimary = true, string? group = null) => new()
    {
        SeriesId = seriesId,
        AnimeId = animeId,
        IsMainLine = isMainLine,
        Order = order,
        RelationGroup = group,
        IsPrimary = isPrimary,
        MembershipKind = kind.ToString(),
    };

    // Every row fully fetched, as they were by the time the 2024 series was
    // built: 1989 and its sequel, the three 2024 seasons chained by
    // sequel/prequel, the alternative_version links between 1989 and 2024,
    // and a lone 1989 alternative with no story of its own.
    private static void SeedRanma(AnimeTrackerDbContext db)
    {
        var ranma1989 = Anime(Ranma1989, 1989);
        var ranma1989Sequel = Anime(Ranma1989Sequel, 1990);
        var ranma2024 = Anime(Ranma2024, 2024);
        var ranma2024Season2 = Anime(Ranma2024Season2, 2025);
        var ranma2024Season3 = Anime(Ranma2024Season3, 2026);
        var loneAlternative = Anime(LoneAlternative, 1991, "movie");

        Relate(ranma1989, ranma1989Sequel, "sequel");
        Relate(ranma1989Sequel, ranma1989, "prequel");
        Relate(ranma1989, ranma2024, "alternative_version");
        Relate(ranma1989, loneAlternative, "alternative_version");
        Relate(loneAlternative, ranma1989, "alternative_version");
        Relate(ranma2024, ranma1989, "alternative_version");
        Relate(ranma2024, ranma2024Season2, "sequel");
        Relate(ranma2024Season2, ranma2024, "prequel");
        Relate(ranma2024Season2, ranma2024Season3, "sequel");
        Relate(ranma2024Season3, ranma2024Season2, "prequel");
        db.AnimeMetadata.AddRange(ranma1989, ranma1989Sequel, ranma2024, ranma2024Season2, ranma2024Season3, loneAlternative);
    }

    // What the 1989 build stored from the lean rows: the three 2024 seasons
    // folded in and marked primary, plus the lone alternative's own fold.
    // Each fold carries its own group and order, so the test can tell they
    // were left alone.
    private static void SeedSeries1989WithPrimaryFolds(AnimeTrackerDbContext db)
    {
        db.Series.Add(new SeriesEntity { Id = Ranma1989, BuiltAt = DateTimeOffset.UtcNow, SelectedTitle = "Ranma ½" });
        db.SeriesMembers.AddRange(
            Member(Ranma1989, Ranma1989, isMainLine: true, order: 0),
            Member(Ranma1989, Ranma1989Sequel, isMainLine: true, order: 1),
            Member(Ranma1989, Ranma2024, isMainLine: false, order: 1, MembershipKind.FoldedVersion, group: nameof(RelationGroup.AlternativeVersion)),
            Member(Ranma1989, Ranma2024Season2, isMainLine: false, order: 2, MembershipKind.FoldedVersion, group: nameof(RelationGroup.AlternativeVersion)),
            Member(Ranma1989, Ranma2024Season3, isMainLine: false, order: 3, MembershipKind.FoldedVersion, group: nameof(RelationGroup.Other)),
            Member(Ranma1989, LoneAlternative, isMainLine: false, order: 0, MembershipKind.FoldedVersion, group: nameof(RelationGroup.AlternativeVersion)));
    }

    private static async Task AssertEachSeasonHasOnePrimaryCoreIn2024Async(AnimeTrackerDbContext db)
    {
        foreach (var animeId in Ranma2024Seasons)
        {
            var primaries = await db.SeriesMembers.AsNoTracking().Where(m => m.AnimeId == animeId && m.IsPrimary).ToListAsync();
            var primary = Assert.Single(primaries);
            Assert.Equal(Ranma2024, primary.SeriesId);
            Assert.Equal(nameof(MembershipKind.Core), primary.MembershipKind);
        }
    }

    private static async Task AssertSeries1989HoldsTheSeasonsAsUnchangedNeighbourTellingsAsync(AnimeTrackerDbContext db)
    {
        var rows = await db.SeriesMembers.AsNoTracking()
            .Where(m => m.SeriesId == Ranma1989 && Ranma2024Seasons.Contains(m.AnimeId))
            .ToDictionaryAsync(m => m.AnimeId);

        Assert.Equal(3, rows.Count);
        Assert.All(rows.Values, r =>
        {
            Assert.False(r.IsPrimary);
            Assert.Equal(nameof(MembershipKind.NeighbourTelling), r.MembershipKind);
            Assert.False(r.IsMainLine);
        });
        Assert.Equal((nameof(RelationGroup.AlternativeVersion), 1), (rows[Ranma2024].RelationGroup, rows[Ranma2024].Order));
        Assert.Equal((nameof(RelationGroup.AlternativeVersion), 2), (rows[Ranma2024Season2].RelationGroup, rows[Ranma2024Season2].Order));
        Assert.Equal((nameof(RelationGroup.Other), 3), (rows[Ranma2024Season3].RelationGroup, rows[Ranma2024Season3].Order));

        // The 1989 series itself is otherwise untouched.
        var series1989 = await db.Series.AsNoTracking().SingleAsync(s => s.Id == Ranma1989);
        Assert.Equal("Ranma ½", series1989.SelectedTitle);
        Assert.Equal(6, await db.SeriesMembers.CountAsync(m => m.SeriesId == Ranma1989));
    }

    [Fact]
    public async Task BuildingThe2024SeriesTakesPrimaryAwayFromThe1989Folds()
    {
        using var db = CreateDb();
        SeedRanma(db);
        SeedSeries1989WithPrimaryFolds(db);
        await db.SaveChangesAsync();

        var result = await CreateBuilder(db).BuildAsync(Ranma2024, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        Assert.Equal(Ranma2024, result!.Id);
        await AssertEachSeasonHasOnePrimaryCoreIn2024Async(db);
        await AssertSeries1989HoldsTheSeasonsAsUnchangedNeighbourTellingsAsync(db);
    }

    // The 2024 series was stored before S1 was linked in, rooted at S2. The
    // next build reaches S1, so the root moves and the re-root path persists
    // it. The demotion has to happen there as well.
    [Fact]
    public async Task TheReRootPathAlsoTakesPrimaryAwayFromThe1989Folds()
    {
        using var db = CreateDb();
        SeedRanma(db);
        SeedSeries1989WithPrimaryFolds(db);
        db.Series.Add(new SeriesEntity { Id = Ranma2024Season2, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.AddRange(
            Member(Ranma2024Season2, Ranma2024Season2, isMainLine: true, order: 0),
            Member(Ranma2024Season2, Ranma2024Season3, isMainLine: true, order: 1));
        await db.SaveChangesAsync();

        var result = await CreateBuilder(db).BuildAsync(Ranma2024, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        Assert.Equal(Ranma2024, result!.Id);
        Assert.False(await db.Series.AnyAsync(s => s.Id == Ranma2024Season2)); // re-rooted, not kept alongside
        await AssertEachSeasonHasOnePrimaryCoreIn2024Async(db);
        await AssertSeries1989HoldsTheSeasonsAsUnchangedNeighbourTellingsAsync(db);
    }

    [Fact]
    public async Task AFoldOfAnAnimeOutsideTheBuildsCoreIsUntouched()
    {
        using var db = CreateDb();
        SeedRanma(db);
        SeedSeries1989WithPrimaryFolds(db);
        await db.SaveChangesAsync();

        await CreateBuilder(db).BuildAsync(Ranma2024, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);

        var loneFold = await db.SeriesMembers.AsNoTracking().SingleAsync(m => m.AnimeId == LoneAlternative);
        Assert.Equal(Ranma1989, loneFold.SeriesId);
        Assert.Equal(nameof(MembershipKind.FoldedVersion), loneFold.MembershipKind);
        Assert.True(loneFold.IsPrimary);
        Assert.Equal((nameof(RelationGroup.AlternativeVersion), 0), (loneFold.RelationGroup, loneFold.Order));
    }

    private sealed class NoOpRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new AnimeMetadataNotFoundException(animeId);
    }
}
