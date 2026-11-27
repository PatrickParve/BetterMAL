using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.ScoreHistory;

namespace AnimeTracker.Api.Tests.Services.Series;

// SeriesService's related-entry projection (split-series-by-version design.md
// D5, tasks 7.3-7.4): every anime a main-line member relates to by a relation
// the series traversal doesn't follow — character, adaptation, a
// non-companion other, any unrecognized string — is shown in the More section
// without ever being fetched, without ever duplicating a real member, and
// without entering any average, stat, or count.
public class SeriesServiceRelatedEntriesTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, string mediaType, double? malScore = null) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = mediaType,
        MalScore = malScore,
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

    private static SeriesService CreateService(AnimeTrackerDbContext db) =>
        new(
            db,
            new SeriesGraphBuilder(db, new NoOpRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance),
            new RefreshGate(),
            new FakeEpisodeScheduleService(),
            new NoOpAnimeRankingService(),
            TmdbTestData.ArtworkService(db, new FakeTmdbClient(), apiKey: ""),
            TestIdMappings.Resolver(db),
            ScoreHistoryServiceTestKit.Create(db),
            AnimeThemesReadsTestKit.Create(db),
            SeriesRankServiceTestKit.Create(db));

    [Fact]
    public async Task ARelatedEntryWithNoCachedRowAppearsWithoutMarkingTheSeriesPartial()
    {
        using var db = CreateDb();
        var root = Anime(1, "tv");
        var season2 = Anime(2, "tv");
        Relate(root, season2, "sequel");
        // A character relation to an anime this app has never cached at all —
        // must render from the stored relation row alone, at no fetch cost.
        root.RelatedAnime.Add(new AnimeRelatedAnime
        {
            AnimeId = root.Id, RelatedAnimeId = 99, RelationType = "character", Title = "Uncached Character Anime", MediaType = "tv",
        });

        db.AnimeMetadata.AddRange(root, season2);
        await db.SaveChangesAsync();

        var dto = await CreateService(db).GetSeriesAsync(root.Id);

        var relatedEntry = Assert.Single(dto.Extras, e => e.AnimeId == 99);
        Assert.True(relatedEntry.IsRelatedEntry);
        Assert.Equal("Uncached Character Anime", relatedEntry.Title);
        Assert.Equal(nameof(RelationGroup.Character), relatedEntry.RelationGroup);
        Assert.False(dto.IsPartial);
    }

    [Fact]
    public async Task AMemberIsNeverDuplicatedAsARelatedEntry()
    {
        using var db = CreateDb();
        var root = Anime(1, "tv");
        var season2 = Anime(2, "tv");
        Relate(root, season2, "sequel");
        // Redundant: MAL sometimes also tags an existing member with a
        // relation the traversal doesn't follow. season2 is already a member
        // (main line) — it must not also show up as a related entry.
        Relate(root, season2, "character");

        db.AnimeMetadata.AddRange(root, season2);
        await db.SaveChangesAsync();

        var dto = await CreateService(db).GetSeriesAsync(root.Id);

        Assert.Single(dto.MainLine, e => e.AnimeId == season2.Id);
        Assert.DoesNotContain(dto.Extras, e => e.AnimeId == season2.Id);
    }

    [Fact]
    public async Task RelatedEntriesDoNotEnterAveragesOrCounts()
    {
        using var db = CreateDb();
        // A lone anime with only a non-traversed relation isn't part of any
        // series at all ("not part of a series", not a one-member series) —
        // a real sequel keeps this component an actual series to project.
        var root = Anime(1, "tv", malScore: 8.0);
        var season2 = Anime(2, "tv", malScore: 8.0);
        Relate(root, season2, "sequel");
        var highScoringRelated = Anime(99, "tv", malScore: 10.0);
        Relate(root, highScoringRelated, "character");

        db.AnimeMetadata.AddRange(root, season2, highScoringRelated);
        await db.SaveChangesAsync();

        var dto = await CreateService(db).GetSeriesAsync(root.Id);

        Assert.Contains(dto.Extras, e => e.AnimeId == highScoringRelated.Id && e.IsRelatedEntry);
        Assert.Equal(8.0, dto.Scores.MalAll.Value); // unaffected by the related entry's higher score
        Assert.Equal(2, dto.Scores.MalAll.ScoredCount);
        Assert.Equal(0, dto.Stats.ExtrasCount); // the related entry is shown, not counted as a member
        Assert.Equal(2, dto.Stats.MainLineCount);
    }

    // fix-series-links-followed-breaks-and-settings-dot design.md D7, task 7.2:
    // the Nisekoimonogatari PV, linked by `other` to Nisekoi and to
    // Bakemonogatari, belongs to neither series and shows on both pages under
    // Other, opening its own detail page and counted nowhere.
    private static void SeedNisekoiMonogatari(AnimeTrackerDbContext db, string pvRelation = "other")
    {
        var bakemonogatari = Anime(5081, "tv", malScore: 8.0);
        var nisemonogatari = Anime(11597, "tv", malScore: 8.0);
        var nisekoi = Anime(18897, "tv", malScore: 7.0);
        var nisekoi2 = Anime(27787, "tv", malScore: 7.0);
        var pv = Anime(30514, "pv", malScore: 10.0);
        Relate(bakemonogatari, nisemonogatari, "sequel");
        Relate(nisemonogatari, bakemonogatari, "prequel");
        Relate(nisekoi, nisekoi2, "sequel");
        Relate(nisekoi2, nisekoi, "prequel");
        Relate(pv, nisekoi, pvRelation);
        Relate(pv, bakemonogatari, pvRelation);
        if (pvRelation == "other")
        {
            Relate(nisekoi, pv, "other");
            Relate(bakemonogatari, pv, "other");
        }
        db.AnimeMetadata.AddRange(bakemonogatari, nisemonogatari, nisekoi, nisekoi2, pv);
    }

    [Theory]
    [InlineData(5081)]
    [InlineData(18897)]
    public async Task ACrossoverPvIsARelatedEntryUnderOtherOnBothFranchisesPages(int seriesAnimeId)
    {
        using var db = CreateDb();
        SeedNisekoiMonogatari(db);
        await db.SaveChangesAsync();

        var dto = await CreateService(db).GetSeriesAsync(seriesAnimeId);

        var pv = Assert.Single(dto.Extras, e => e.AnimeId == 30514);
        Assert.True(pv.IsRelatedEntry);
        Assert.False(pv.OpensOwnSeries);
        Assert.Equal(nameof(RelationGroup.Other), pv.RelationGroup);
        Assert.Equal(2, dto.Stats.MainLineCount);
        Assert.Equal(0, dto.Stats.ExtrasCount);
        Assert.Equal(2, dto.Scores.MalAll.ScoredCount); // the PV's 10.0 counts nowhere
        int[] otherFranchiseIds = seriesAnimeId == 5081 ? [18897, 27787] : [5081, 11597];
        Assert.DoesNotContain(dto.MainLine.Concat(dto.Extras), e => otherFranchiseIds.Contains(e.AnimeId));
    }

    // A song or PV that MAL links with a story relation is listed too, and
    // still under Other: a crossover is no side story of either franchise.
    [Fact]
    public async Task ACrossoverLinkedByAStoryRelationIsStillListedUnderOther()
    {
        using var db = CreateDb();
        SeedNisekoiMonogatari(db, pvRelation: "side_story");
        await db.SaveChangesAsync();

        var dto = await CreateService(db).GetSeriesAsync(5081);

        var pv = Assert.Single(dto.Extras, e => e.AnimeId == 30514);
        Assert.True(pv.IsRelatedEntry);
        Assert.Equal(nameof(RelationGroup.Other), pv.RelationGroup);
        Assert.Equal(0, dto.Stats.ExtrasCount);
    }

    [Fact]
    public async Task TheSeriesReadForACrossoverReportsThatItBelongsToNoSeries()
    {
        using var db = CreateDb();
        SeedNisekoiMonogatari(db);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<SeriesNotFoundException>(() => CreateService(db).GetSeriesAsync(30514));
    }

    private sealed class NoOpRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new AnimeMetadataNotFoundException(animeId);
    }

    private sealed class FakeEpisodeScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    // These tests don't score anything, so an empty ranking (no entries, no
    // stored order) is a faithful stand-in — every SeriesEntryDto.GlobalRank
    // it produces is simply null.
    private sealed class NoOpAnimeRankingService : IAnimeRankingService
    {
        public Task<AnimeRankingSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(AnimeRankingSnapshot.Build([], []));
        public Task<List<AnimeRankingScoreCountDto>> GetScoreCountsAsync(string mediaTypeScope, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<AnimeRankingTierDto?> GetTierAsync(int score, string mediaTypeScope, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task ApplyTierOrderAsync(List<AnimeRankingTierOrderRequest> tiers, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task MoveAdjacentAsync(int promotedAnimeId, int demotedAnimeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task PlaceLastInTierAsync(int animeId, int score, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
