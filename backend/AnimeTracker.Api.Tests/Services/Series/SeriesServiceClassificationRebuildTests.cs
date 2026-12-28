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
using SeriesModel = AnimeTracker.Api.Models.Series;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.ScoreHistory;

namespace AnimeTracker.Api.Tests.Services.Series;

// SeriesService.NeedsBuild's ClassificationRevisedAt clause (design.md
// decision 3/task 3.1): a stored series built before the current main-line
// classification rules took effect is rebuilt on its next read, so a
// correction reaches already-stored series without the user having to find
// and rebuild each one by hand.
public class SeriesServiceClassificationRebuildTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, DateOnly airedFrom, string mediaType = "tv") => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = mediaType,
        AiredFrom = airedFrom,
    };

    // Two days after the revision, so nothing here is over SeriesService's 30
    // days and only the revision can ask for a rebuild.
    private static SeriesService CreateService(AnimeTrackerDbContext db) =>
        new(
            db,
            new SeriesGraphBuilder(db, new FakeMetadataRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance),
            new RefreshGate(),
            new FakeEpisodeScheduleService(),
            new NoOpAnimeRankingService(),
            TmdbTestData.ArtworkService(db, new FakeTmdbClient(), apiKey: ""),
            TestIdMappings.Resolver(db),
            ScoreHistoryServiceTestKit.Create(db),
            AnimeThemesReadsTestKit.Create(db),
            SeriesRankServiceTestKit.Create(db),
            new SettableClock(SeriesGraphBuilder.ClassificationRevisedAt.AddDays(2)));

    [Fact]
    public async Task SeriesBuiltBeforeClassificationRevisionIsRebuiltOnRead()
    {
        using var db = CreateDb();
        var seasonOne = Anime(1, new DateOnly(2018, 1, 1));
        var seasonTwo = Anime(2, new DateOnly(2019, 1, 1));
        seasonOne.RelatedAnime.Add(new AnimeRelatedAnime { AnimeId = 1, RelatedAnimeId = 2, RelationType = "sequel", Title = "Season Two" });
        db.AnimeMetadata.AddRange(seasonOne, seasonTwo);

        var staleBuiltAt = SeriesGraphBuilder.ClassificationRevisedAt - TimeSpan.FromDays(1);
        db.Series.Add(new SeriesModel { Id = 1, BuiltAt = staleBuiltAt });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 1, SeriesId = 1, IsMainLine = true, Order = 0 });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 2, SeriesId = 1, IsMainLine = true, Order = 1 });
        await db.SaveChangesAsync();

        await CreateService(db).GetSeriesAsync(1);

        var rebuilt = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.True(rebuilt.BuiltAt >= SeriesGraphBuilder.ClassificationRevisedAt);
    }

    // polish-rewatch-more-and-filters design.md D5b/D5e: a series stored
    // before this revision could have a `pv` member sitting main-line (no
    // ineligibility clause existed for it yet). The revision bump rebuilds
    // it on next read and excludes that member, per tasks.md 4.10.
    [Fact]
    public async Task SeriesBuiltBeforeClassificationRevisionExcludesPvFromMainLineOnRebuild()
    {
        using var db = CreateDb();
        var show = Anime(1, new DateOnly(2018, 1, 1));
        var pv = Anime(2, new DateOnly(2019, 1, 1), mediaType: "pv");
        show.RelatedAnime.Add(new AnimeRelatedAnime { AnimeId = 1, RelatedAnimeId = 2, RelationType = "sequel", Title = "PV" });
        db.AnimeMetadata.AddRange(show, pv);

        var staleBuiltAt = SeriesGraphBuilder.ClassificationRevisedAt - TimeSpan.FromDays(1);
        db.Series.Add(new SeriesModel { Id = 1, BuiltAt = staleBuiltAt });
        // Stored main-line under the pre-revision rules, which had no `pv`
        // exclusion at all.
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 1, SeriesId = 1, IsMainLine = true, Order = 0 });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 2, SeriesId = 1, IsMainLine = true, Order = 1 });
        await db.SaveChangesAsync();

        await CreateService(db).GetSeriesAsync(1);

        var rebuilt = await db.SeriesMembers.AsNoTracking().Where(m => m.SeriesId == 1).ToListAsync();
        Assert.False(rebuilt.Single(m => m.AnimeId == 2).IsMainLine);
    }

    [Fact]
    public async Task SeriesBuiltAfterClassificationRevisionIsServedFromStorage()
    {
        using var db = CreateDb();
        var seasonOne = Anime(1, new DateOnly(2018, 1, 1));
        var seasonTwo = Anime(2, new DateOnly(2019, 1, 1));
        db.AnimeMetadata.AddRange(seasonOne, seasonTwo);

        var freshBuiltAt = SeriesGraphBuilder.ClassificationRevisedAt + TimeSpan.FromDays(1);
        db.Series.Add(new SeriesModel { Id = 1, BuiltAt = freshBuiltAt });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 1, SeriesId = 1, IsMainLine = true, Order = 0, IsPrimary = true });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 2, SeriesId = 1, IsMainLine = false, Order = 0, IsPrimary = true });
        await db.SaveChangesAsync();

        await CreateService(db).GetSeriesAsync(1);

        var stored = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal(freshBuiltAt, stored.BuiltAt); // unchanged: no rebuild happened
    }

    // fix-series-links-followed-breaks-and-settings-dot design.md D11, task
    // 9.4: the bump to the ship date of side series, crossovers and the
    // side-tagged bridge rule. A series built a minute before it re-derives on
    // its next read; one built a minute after is served as stored.
    [Theory]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    public async Task TheSideSeriesRevisionRebuildsOnlyWhatWasBuiltBeforeIt(int minutesFromRevision, bool expectRebuild)
    {
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 19, 15, 0, TimeSpan.Zero), SeriesGraphBuilder.ClassificationRevisedAt);
        Assert.True(SeriesGraphBuilder.ClassificationRevisedAt <= DateTimeOffset.UtcNow); // in the past, or every read would rebuild

        using var db = CreateDb();
        var seasonOne = Anime(1, new DateOnly(2018, 1, 1));
        var seasonTwo = Anime(2, new DateOnly(2019, 1, 1));
        seasonOne.RelatedAnime.Add(new AnimeRelatedAnime { AnimeId = 1, RelatedAnimeId = 2, RelationType = "sequel", Title = "Season Two" });
        db.AnimeMetadata.AddRange(seasonOne, seasonTwo);

        var builtAt = SeriesGraphBuilder.ClassificationRevisedAt.AddMinutes(minutesFromRevision);
        db.Series.Add(new SeriesModel { Id = 1, BuiltAt = builtAt });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 1, SeriesId = 1, IsMainLine = true, Order = 0, IsPrimary = true });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = 2, SeriesId = 1, IsMainLine = true, Order = 1, IsPrimary = true });
        await db.SaveChangesAsync();

        await CreateService(db).GetSeriesAsync(1);

        var stored = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 1);
        if (expectRebuild)
            Assert.True(stored.BuiltAt > SeriesGraphBuilder.ClassificationRevisedAt);
        else
            Assert.Equal(builtAt, stored.BuiltAt);
    }

    private sealed class FakeMetadataRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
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
