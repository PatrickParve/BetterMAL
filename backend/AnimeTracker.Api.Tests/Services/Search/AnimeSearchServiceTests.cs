using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Services.Season;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Updates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesModel = AnimeTracker.Api.Models.Series;
using AnimeTracker.Api.Tests.Services.ScoreHistory;

namespace AnimeTracker.Api.Tests.Services.Search;

public class AnimeSearchServiceTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static void AddAnime(AnimeTrackerDbContext db, int id, string title, int? popularityRank = null) =>
        db.AnimeMetadata.Add(new AnimeMetadata { Id = id, Title = title, PopularityRank = popularityRank });

    private static void AddSeries(AnimeTrackerDbContext db, int rootAnimeId, string rootTitle, int? rootPopularityRank, int extraMembers = 0)
    {
        AddAnime(db, rootAnimeId, rootTitle, rootPopularityRank);
        db.Series.Add(new SeriesModel { Id = rootAnimeId, BuiltAt = DateTimeOffset.UtcNow });
        db.SeriesMembers.Add(new SeriesMember { AnimeId = rootAnimeId, SeriesId = rootAnimeId, IsMainLine = true, Order = 0 });

        for (var i = 0; i < extraMembers; i++)
        {
            var extraId = rootAnimeId * 1000 + i + 1;
            AddAnime(db, extraId, $"{rootTitle} Extra {i}");
            db.SeriesMembers.Add(new SeriesMember { AnimeId = extraId, SeriesId = rootAnimeId, IsMainLine = false, Order = i + 1 });
        }
    }

    private static AnimeSearchService CreateService(
        AnimeTrackerDbContext db, List<AnimeTitleProjection>? localIndex = null,
        List<MalAnimeListEdge>? malResults = null, ISeriesBuildTrigger? trigger = null,
        List<AnimeSearchFallbackProjection>? fallbackIndex = null, bool malFails = false,
        FakeMalClient? malClient = null, MalSearchCache? malSearchCache = null,
        IAnimeSearchIndex? searchIndex = null) =>
        new(
            new FakeAnimeMetadataRepository(fallbackIndex ?? []),
            searchIndex ?? new FakeAnimeSearchIndex(localIndex ?? []),
            malClient ?? new FakeMalClient(malResults ?? [], malFails),
            malSearchCache ?? new MalSearchCache(),
            db,
            new SeriesSearchLookup(db),
            trigger ?? new FakeSeriesBuildTrigger(),
            NullLogger<AnimeSearchService>.Instance);

    // GetSearchIndexAsync throws so a regression that reintroduces the
    // repository read for the type-ahead's local stage fails loudly instead
    // of quietly passing with a stale fixture (tasks.md 6.1).
    private sealed class FakeAnimeMetadataRepository(List<AnimeSearchFallbackProjection> fallbackIndex) : IAnimeMetadataRepository
    {
        public Task<AnimeMetadata?> GetByIdAsync(int id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<AnimeMetadata>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<AnimeTitleProjection>> GetSearchIndexAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<AnimeSearchFallbackProjection>> GetSearchFallbackIndexAsync(CancellationToken ct = default) =>
            Task.FromResult(fallbackIndex);
    }

    // malFails simulates the live MAL search unreachable/erroring — the case
    // AnimeSearchService.SearchMalAsync itself already catches and turns into
    // (Edges: [], Failed: true), so this mirrors that boundary rather than
    // faking the Failed flag directly. throwIfCalled is stronger: it lets a
    // test prove the cache-only stage never dispatches at all, via CallCount
    // rather than relying on SearchMalAsync's catch-and-degrade swallowing
    // the distinction.
    private sealed class FakeMalClient(List<MalAnimeListEdge> searchResults, bool fails = false, bool throwIfCalled = false) : IMalClient
    {
        public int CallCount { get; private set; }
        public int? LastLimit { get; private set; }

        public Task<MalPagedResponse<MalAnimeListEdge>> SearchAnimeAsync(string query, int limit = 5, CancellationToken ct = default)
        {
            CallCount++;
            LastLimit = limit;
            if (throwIfCalled)
                throw new InvalidOperationException("The cache-only stage must not call MAL.");

            return fails
                ? throw new HttpRequestException("Simulated MAL search failure")
                : Task.FromResult(new MalPagedResponse<MalAnimeListEdge> { Data = searchResults });
        }

        public Task<MalPagedResponse<MalAnimeListEdge>> GetSeasonAsync(int year, string season, int limit = 100, int offset = 0, string? sort = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<MalAnimeListEdge>?> GetFullSeasonAsync(int year, string season, string? sort = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalAnimeListEdge>> GetRankingAsync(string rankingType = "all", int limit = 100, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalAnimeNode> GetAnimeDetailsAsync(int animeId, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalUserAnimeListEdge>> GetUserAnimeListAsync(string? status = null, int limit = 100, int offset = 0, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<MalUserAnimeListEdge>> GetFullUserAnimeListAsync(Action<int>? onPageRead = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MalListStatus> UpdateMyListStatusAsync(int animeId, MalListStatusUpdate update, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task DeleteMyListStatusAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MalListStatus?> GetMyListStatusAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeSeriesBuildTrigger : ISeriesBuildTrigger
    {
        public List<int> Enqueued { get; } = [];
        public void Enqueue(int animeId) => Enqueued.Add(animeId);
        public Task<int> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private static MalAnimeListEdge MalEdge(int id, string title, int index) =>
        new() { Node = new MalAnimeNode { Id = id, Title = title, Popularity = 100 + index } };

    // --- 8.2 Type-ahead composition ---

    [Fact]
    public async Task SearchAsync_SeriesLeadTheDropdownCappedAtTwoOutOfFiveTotalRows()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Gundam Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 202, rootTitle: "Gundam Series Two", rootPopularityRank: 50);
        AddSeries(db, rootAnimeId: 203, rootTitle: "Gundam Series Three", rootPopularityRank: 100);
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Gundam A", null, null, 10),
            new(2, "Gundam B", null, null, 20),
            new(3, "Gundam C", null, null, 30),
            new(4, "Gundam D", null, null, 40),
            new(5, "Gundam E", null, null, 60),
        };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("gundam", limit: 5, includeLive: true);

        Assert.Equal(5, results.Count);
        Assert.Equal(["series", "series", "anime", "anime", "anime"], results.Select(r => r.Kind));
        // The two strongest (most popular) matching series lead, not the third.
        Assert.Equal([201, 202], results.Where(r => r.Kind == "series").Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_NoStoredSeriesLeavesResultsAllAnime()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync(); // no Series rows at all -> the cheap empty-index path

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Toradora!", null, null, 1),
            new(2, "Toradora SS", null, null, 2),
        };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("toradora", limit: 5, includeLive: true);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal("anime", r.Kind));
        Assert.Equal([1, 2], results.Select(r => r.Id)); // unaffected: most-popular prefix match first
    }

    // --- Choosing from anime only (add-guess-the-anime design.md D7) ---

    private static List<AnimeTitleProjection> GundamIndex(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new AnimeTitleProjection(i, $"Gundam {i}", null, null, i * 10))];

    [Fact]
    public async Task SearchAsync_WithoutSeriesListsOnlyAnimeAndFillsTheLimit()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Gundam Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 202, rootTitle: "Gundam Series Two", rootPopularityRank: 50);
        await db.SaveChangesAsync();
        var service = CreateService(db, GundamIndex(8));

        var results = await service.SearchAsync("gundam", limit: 5, includeLive: true, includeSeries: false);

        // The two series would have taken two of the five rows.
        Assert.Equal([1, 2, 3, 4, 5], results.Select(r => r.Id));
        Assert.All(results, r => Assert.Equal("anime", r.Kind));
    }

    [Fact]
    public async Task SearchAsync_WithoutSeriesStillSchedulesTheSeriesBuild()
    {
        using var db = CreateDb();
        // A stored series that matches the query, but not the top match's own.
        AddSeries(db, rootAnimeId: 600, rootTitle: "Gundam Wing", rootPopularityRank: 5);
        await db.SaveChangesAsync();
        var trigger = new FakeSeriesBuildTrigger();
        var service = CreateService(
            db, [new(500, "Gundam Unicorn", null, null, 1)], trigger: trigger);

        var results = await service.SearchAsync("gundam", limit: 5, includeLive: true, includeSeries: false);

        Assert.Equal([500], trigger.Enqueued);
        Assert.Equal([500], results.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_ALimitAboveFiveListsThatManyAnime()
    {
        using var db = CreateDb();
        var service = CreateService(db, GundamIndex(20));

        var results = await service.SearchAsync("gundam", limit: 15, includeLive: true, includeSeries: false);

        Assert.Equal(15, results.Count);
        Assert.Equal(Enumerable.Range(1, 15), results.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_ALimitOfSixtyListsEveryMatchUpToSixty()
    {
        using var db = CreateDb();
        var service = CreateService(db, GundamIndex(75));

        var results = await service.SearchAsync("gundam", limit: 60, includeLive: true, includeSeries: false);

        Assert.Equal(60, results.Count);
        Assert.Equal(Enumerable.Range(1, 60), results.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_ALimitAboveFiveKeepsTheTwoSeriesCap()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Gundam Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 202, rootTitle: "Gundam Series Two", rootPopularityRank: 2);
        AddSeries(db, rootAnimeId: 203, rootTitle: "Gundam Series Three", rootPopularityRank: 3);
        await db.SaveChangesAsync();
        var service = CreateService(db, GundamIndex(20));

        var results = await service.SearchAsync("gundam", limit: 15, includeLive: true);

        Assert.Equal(15, results.Count);
        Assert.Equal(2, results.Count(r => r.Kind == "series"));
    }

    [Fact]
    public async Task SearchAsync_AskingForSeriesIsTheSameAsLeavingItOut()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Gundam Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 202, rootTitle: "Gundam Series Two", rootPopularityRank: 50);
        AddSeries(db, rootAnimeId: 203, rootTitle: "Gundam Series Three", rootPopularityRank: 100);
        await db.SaveChangesAsync();
        var service = CreateService(db, GundamIndex(8));

        var left = await service.SearchAsync("gundam", limit: 5, includeLive: true);
        var asked = await service.SearchAsync("gundam", limit: 5, includeLive: true, includeSeries: true);

        // Two series and three anime: the cap and the five-row budget, as before.
        Assert.Equal(["series", "series", "anime", "anime", "anime"], left.Select(r => r.Kind));
        Assert.Equal(left.Select(r => (r.Kind, r.Id)), asked.Select(r => (r.Kind, r.Id)));
    }

    // --- 8.3 Results-page composition ---

    [Fact]
    public async Task SearchPageAsync_SeriesLeadUnderRelevanceCappedAtThree()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 301, rootTitle: "Fate Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 302, rootTitle: "Fate Series Two", rootPopularityRank: 2);
        AddSeries(db, rootAnimeId: 303, rootTitle: "Fate Series Three", rootPopularityRank: 3, extraMembers: 2);
        AddSeries(db, rootAnimeId: 304, rootTitle: "Fate Series Four", rootPopularityRank: 4);
        await db.SaveChangesAsync();

        var malResults = Enumerable.Range(0, 4).Select(i => MalEdge(1000 + i, $"Fate Anime {i}", i)).ToList();
        var service = CreateService(db, malResults: malResults);

        var page = await service.SearchPageAsync("fate", "relevance", offset: 0, limit: 50);

        Assert.Equal(3, page.Series.Count); // capped, so series 4 is excluded
        Assert.Equal(4, page.Items.Count); // anime candidates unaffected by series
        var withExtras = page.Series.Single(s => s.SeriesId == 303);
        Assert.Equal(3, withExtras.EntryCount); // root + 2 extras
    }

    [Theory]
    [InlineData("popularity")]
    [InlineData("malScore")]
    [InlineData("alphabetical")]
    [InlineData("myScore")]
    public async Task SearchPageAsync_SeriesOmittedUnderNonRelevanceSorts(string sortKey)
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 301, rootTitle: "Fate Series One", rootPopularityRank: 1);
        await db.SaveChangesAsync();

        var malResults = Enumerable.Range(0, 4).Select(i => MalEdge(1000 + i, $"Fate Anime {i}", i)).ToList();
        var service = CreateService(db, malResults: malResults);

        var page = await service.SearchPageAsync("fate", sortKey, offset: 0, limit: 50);

        Assert.Empty(page.Series);
        Assert.Equal(4, page.Items.Count); // anime results still present, only series are omitted
    }

    [Fact]
    public async Task SearchPageAsync_TotalCountCountsAnimeOnlyRegardlessOfSeries()
    {
        var malResults = Enumerable.Range(0, 4).Select(i => MalEdge(1000 + i, $"Fate Anime {i}", i)).ToList();

        using var withSeriesDb = CreateDb();
        AddSeries(withSeriesDb, rootAnimeId: 301, rootTitle: "Fate Series One", rootPopularityRank: 1);
        await withSeriesDb.SaveChangesAsync();
        var withSeries = await CreateService(withSeriesDb, malResults: malResults).SearchPageAsync("fate", "relevance", 0, 50);

        using var withoutSeriesDb = CreateDb();
        await withoutSeriesDb.SaveChangesAsync();
        var withoutSeries = await CreateService(withoutSeriesDb, malResults: malResults).SearchPageAsync("fate", "relevance", 0, 50);

        Assert.NotEmpty(withSeries.Series);
        Assert.Empty(withoutSeries.Series);
        Assert.Equal(4, withSeries.TotalCount);
        Assert.Equal(withoutSeries.TotalCount, withSeries.TotalCount);
    }

    [Fact]
    public async Task SearchPageAsync_ItemBudgetSharesTheOverallLimitWithSeries()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 301, rootTitle: "Fate Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 302, rootTitle: "Fate Series Two", rootPopularityRank: 2);
        AddSeries(db, rootAnimeId: 303, rootTitle: "Fate Series Three", rootPopularityRank: 3);
        await db.SaveChangesAsync();

        var malResults = Enumerable.Range(0, 10).Select(i => MalEdge(1000 + i, $"Fate Anime {i}", i)).ToList();
        var service = CreateService(db, malResults: malResults);

        var page = await service.SearchPageAsync("fate", "relevance", offset: 0, limit: 5);

        Assert.Equal(3, page.Series.Count);
        Assert.Equal(2, page.Items.Count); // 5 - 3 series, so series+items never exceeds the limit
    }

    // --- Search results-page fallback (design.md D7/tasks.md 11.2) ---

    [Fact]
    public async Task SearchPageAsync_FailingMalSearchReturnsLocalMatchesWithFlagTrue()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection>
        {
            new(1, "Naruto", null, null, 1, "tv", 220, 8.0),
        };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.True(page.MalSearchFailed);
        Assert.Single(page.Items);
        Assert.Equal(1, page.Items[0].AnimeId);
    }

    [Fact]
    public async Task SearchPageAsync_SucceedingMalSearchIsUnchangedWithFlagFalse()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var malResults = new List<MalAnimeListEdge> { MalEdge(1, "Naruto", 0) };
        var service = CreateService(db, malResults: malResults, malFails: false);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.False(page.MalSearchFailed);
        Assert.Single(page.Items);
        Assert.Equal(1, page.Items[0].AnimeId);
    }

    [Fact]
    public async Task SearchPageAsync_FailingSearchWithNoLocalMatchReturnsEmptyWithFlagTrue()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection> { new(1, "Bleach", null, null, 1, "tv", 366, 7.9) };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.True(page.MalSearchFailed);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task SearchPageAsync_QuotedQueryUnderFallbackMatchesExactly()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection>
        {
            new(1, "Naruto", null, null, 1, "tv", 220, 8.0),
            new(2, "Naruto Shippuden", null, null, 2, "tv", 500, 8.2),
        };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("\"Naruto\"", "relevance", offset: 0, limit: 50);

        Assert.Single(page.Items);
        Assert.Equal(1, page.Items[0].AnimeId);
    }

    [Fact]
    public async Task SearchPageAsync_LocalRelevanceRanksExactThenPrefixThenSubstringEachByPopularity()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection>
        {
            new(1, "Fate", null, null, 50, "tv", 24, 7.5), // exact
            new(2, "Fate Zero", null, null, 10, "tv", 25, 8.5), // prefix, more popular
            new(3, "Fate Apocrypha", null, null, 20, "tv", 25, 7.0), // prefix, less popular
            new(4, "Heaven's Fate", null, null, 5, "tv", 12, 6.5), // substring only, most popular overall
            new(5, "Strange Fate Tales", null, null, 100, "tv", 12, 6.0), // substring only
        };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("Fate", "relevance", offset: 0, limit: 50);

        // Band membership (exact > prefix > substring) dominates popularity —
        // id 4 is the most popular of all five but still ranks after the
        // exact and prefix bands, not ahead of them.
        Assert.Equal([1, 2, 3, 4, 5], page.Items.Select(i => i.AnimeId));
    }

    [Fact]
    public async Task SearchPageAsync_FallbackNonRelevanceSortsOrderByMalScore()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection>
        {
            new(1, "Fate Zero", null, null, 1, "tv", 25, 7.0),
            new(2, "Fate Apocrypha", null, null, 2, "tv", 25, 9.0),
            new(3, "Fate Stay Night", null, null, 3, "tv", 24, 8.0),
        };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("Fate", "malScore", offset: 0, limit: 50);

        Assert.Equal([2, 3, 1], page.Items.Select(i => i.AnimeId));
    }

    [Fact]
    public async Task SearchPageAsync_SeriesStillRideAlongUnderRelevanceInFallback()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 301, rootTitle: "Fate Series One", rootPopularityRank: 1);
        await db.SaveChangesAsync();

        var fallback = new List<AnimeSearchFallbackProjection> { new(500, "Fate Anime", null, null, 1, "tv", 24, 7.5) };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("fate", "relevance", offset: 0, limit: 50);

        Assert.True(page.MalSearchFailed);
        Assert.Single(page.Series);
        Assert.Equal(301, page.Series[0].SeriesId);
    }

    // --- 8.4 Background series build trigger ---

    [Fact]
    public async Task SearchAsync_EnqueuesTopMatchWhenItHasNoStoredSeries()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(500, "Gundam Unicorn", null, null, 1) };
        var trigger = new FakeSeriesBuildTrigger();
        var service = CreateService(db, localIndex, trigger: trigger);

        var results = await service.SearchAsync("gundam", limit: 5, includeLive: true);

        Assert.Equal([500], trigger.Enqueued);
        Assert.Single(results); // scheduling never alters the returned results
    }

    [Fact]
    public async Task SearchAsync_SkipsEnqueueWhenTopMatchAlreadyHasStoredSeries()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 500, rootTitle: "Gundam Unicorn", rootPopularityRank: 1);
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(500, "Gundam Unicorn", null, null, 1) };
        var trigger = new FakeSeriesBuildTrigger();
        var service = CreateService(db, localIndex, trigger: trigger);

        await service.SearchAsync("gundam", limit: 5, includeLive: true);

        Assert.Empty(trigger.Enqueued);
    }

    [Fact]
    public async Task SearchAsync_SkipsEnqueueForQueriesShorterThanThreeCharacters()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(500, "Gundam Unicorn", null, null, 1) };
        var trigger = new FakeSeriesBuildTrigger();
        var service = CreateService(db, localIndex, trigger: trigger);

        await service.SearchAsync("gu", limit: 5, includeLive: true);

        Assert.Empty(trigger.Enqueued);
    }

    [Fact]
    public async Task SearchAsync_DedupesRepeatedEnqueuesAndNeverThrows()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(500, "Gundam Unicorn", null, null, 1) };
        var trigger = new SeriesBuildTrigger(); // the real dedupe implementation, not the fake
        var service = CreateService(db, localIndex, trigger: trigger);

        for (var i = 0; i < 5; i++)
            await service.SearchAsync("gundam", limit: 5, includeLive: true); // repeated "keystrokes" of the same query

        using var firstWait = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        Assert.Equal(500, await trigger.WaitAsync(firstWait.Token));

        using var secondWait = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => trigger.WaitAsync(secondWait.Token));
    }

    // --- Cache-only stage (design.md D1/D9, tasks.md 1.7) ---

    [Fact]
    public async Task SearchAsync_CacheOnlyStageOmitsMalMatchesButBandsLocalMatchesLikeTheMergedStage()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Attack on Titan", null, null, 1),
            new(2, "Attack on Titan: Junior High", null, null, 50),
        };
        // MAL-only: would rank first by relevance index if it were merged in.
        var malResults = new List<MalAnimeListEdge> { MalEdge(999, "Attack on Titania", 0) };
        var service = CreateService(db, localIndex, malResults: malResults);

        var results = await service.SearchAsync("attack", limit: 5, includeLive: false);

        // Same exact/prefix/popularity banding as the merged stage, over the
        // local index alone — the MAL-only match never appears.
        Assert.Equal([1, 2], results.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_CacheOnlyStageStillLeadsWithStoredSeriesCappedAtTwo()
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Gundam Series One", rootPopularityRank: 1);
        AddSeries(db, rootAnimeId: 202, rootTitle: "Gundam Series Two", rootPopularityRank: 50);
        AddSeries(db, rootAnimeId: 203, rootTitle: "Gundam Series Three", rootPopularityRank: 100);
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Gundam A", null, null, 10),
            new(2, "Gundam B", null, null, 20),
            new(3, "Gundam C", null, null, 30),
            new(4, "Gundam D", null, null, 40),
            new(5, "Gundam E", null, null, 60),
        };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("gundam", limit: 5, includeLive: false);

        Assert.Equal(5, results.Count);
        Assert.Equal(["series", "series", "anime", "anime", "anime"], results.Select(r => r.Kind));
        Assert.Equal([201, 202], results.Where(r => r.Kind == "series").Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_CacheOnlyStageSchedulesNoSeriesBuild()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(500, "Gundam Unicorn", null, null, 1) };
        var trigger = new FakeSeriesBuildTrigger();
        var service = CreateService(db, localIndex, trigger: trigger);

        await service.SearchAsync("gundam", limit: 5, includeLive: false);

        Assert.Empty(trigger.Enqueued);
    }

    [Fact]
    public async Task SearchAsync_CacheOnlyStageMakesNoLiveRequest()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(1, "Naruto", null, null, 1) };
        var malClient = new FakeMalClient(searchResults: [], throwIfCalled: true);
        var service = CreateService(db, localIndex, malClient: malClient);

        var results = await service.SearchAsync("naruto", limit: 5, includeLive: false);

        Assert.Single(results);
        Assert.Equal(0, malClient.CallCount);
    }

    [Fact]
    public async Task SearchAsync_AndSearchPageAsync_AskMalForTheSameCandidateCount()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var malClient = new FakeMalClient(searchResults: []);
        var service = CreateService(db, malClient: malClient);

        await service.SearchAsync("naruto", limit: 5, includeLive: true);
        var dropdownLimit = malClient.LastLimit;

        await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);
        var pageLimit = malClient.LastLimit;

        Assert.NotNull(dropdownLimit);
        Assert.Equal(dropdownLimit, pageLimit);
    }

    // --- Live search cache (design.md D6-D8, tasks.md 2.5) ---

    [Fact]
    public async Task SearchAsync_AndSearchPageAsync_ShareOneCachedMalCallForTheSameQuery()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var malClient = new FakeMalClient(searchResults: []);
        var cache = new MalSearchCache();
        var service = CreateService(db, malClient: malClient, malSearchCache: cache);

        await service.SearchAsync("naruto", limit: 5, includeLive: true);
        await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal(1, malClient.CallCount);
    }

    [Fact]
    public async Task SearchPageAsync_AFailedLiveSearchIsRetriedRatherThanRemembered()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var malClient = new FakeMalClient(searchResults: [], fails: true);
        var cache = new MalSearchCache();
        var service = CreateService(db, malClient: malClient, malSearchCache: cache);

        await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);
        await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal(2, malClient.CallCount);
    }

    // --- The results page's pictures (improve-search-page design.md D1, task 1.2) ---

    private static MalAnimeListEdge MalEdgeWithPicture(int id, string title, int index, string? medium, string? large) =>
        new()
        {
            Node = new MalAnimeNode
            {
                Id = id, Title = title, Popularity = 100 + index,
                MainPicture = new MalMainPicture { Medium = medium, Large = large },
            },
        };

    [Fact]
    public async Task SearchPageAsync_AnUnsavedAnimeShowsMalsLargePicture()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(db, malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal("l.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Theory]
    [InlineData(null, "m.jpg", "m.jpg")] // no large one: the medium one
    [InlineData("l.jpg", null, "l.jpg")]
    [InlineData(null, null, null)]       // a picture object holding neither
    public async Task SearchPageAsync_AMissingLargePictureFallsBackToMedium(string? large, string? medium, string? expected)
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(db, malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium, large)]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal(expected, Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchPageAsync_AnAnimeMalSentNoPictureObjectForHasNoPicture()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(db, malResults: [MalEdge(1, "Naruto", 0)]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Null(Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchPageAsync_ASavedAnimeShowsItsStoredPictureNotTheLiveOne()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(
            db,
            localIndex: [new AnimeTitleProjection(1, "Naruto", null, "stored.jpg", 5)],
            malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal("stored.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchPageAsync_ASavedAnimeShowsThePictureIChose()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Naruto", MalPictureUrl = "mal.jpg", SelectedPictureUrl = "chosen.jpg" };
        anime.ResolvePictureUrl();
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();

        // The real index over the same data, so "the picture the app displays" is what the
        // app's own projection reads, not a value written straight into a fake.
        var service = CreateService(
            db,
            searchIndex: new AnimeSearchIndexCache(new FakeScopeFactory(db)),
            malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal("chosen.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchPageAsync_ASavedAnimeWithNoChosenPictureShowsTheOneItStored()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Naruto", MalPictureUrl = "mal.jpg" };
        anime.ResolvePictureUrl();
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();

        var service = CreateService(
            db,
            searchIndex: new AnimeSearchIndexCache(new FakeScopeFactory(db)),
            malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal("mal.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchPageAsync_ASavedAnimeWithNoStoredPictureKeepsMalsLargeOne()
    {
        // Saved with no picture at all (MAL had none when it was stored): the live search's
        // large one is better than a blank, as the dropdown's merge already treats it.
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(
            db,
            localIndex: [new AnimeTitleProjection(1, "Naruto", null, null, 5)],
            malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.Equal("l.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Theory]
    [InlineData("relevance", new[] { 10, 20, 30 })]
    [InlineData("popularity", new[] { 30, 20, 10 })]
    public async Task SearchPageAsync_OnlyThePictureIsTakenFromStorage(string sortKey, int[] expectedOrder)
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        // MAL's answer, in MAL's order. Anime 20 is also saved, and its stored copy disagrees
        // about everything: title, English title, popularity and picture.
        var malResults = new List<MalAnimeListEdge>
        {
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 10, Title = "Live Ten", AlternativeTitles = new MalAlternativeTitles { En = "Live Ten EN" },
                    MainPicture = new MalMainPicture { Large = "l10.jpg" },
                    Mean = 8.1, NumEpisodes = 24, MediaType = "tv", Popularity = 300,
                },
            },
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 20, Title = "Live Twenty", AlternativeTitles = new MalAlternativeTitles { En = "Live Twenty EN" },
                    MainPicture = new MalMainPicture { Large = "l20.jpg" },
                    Mean = 7.7, NumEpisodes = 12, MediaType = "ova", Popularity = 200,
                },
            },
            new()
            {
                Node = new MalAnimeNode
                {
                    Id = 30, Title = "Live Thirty", MainPicture = new MalMainPicture { Large = "l30.jpg" },
                    Mean = 6.5, NumEpisodes = 0, MediaType = "movie", Popularity = 100,
                },
            },
        };
        var service = CreateService(
            db,
            localIndex: [new AnimeTitleProjection(20, "Stored Twenty", "Stored Twenty EN", "stored20.jpg", 1)],
            malResults: malResults);

        var page = await service.SearchPageAsync("live", sortKey, offset: 0, limit: 50);

        Assert.Equal(expectedOrder, page.Items.Select(i => i.AnimeId));
        var twenty = page.Items.Single(i => i.AnimeId == 20);
        Assert.Equal("stored20.jpg", twenty.PictureUrl);
        Assert.Equal("Live Twenty", twenty.Title);
        Assert.Equal("Live Twenty EN", twenty.EnglishTitle);
        Assert.Equal(7.7, twenty.MalScore);
        Assert.Equal(12, twenty.TotalEpisodes);
        Assert.Equal("ova", twenty.MediaType);
        Assert.Equal(200, twenty.PopularityRank);
        Assert.Equal("l10.jpg", page.Items.Single(i => i.AnimeId == 10).PictureUrl);
        Assert.Equal("l30.jpg", page.Items.Single(i => i.AnimeId == 30).PictureUrl);
        Assert.Null(page.Items.Single(i => i.AnimeId == 30).TotalEpisodes);
    }

    [Fact]
    public async Task SearchPageAsync_TheLocalFallbackStillShowsStoredPictures()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var fallback = new List<AnimeSearchFallbackProjection> { new(1, "Naruto", null, "stored.jpg", 1, "tv", 220, 8.0) };
        var service = CreateService(db, fallbackIndex: fallback, malFails: true);

        var page = await service.SearchPageAsync("naruto", "relevance", offset: 0, limit: 50);

        Assert.True(page.MalSearchFailed);
        Assert.Equal("stored.jpg", Assert.Single(page.Items).PictureUrl);
    }

    [Fact]
    public async Task SearchAsync_TheDropdownStillTakesTheSmallPicture()
    {
        // Its thumbnails are 28px wide, so the medium picture is enough there (proposal).
        using var db = CreateDb();
        await db.SaveChangesAsync();
        var service = CreateService(db, malResults: [MalEdgeWithPicture(1, "Naruto", 0, medium: "m.jpg", large: "l.jpg")]);

        var results = await service.SearchAsync("naruto", limit: 5, includeLive: true);

        Assert.Equal("m.jpg", Assert.Single(results).PictureUrl);
    }

    // --- Normalized matching (design.md D1-D3, tasks.md 1.7) ---

    [Fact]
    public async Task SearchAsync_SpacingIsIgnored()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(1, "Fullmetal Alchemist", null, null, 1) };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("full metal", limit: 5, includeLive: true);

        Assert.Single(results);
        Assert.Equal(1, results[0].Id);
    }

    [Fact]
    public async Task SearchAsync_PunctuationIsIgnoredForSpacedAndUnspacedQueries()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(1, "Re:ZERO -Starting Life in Another World-", null, null, 1) };
        var service = CreateService(db, localIndex);

        var reZero = await service.SearchAsync("re zero", limit: 5, includeLive: true);
        var rezero = await service.SearchAsync("rezero", limit: 5, includeLive: true);

        Assert.Single(reZero);
        Assert.Single(rezero);
    }

    [Fact]
    public async Task SearchAsync_AccentsMatchTheirUnaccentedSpellingBothWays()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(1, "Kimi ni Todoke: Yūki no Ippo", null, null, 1) };
        var service = CreateService(db, localIndex);

        var unaccentedQuery = await service.SearchAsync("Yuki no Ippo", limit: 5, includeLive: true);

        Assert.Single(unaccentedQuery);

        var accentedIndex = new List<AnimeTitleProjection> { new(1, "Yuki no Ippo", null, null, 1) };
        var accentedService = CreateService(db, accentedIndex);
        var accentedQuery = await accentedService.SearchAsync("Yūki no Ippo", limit: 5, includeLive: true);

        Assert.Single(accentedQuery);
    }

    [Fact]
    public async Task SearchAsync_QuotedQueryMatchesUnderNormalizationButNotASubstringTitle()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Fullmetal Alchemist", null, null, 1),
            new(2, "Fullmetal Alchemist: Brotherhood", null, null, 2),
        };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("\"fullmetal alchemist\"", limit: 5, includeLive: true);

        Assert.Single(results);
        Assert.Equal(1, results[0].Id);
    }

    [Fact]
    public async Task SearchAsync_PunctuationOnlyQueryReturnsNoResults()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection> { new(1, "Fullmetal Alchemist", null, null, 1) };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("!!!", limit: 5, includeLive: true);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_PrefixMatchesStillLeadContainsMatchesUnderNormalization()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var localIndex = new List<AnimeTitleProjection>
        {
            new(1, "Kaguya-sama: Love is War", null, null, 1), // prefix once de-punctuated
            new(2, "Petition for Kaguya-sama's Happiness", null, null, 2), // contains only
        };
        var service = CreateService(db, localIndex);

        var results = await service.SearchAsync("kaguya sama", limit: 5, includeLive: true);

        Assert.Equal([1, 2], results.Select(r => r.Id));
    }

    // --- Studios in search (add-studio-pages task 3.2, design.md D9) ---

    private static AnimeTitleProjection Credited(int id, string title, params string[] studios) =>
        new(id, title, null, null, id, studios.ToList());

    private static AnimeSearchResultDto StudioRow(List<AnimeSearchResultDto> rows)
    {
        var studio = rows[0];
        Assert.Equal("studio", studio.Kind);
        Assert.Single(rows, r => r.Kind == "studio");
        return studio;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchAsync_MappaPutsTheStudioFirstInBothStages(bool includeLive)
    {
        using var db = CreateDb();
        var index = new List<AnimeTitleProjection>
        {
            Credited(1, "Jujutsu Kaisen", "MAPPA"),
            Credited(2, "Chainsaw Man", "MAPPA"),
            Credited(3, "Mappa Monogatari", "Studio X"),
        };
        var service = CreateService(db, localIndex: index);

        var rows = await service.SearchAsync("mappa", limit: 5, includeLive: includeLive, includeStudios: true);

        var studio = StudioRow(rows);
        Assert.Equal("MAPPA", studio.Name);
        Assert.Equal(2, studio.AnimeCount);
        Assert.Equal([3], rows.Skip(1).Select(r => r.Id)); // the anime whose title matches, after it
    }

    [Fact]
    public async Task SearchAsync_DeenFindsStudioDeenByContains()
    {
        using var db = CreateDb();
        var service = CreateService(db, localIndex: [Credited(1, "Rurouni Kenshin", "Studio Deen")]);

        var rows = await service.SearchAsync("deen", limit: 5, includeLive: false, includeStudios: true);

        Assert.Equal("Studio Deen", StudioRow(rows).Name);
    }

    [Fact]
    public async Task SearchAsync_AQuotedQueryMatchesOnlyAnExactStudioName()
    {
        using var db = CreateDb();
        var index = new List<AnimeTitleProjection>
        {
            Credited(1, "Cowboy Bebop", "Bones"),
            Credited(2, "Wolf's Rain", "Bones Film"),
            Credited(3, "Space Dandy", "Bones Film"),
        };
        var service = CreateService(db, localIndex: index);

        Assert.Equal("Bones", StudioRow(await service.SearchAsync("\"bones\"", limit: 5, includeLive: false, includeStudios: true)).Name);
        Assert.Equal("Bones Film", StudioRow(await service.SearchAsync("\"Bones-Film\"", limit: 5, includeLive: false, includeStudios: true)).Name);
        Assert.DoesNotContain(await service.SearchAsync("\"bone\"", limit: 5, includeLive: false, includeStudios: true), r => r.Kind == "studio");
        // Unquoted, both start with it, and the one more stored anime credit wins.
        Assert.Equal("Bones Film", StudioRow(await service.SearchAsync("bone", limit: 5, includeLive: false, includeStudios: true)).Name);
    }

    [Fact]
    public async Task SearchAsync_OfTwoPrefixMatchesTheOneMoreStoredAnimeCreditWinsThenTheName()
    {
        using var db = CreateDb();
        var index = new List<AnimeTitleProjection>
        {
            Credited(1, "One", "Studio A1"),
            Credited(2, "Two", "Studio A1"),
            Credited(3, "Three", "Studio A2"),
            Credited(4, "Four", "Studio A2"),
            Credited(5, "Five", "Studio A2"),
            Credited(6, "Six", "Studio Bb"),
            Credited(7, "Seven", "studio ba"),
            // A starts-with match beats a contains match, however many anime the second has.
            Credited(8, "Eight", "Anim Works"),
            Credited(9, "Nine", "Big Anim"),
            Credited(10, "Ten", "Big Anim"),
            Credited(11, "Eleven", "Big Anim"),
        };
        var service = CreateService(db, localIndex: index);

        Assert.Equal("Studio A2", StudioRow(await service.SearchAsync("studio a", limit: 5, includeLive: false, includeStudios: true)).Name);
        Assert.Equal("studio ba", StudioRow(await service.SearchAsync("studio b", limit: 5, includeLive: false, includeStudios: true)).Name);
        Assert.Equal("Anim Works", StudioRow(await service.SearchAsync("anim", limit: 5, includeLive: false, includeStudios: true)).Name);
    }

    [Theory]
    [InlineData("studio")]
    [InlineData("deen")]
    [InlineData("a1")]
    [InlineData("\"bones\"")]
    public async Task SearchAsync_TheSuggestedStudioIsTheFirstOfTheStudiosResults(string query)
    {
        using var db = CreateDb();
        var index = new List<AnimeTitleProjection>
        {
            Credited(1, "One", "Studio Deen", "A-1 Pictures"),
            Credited(2, "Two", "Studio Pierrot", "Bones Film"),
            Credited(3, "Three", "Studio Pierrot", "Bones"),
            Credited(4, "Four", "Deen Works", "Bones Film"),
        };

        var suggested = StudioRow(await CreateService(db, localIndex: index).SearchAsync(query, limit: 5, includeLive: false, includeStudios: true));
        var first = (await new StudioSearchService(new FakeAnimeSearchIndex(index)).SearchAsync(query, limit: 200, hideHentai: true))[0];

        Assert.Equal((first.Name, first.AnimeCount), (suggested.Name!, suggested.AnimeCount!.Value));
    }

    [Fact]
    public async Task SearchAsync_ANameNothingStoredCreditsIsNeverSuggested()
    {
        using var db = CreateDb();
        var index = new List<AnimeTitleProjection>
        {
            new(1, "Mappa Monogatari", null, null, 1), // studios never given
            Credited(2, "Cowboy Bebop", "Sunrise"),
            Credited(3, "Nothing Credited"), // MyAnimeList credits none
        };
        var service = CreateService(db, localIndex: index);

        var rows = await service.SearchAsync("mappa", limit: 5, includeLive: false, includeStudios: true);

        Assert.DoesNotContain(rows, r => r.Kind == "studio");
        Assert.Equal([1], rows.Select(r => r.Id));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public async Task SearchAsync_AStudioSeriesAndAnimeShareTheFiveRows(bool includeLive, int seriesCount)
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Mappa Saga One", rootPopularityRank: 1);
        if (seriesCount == 2)
            AddSeries(db, rootAnimeId: 202, rootTitle: "Mappa Saga Two", rootPopularityRank: 2);
        await db.SaveChangesAsync();
        var index = Enumerable.Range(1, 8).Select(i => Credited(i, $"Mappa Title {i}", "MAPPA")).ToList();
        var service = CreateService(db, localIndex: index);

        var rows = await service.SearchAsync("mappa", limit: 5, includeLive: includeLive, includeStudios: true);

        Assert.Equal(5, rows.Count);
        Assert.Equal("studio", rows[0].Kind);
        Assert.Equal(8, rows[0].AnimeCount);
        Assert.Equal(Enumerable.Repeat("series", seriesCount), rows.Skip(1).Take(seriesCount).Select(r => r.Kind));
        Assert.All(rows.Skip(1 + seriesCount), r => Assert.Equal("anime", r.Kind));
    }

    [Theory]
    [InlineData("mappa")]
    [InlineData("deen")]
    [InlineData("\"bones\"")]
    [InlineData("title")]
    public async Task SearchAsync_WithoutStudiosTheRowsAreWhatTheyWere(string query)
    {
        using var db = CreateDb();
        AddSeries(db, rootAnimeId: 201, rootTitle: "Mappa Saga", rootPopularityRank: 1);
        await db.SaveChangesAsync();
        List<AnimeTitleProjection> withStudios =
        [
            Credited(1, "Mappa Title", "MAPPA"),
            Credited(2, "Deen Title", "Studio Deen"),
            Credited(3, "Bones", "Bones"),
            Credited(4, "Another Title", "MAPPA", "Bones"),
        ];
        // The same anime as the index held before it carried studios.
        var withoutStudios = withStudios.Select(r => r with { Studios = null }).ToList();

        var before = await CreateService(db, localIndex: withoutStudios).SearchAsync(query, limit: 5, includeLive: true);
        var notAsked = await CreateService(db, localIndex: withStudios).SearchAsync(query, limit: 5, includeLive: true);
        var askedNot = await CreateService(db, localIndex: withStudios).SearchAsync(query, limit: 5, includeLive: true, includeStudios: false);
        var localNotAsked = await CreateService(db, localIndex: withStudios).SearchAsync(query, limit: 5, includeLive: false);

        Assert.NotEmpty(before);
        Assert.Equal(before, notAsked);
        Assert.Equal(before, askedNot);
        Assert.Equal(before, localNotAsked);
        Assert.DoesNotContain(notAsked, r => r.Kind == "studio" || r.Name is not null || r.AnimeCount is not null);
    }

    [Fact]
    public async Task SearchAsync_AStudioStoredAfterAnInvalidateIsSuggestedOnTheNextQuery()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Cowboy Bebop", Studios = ["Sunrise"] });
        await db.SaveChangesAsync();
        var searchIndex = new AnimeSearchIndexCache(new FakeScopeFactory(db));
        var service = CreateService(db, searchIndex: searchIndex);

        Assert.DoesNotContain(await service.SearchAsync("mappa", limit: 5, includeLive: false, includeStudios: true), r => r.Kind == "studio");

        // A listing gives a stored anime its studios.
        var stored = await db.AnimeMetadata.SingleAsync(a => a.Id == 1);
        stored.Studios = ["Sunrise", "MAPPA"];
        await db.SaveChangesAsync();

        // Not before the write is announced: the index answers from its generation.
        Assert.DoesNotContain(await service.SearchAsync("mappa", limit: 5, includeLive: false, includeStudios: true), r => r.Kind == "studio");

        searchIndex.Invalidate();

        var studio = StudioRow(await service.SearchAsync("mappa", limit: 5, includeLive: false, includeStudios: true));
        Assert.Equal("MAPPA", studio.Name);
        Assert.Equal(1, studio.AnimeCount);
    }

    // --- cache-type-ahead-search-index tasks.md 6.3: a real writer, the real cache and the real search path together ---

    [Fact]
    public async Task SearchAsync_AnAnimeASeasonBrowseJustCachedIsMatchableOnTheNextSearch()
    {
        using var db = CreateDb();
        await db.SaveChangesAsync();

        var searchIndex = new AnimeSearchIndexCache(new FakeScopeFactory(db));
        var searchService = CreateService(db, searchIndex: searchIndex);

        var beforeBrowse = await searchService.SearchAsync("gundam unicorn", limit: 5, includeLive: false);
        Assert.Empty(beforeBrowse);

        var seasonEdge = new MalAnimeListEdge
        {
            Node = new MalAnimeNode
            {
                Id = 1,
                Title = "Gundam Unicorn",
                MediaType = "tv",
                StartSeason = new MalStartSeason { Year = 2027, Season = "winter" },
            },
        };
        var seasonService = new SeasonBrowseService(
            db,
            new SeasonFakeMalClient([seasonEdge]),
            new AnimeMetadataChangeDetector(db, new AnimeUpdateRecorder(db, new AnimeUpdateRelevance(db, new RelationResolver(db))), new SeriesBuildTrigger(), ScoreRecorderTestKit.Create(db)),
            new SeasonRepository(db),
            new FakeBroadcastLocalTimeConverter(),
            new RefreshGate(),
            searchIndex,
            NullLogger<SeasonBrowseService>.Instance);
        await seasonService.RefreshAsync(2027, "winter");

        var afterBrowse = await searchService.SearchAsync("gundam unicorn", limit: 5, includeLive: false);
        Assert.Single(afterBrowse);
        Assert.Equal(1, afterBrowse[0].Id);
    }

    private sealed class SeasonFakeMalClient(List<MalAnimeListEdge> edges) : IMalClient
    {
        public Task<List<MalAnimeListEdge>?> GetFullSeasonAsync(int year, string season, string? sort = null, CancellationToken ct = default) =>
            Task.FromResult<List<MalAnimeListEdge>?>(edges);

        public Task<MalPagedResponse<MalAnimeListEdge>> SearchAnimeAsync(string query, int limit = 5, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalAnimeListEdge>> GetSeasonAsync(int year, string season, int limit = 100, int offset = 0, string? sort = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalAnimeListEdge>> GetRankingAsync(string rankingType = "all", int limit = 100, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalAnimeNode> GetAnimeDetailsAsync(int animeId, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalPagedResponse<MalUserAnimeListEdge>> GetUserAnimeListAsync(string? status = null, int limit = 100, int offset = 0, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<MalUserAnimeListEdge>> GetFullUserAnimeListAsync(Action<int>? onPageRead = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalListStatus> UpdateMyListStatusAsync(int animeId, MalListStatusUpdate update, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task DeleteMyListStatusAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MalListStatus?> GetMyListStatusAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeBroadcastLocalTimeConverter : IBroadcastLocalTimeConverter
    {
        public DateOnly GetStartOfWeek(DateOnly referenceDate) => referenceDate;
        public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateOnly.FromDateTime(instantUtc.UtcDateTime);
        public TimeOnly GetLocalTime(DateTimeOffset instantUtc) => TimeOnly.FromDateTime(instantUtc.UtcDateTime);
        public DateTimeOffset LocalMidnightUtc(DateOnly localDate) => new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc) =>
            (jstDayOfWeek, jstTime);
    }

    // Backs the real AnimeSearchIndexCache with the same in-memory context
    // the writer and the search service both use, the same pattern
    // AnimeSearchIndexCacheTests uses (design.md D1: a singleton resolves its
    // scoped repository per rebuild rather than holding it).
    private sealed class FakeScopeFactory(AnimeTrackerDbContext db) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new FakeScope(db);
    }

    private sealed class FakeScope(AnimeTrackerDbContext db) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new FakeServiceProvider(db);
        public void Dispose() { }
    }

    private sealed class FakeServiceProvider(AnimeTrackerDbContext db) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IAnimeMetadataRepository) ? new AnimeMetadataRepository(db) : null;
    }
}
