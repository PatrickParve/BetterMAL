using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesEntity = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.Series;

// A version neighbour isn't judged "alone" from a half-saved row
// (fix-series-links-followed-breaks-and-settings-dot design.md D2, tasks
// 3.1-3.3). Ranma ½ (2024) was saved from a season listing with no relations,
// so the 1989 build read it as a lone alternative version and folded it in as
// its primary series.
public class SeriesGraphBuilderLeanNeighbourTests
{
    private const int Ranma1989 = 210;
    private const int Ranma1989Sequel = 1007;
    private const int Ranma1989Movie = 1008;
    private const int Ranma2024 = 59145;
    private const int Ranma2024Season2 = 60564;
    private const int LoneMovie = 777;
    private const int LoneSetting = 888;

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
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

    private static AnimeRelatedAnime Relation(int from, int to, string relationType) => new()
    {
        AnimeId = from,
        RelatedAnimeId = to,
        RelationType = relationType,
        Title = $"Anime {to}",
    };

    private static SeriesGraphBuilder CreateBuilder(AnimeTrackerDbContext db, IMetadataRefreshService refresh) =>
        new(db, refresh, new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance);

    // The 1989 franchise, fully fetched (210 → 1007), with an
    // alternative_version link to the 2024 season. The 2024 row is lean
    // unless the test gives it relations.
    private static (AnimeMetadata Ranma1989, AnimeMetadata Ranma1989Sequel, AnimeMetadata Ranma2024) SeedRanma(
        AnimeTrackerDbContext db, bool cacheSequel = true)
    {
        var ranma1989 = Anime(Ranma1989, 1989);
        var ranma1989Sequel = Anime(Ranma1989Sequel, 1990);
        var ranma2024 = Anime(Ranma2024, 2024);
        Relate(ranma1989, ranma1989Sequel, "sequel");
        Relate(ranma1989Sequel, ranma1989, "prequel");
        Relate(ranma1989, ranma2024, "alternative_version");
        db.AnimeMetadata.AddRange(ranma1989, ranma2024);
        if (cacheSequel)
            db.AnimeMetadata.Add(ranma1989Sequel);
        return (ranma1989, ranma1989Sequel, ranma2024);
    }

    // What a full fetch of the 2024 season stores: its sequel and the
    // version link back.
    private static void Fetch2024Season(AnimeTrackerDbContext db) =>
        db.AnimeRelatedAnime.AddRange(
            Relation(Ranma2024, Ranma2024Season2, "sequel"),
            Relation(Ranma2024, Ranma1989, "alternative_version"));

    // A phase-1 fetch: the 1989 sequel's row, not cached before.
    private static void Fetch1989Sequel(AnimeTrackerDbContext db)
    {
        var sequel = Anime(Ranma1989Sequel, 1990);
        sequel.RelatedAnime.Add(Relation(Ranma1989Sequel, Ranma1989, "prequel"));
        db.AnimeMetadata.Add(sequel);
    }

    private static async Task<SeriesMember> MemberAsync(AnimeTrackerDbContext db, int seriesId, int animeId) =>
        await db.SeriesMembers.AsNoTracking().SingleAsync(m => m.SeriesId == seriesId && m.AnimeId == animeId);

    // --- 3.1: incoming story edges count ---

    [Fact]
    public async Task AStoryRelationStoredOnAnotherAnimesRowMakesTheNeighbourATelling()
    {
        using var db = CreateDb();
        var (ranma1989, _, ranma2024) = SeedRanma(db);
        Relate(ranma2024, ranma1989, "alternative_version"); // its own row: a version link and nothing else
        var season2 = Anime(Ranma2024Season2, 2025);
        Relate(season2, ranma2024, "prequel"); // the story link lives on Season 2's row
        db.AnimeMetadata.Add(season2);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);

        var result = await CreateBuilder(db, refresh).BuildAsync(Ranma1989, fetchBudget: 0, probeBudget: 0, expandLeanMembers: true);

