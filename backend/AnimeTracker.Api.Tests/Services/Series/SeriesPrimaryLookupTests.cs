using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesEntity = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.Series;

// One deterministic primary lookup (fix-series-links-followed-breaks-and-settings-dot
// design.md D3, task 1.2). The real database had Ranma ½ (2024) S1 marked
// primary twice: as a fold in the 1989 series (210) and as Core in its own
// series (59145). An unordered FirstOrDefault let the database pick 210, so
// the 2024 detail page, search and series page all opened the 1989 series.
public class SeriesPrimaryLookupTests
{
    private const int Ranma1989 = 210;
    private const int Ranma2024 = 59145;
    private const int Ranma2024Season2 = 60564;

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, int year) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = "tv",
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

    private static SeriesMember Member(int seriesId, int animeId, bool isMainLine, int order, MembershipKind kind, string? group = null) => new()
    {
        SeriesId = seriesId,
        AnimeId = animeId,
        IsMainLine = isMainLine,
        Order = order,
        RelationGroup = group,
        IsPrimary = true,
        MembershipKind = kind.ToString(),
    };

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
    public async Task AnAnimeMarkedPrimaryTwiceResolvesToItsOwnSeriesOnEveryRead()
    {
        using var db = CreateDb();
        var ranma1989 = Anime(Ranma1989, 1989);
        var ranma2024 = Anime(Ranma2024, 2024);
        var ranma2024Season2 = Anime(Ranma2024Season2, 2025);
        Relate(ranma1989, ranma2024, "alternative_version");
        Relate(ranma2024, ranma1989, "alternative_version");
        Relate(ranma2024, ranma2024Season2, "sequel");
        Relate(ranma2024Season2, ranma2024, "prequel");
        db.AnimeMetadata.AddRange(ranma1989, ranma2024, ranma2024Season2);

        // Both series fresh, so the read projects without rebuilding and the
        // stored rows are what decides.
        db.Series.AddRange(
            new SeriesEntity { Id = Ranma1989, BuiltAt = DateTimeOffset.UtcNow },
            new SeriesEntity { Id = Ranma2024, BuiltAt = DateTimeOffset.UtcNow });
        // The fold sits in the series with the lower id, so neither insertion
        // order nor "lowest SeriesId" alone can produce the right answer:
        // only Core-first does.
        db.SeriesMembers.AddRange(
            Member(Ranma1989, Ranma1989, isMainLine: true, order: 0, MembershipKind.Core),
            Member(Ranma1989, Ranma2024, isMainLine: false, order: 0, MembershipKind.FoldedVersion, nameof(RelationGroup.AlternativeVersion)),
            Member(Ranma2024, Ranma2024, isMainLine: true, order: 0, MembershipKind.Core),
            Member(Ranma2024, Ranma2024Season2, isMainLine: true, order: 1, MembershipKind.Core));
        await db.SaveChangesAsync();

        var service = CreateService(db);

        for (var read = 0; read < 10; read++)
            Assert.Equal(Ranma2024, await service.FindSeriesIdAsync(Ranma2024));

        var dto = await service.GetSeriesAsync(Ranma2024);
        Assert.Equal(Ranma2024, dto.SeriesId);
        Assert.Contains(dto.MainLine, e => e.AnimeId == Ranma2024Season2);
    }

    [Fact]
    public async Task TwoPrimaryFoldsResolveToTheLowerSeriesId()
    {
        using var db = CreateDb();
        var shared = Anime(5, 2001);
        db.AnimeMetadata.AddRange(shared, Anime(30, 1999), Anime(20, 1998));
        db.Series.AddRange(
            new SeriesEntity { Id = 30, BuiltAt = DateTimeOffset.UtcNow },
            new SeriesEntity { Id = 20, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.AddRange(
            Member(30, shared.Id, isMainLine: false, order: 0, MembershipKind.FoldedVersion),
            Member(20, shared.Id, isMainLine: false, order: 0, MembershipKind.FoldedVersion));
        await db.SaveChangesAsync();

        Assert.Equal(20, await CreateService(db).FindSeriesIdAsync(shared.Id));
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