        var row = await MemberAsync(db, result!.Id, Ranma2024);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), row.MembershipKind);
        Assert.False(row.IsPrimary);
        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task ALeanNeighbourNamedByAStoryRelationElsewhereIsATellingWithNoFetch()
    {
        using var db = CreateDb();
        SeedRanma(db);
        var season2 = Anime(Ranma2024Season2, 2025);
        season2.RelatedAnime.Add(Relation(Ranma2024Season2, Ranma2024, "prequel"));
        db.AnimeMetadata.Add(season2);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);

        var result = await CreateBuilder(db, refresh).BuildAsync(
            Ranma1989, SeriesGraphBuilder.VisitFetchBudget, probeBudget: 0, expandLeanMembers: true);

        var row = await MemberAsync(db, result!.Id, Ranma2024);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), row.MembershipKind);
        Assert.Empty(refresh.Calls);
    }

    // --- 3.2: lean candidates are fetched from what phase 1 left ---

    [Fact]
    public async Task WithBudgetLeftTheLeanNeighbourIsFetchedAndBecomesATelling()
    {
        using var db = CreateDb();
        SeedRanma(db);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);
        refresh.OnFetch[Ranma2024] = () => Fetch2024Season(db);

        var result = await CreateBuilder(db, refresh).BuildAsync(
            Ranma1989, SeriesGraphBuilder.VisitFetchBudget, probeBudget: 0, expandLeanMembers: true);

        Assert.Equal(Ranma1989, result!.Id);
        Assert.Equal([Ranma2024], refresh.Calls);
        var row = await MemberAsync(db, Ranma1989, Ranma2024);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), row.MembershipKind);
        Assert.False(row.IsPrimary);
        Assert.False(result.IsPartial);
    }

    [Fact]
    public async Task WithTheBudgetSpentByPhaseOneTheLeanNeighbourIsNotFetchedAndIsProvisional()
    {
        using var db = CreateDb();
        SeedRanma(db, cacheSequel: false);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);
        refresh.OnFetch[Ranma1989Sequel] = () => Fetch1989Sequel(db);
        refresh.OnFetch[Ranma2024] = () => Fetch2024Season(db);

        var result = await CreateBuilder(db, refresh).BuildAsync(Ranma1989, fetchBudget: 1, probeBudget: 0, expandLeanMembers: true);

        Assert.Equal([Ranma1989Sequel], refresh.Calls); // phase 1 spent the only fetch
        var row = await MemberAsync(db, result!.Id, Ranma2024);
        Assert.Equal(nameof(MembershipKind.FoldedVersion), row.MembershipKind);
        Assert.False(row.IsPrimary);
        Assert.False(result.IsPartial);
    }

    [Fact]
    public async Task ALeanNeighbourNotFoundOnMalIsLeftOutWithoutMarkingTheSeriesPartial()
    {
        using var db = CreateDb();
        SeedRanma(db);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);
        refresh.NotFound.Add(Ranma2024);

        var result = await CreateBuilder(db, refresh).BuildAsync(
            Ranma1989, SeriesGraphBuilder.VisitFetchBudget, probeBudget: 0, expandLeanMembers: true);

        Assert.Equal([Ranma2024], refresh.Calls);
        Assert.False(await db.SeriesMembers.AnyAsync(m => m.SeriesId == result!.Id && m.AnimeId == Ranma2024));
        Assert.False(result!.IsPartial);
    }

    [Fact]
    public async Task ALeanNeighbourWhoseFetchFailsIsProvisionalWithoutMarkingTheSeriesPartial()
    {
        using var db = CreateDb();
        SeedRanma(db);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);
        refresh.Failing.Add(Ranma2024);

        var result = await CreateBuilder(db, refresh).BuildAsync(
            Ranma1989, SeriesGraphBuilder.VisitFetchBudget, probeBudget: 0, expandLeanMembers: true);

        Assert.Equal([Ranma2024], refresh.Calls);
        var row = await MemberAsync(db, result!.Id, Ranma2024);
        Assert.Equal(nameof(MembershipKind.FoldedVersion), row.MembershipKind);
        Assert.False(row.IsPrimary);
        Assert.False(result.IsPartial);
    }

    [Fact]
    public async Task AnUnboundedBuildFetchesEveryLeanNeighbourSoNoneIsProvisional()
    {
        using var db = CreateDb();
        var (ranma1989, _, _) = SeedRanma(db, cacheSequel: false);
        var loneMovie = Anime(LoneMovie, 1991, "movie");
        var loneSetting = Anime(LoneSetting, 1992, "ova");
        Relate(ranma1989, loneMovie, "alternative_version");
        db.AnimeMetadata.AddRange(loneMovie, loneSetting);
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);
        refresh.OnFetch[Ranma1989Sequel] = () =>
        {
            Fetch1989Sequel(db);
            db.AnimeRelatedAnime.Add(Relation(Ranma1989Sequel, LoneSetting, "alternative_setting"));
        };
        refresh.OnFetch[Ranma2024] = () => Fetch2024Season(db);
        refresh.OnFetch[LoneMovie] = () => db.AnimeRelatedAnime.Add(Relation(LoneMovie, Ranma1989, "alternative_version"));
        refresh.OnFetch[LoneSetting] = () => db.AnimeRelatedAnime.Add(Relation(LoneSetting, Ranma1989Sequel, "alternative_setting"));

        var result = await CreateBuilder(db, refresh).BuildAsync(
            Ranma1989, SeriesGraphBuilder.Unbounded, SeriesGraphBuilder.Unbounded, expandLeanMembers: true);

        // Phase 1's fetch first, then the lean neighbours lowest id first.
        Assert.Equal([Ranma1989Sequel, LoneMovie, LoneSetting, Ranma2024], refresh.Calls);
        var rows = await db.SeriesMembers.AsNoTracking().Where(m => m.SeriesId == result!.Id).ToListAsync();
        Assert.DoesNotContain(rows, r => r.MembershipKind == nameof(MembershipKind.FoldedVersion) && !r.IsPrimary);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), rows.Single(r => r.AnimeId == Ranma2024).MembershipKind);
        Assert.True(rows.Single(r => r.AnimeId == LoneMovie).IsPrimary);
        Assert.True(rows.Single(r => r.AnimeId == LoneSetting).IsPrimary);
    }

    // --- 3.3: a provisional fold never competes for primary ---

    [Fact]
    public async Task AProvisionalFoldLeavesAnOrdinaryPrimaryFoldElsewherePrimary()
    {
        using var db = CreateDb();
        var (_, ranma1989Sequel, _) = SeedRanma(db);
        var movie = Anime(Ranma1989Movie, 1991, "movie");
        Relate(ranma1989Sequel, movie, "sequel");
        Relate(movie, ranma1989Sequel, "prequel");
        db.AnimeMetadata.Add(movie);

        // A smaller series (two core members against the 1989 series' three)
        // already holds the 2024 season as its primary fold. Were the new fold
        // allowed to compete, the larger 1989 series would win and demote it.
        var other = Anime(500, 2000);
        var otherSequel = Anime(501, 2001);
        Relate(other, otherSequel, "sequel");
        db.AnimeMetadata.AddRange(other, otherSequel);
        db.Series.Add(new SeriesEntity { Id = 500, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.AddRange(
            new SeriesMember { SeriesId = 500, AnimeId = 500, IsMainLine = true, Order = 0, IsPrimary = true },
            new SeriesMember { SeriesId = 500, AnimeId = 501, IsMainLine = true, Order = 1, IsPrimary = true },
            new SeriesMember
            {
                SeriesId = 500, AnimeId = Ranma2024, IsMainLine = false, Order = 0, IsPrimary = true,
                MembershipKind = nameof(MembershipKind.FoldedVersion), RelationGroup = nameof(RelationGroup.AlternativeVersion),
            });
        await db.SaveChangesAsync();
        var refresh = new RecordingRefreshService(db);

        var result = await CreateBuilder(db, refresh).BuildAsync(Ranma1989, fetchBudget: 0, probeBudget: 0, expandLeanMembers: true);

        var provisional = await MemberAsync(db, result!.Id, Ranma2024);
        Assert.Equal(nameof(MembershipKind.FoldedVersion), provisional.MembershipKind);
        Assert.False(provisional.IsPrimary);
        Assert.True((await MemberAsync(db, 500, Ranma2024)).IsPrimary);
    }

    // Records every fetch. A configured id runs its action and saves, as a
    // full fetch stores the row's relations; NotFound throws MAL's 404,
    // Failing throws a transport error, anything else is an unexpected fetch.
    private sealed class RecordingRefreshService(AnimeTrackerDbContext db) : IMetadataRefreshService
    {
        public List<int> Calls { get; } = [];
        public Dictionary<int, Action> OnFetch { get; } = [];
        public HashSet<int> NotFound { get; } = [];
        public HashSet<int> Failing { get; } = [];

        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public async Task RefreshOneAsync(int animeId, CancellationToken ct = default)
        {
            Calls.Add(animeId);
            if (NotFound.Contains(animeId))
                throw new AnimeMetadataNotFoundException(animeId);
            if (Failing.Contains(animeId))
                throw new HttpRequestException("MAL unavailable");
            if (!OnFetch.TryGetValue(animeId, out var fetch))
                throw new InvalidOperationException($"Unexpected fetch of anime {animeId}.");

            fetch();
            await db.SaveChangesAsync(ct);
        }
    }
}
