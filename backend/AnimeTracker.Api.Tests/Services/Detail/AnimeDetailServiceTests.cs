using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Detail;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.IdMapping;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.Compare;
using AnimeTracker.Api.Tests.Services.ScoreHistory;

namespace AnimeTracker.Api.Tests.Services.Detail;

// AnimeDetailService.NeedsFullDetailFetch (metadata-refresh spec, tasks
// 2.8-2.10/8.4/8.13): a plain TTL comparison against RefreshTiers, replacing
// the old Genres/RelatedAnime-count completeness markers and dated migration
// cutoffs; and the RefreshFailed flag for a live fetch that throws.
public class AnimeDetailServiceTests
{
    // A fixed instant standing for "already full-detail fetched at this
    // point" — every boundary below is expressed relative to UtcNow at test
    // run time, not to this constant.
    private static readonly TimeSpan Buffer = TimeSpan.FromHours(2);

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    // The TMDB service defaults to one with no key, which makes no request and
    // reports nothing due — so the tests below that are not about TMDB never
    // see it. The ones that are pass their own, over the same db.
    private static AnimeDetailService CreateService(
        AnimeTrackerDbContext db, FakeMetadataRefreshService refreshService, ITmdbArtworkService? tmdb = null,
        ICustomIdMappings? custom = null, IAnimeThemesReads? themes = null, IAnimeRankingService? ranking = null) =>
        new(
            new AnimeMetadataRepository(db),
            refreshService,
            new FakeEpisodeScheduleService(),
            new FakeAiringWatchStatusService(),
            new RelationResolver(db),
            db,
            new RefreshGate(),
            tmdb ?? ArtworkService(db, new FakeTmdbClient(), apiKey: "", custom: custom),
            TestIdMappings.Resolver(db, custom),
            ScoreHistoryServiceTestKit.Create(db),
            themes ?? AnimeThemesReadsTestKit.Create(db),
            ranking ?? new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            NullLogger<AnimeDetailService>.Instance);

    private static AnimeMetadata Anime(
        int id, DateTimeOffset lastSyncedAt, string? airingStatus = "finished_airing", DateOnly? airedTo = null) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        AiringStatus = airingStatus,
        AiredTo = airedTo,
        LastSyncedAt = lastSyncedAt,
    };

    // --- 8.4: tier TTL matrix ---

    [Fact]
    public async Task GetDetailAsync_NeverFetched_AlwaysRefetches()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, default));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls);
    }

    // add-compare-stats task 2.3 (metadata-refresh "Still never fully fetched"): the compare
    // page's fetch fills a listing-only anime's genres, studios and episode length, and the
    // anime's first detail-page visit still makes its full-detail fetch.
    [Fact]
    public async Task GetDetailAsync_AnAnimeTheComparePageFetchedForItsDetailsIsStillFetchedInFull()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(CompareTestKit.ListingRow(CompareTestKit.ListingNode(1)));
        await db.SaveChangesAsync();
        var compareMal = new CompareTestKit.FakeMal();
        var compared = await CompareTestKit.Service(db, compareMal).FetchAsync(1);
        Assert.Equal([1], compareMal.Calls);
        Assert.True(compared!.HasDetails);
        Assert.NotEmpty(compared.Genres);

        var refresh = new FakeMetadataRefreshService(db);
        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Equal([1], refresh.Calls);
    }

    // add-studio-pages task 1.3 (design.md D2): a listing now stores the anime's studios, and the
    // anime still counts as never fully fetched, so its detail page's first visit fetches in full.
    [Fact]
    public async Task GetDetailAsync_AListingOnlyAnimeHoldingItsStudiosIsStillFetchedInFull()
    {
        using var db = CreateDb();
        var node = CompareTestKit.ListingNode(1);
        node.Studios = [new AnimeTracker.Api.Services.Mal.Dto.MalStudio { Id = 569, Name = "MAPPA" }];
        var row = CompareTestKit.ListingRow(node);
        Assert.Equal(["MAPPA"], row.Studios);
        Assert.Equal(default, row.LastSyncedAt);
        db.AnimeMetadata.Add(row);
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Equal([1], refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AiringTier_JustInsideTtlServesCache()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(1) + Buffer, airingStatus: "currently_airing"));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AiringTier_JustOutsideTtlRefetches()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(1) - Buffer, airingStatus: "currently_airing"));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_RecentlyFinishedTier_JustInsideTtlServesCache()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-6); // within 1 year -> 3-day tier
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(3) + Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_RecentlyFinishedTier_JustOutsideTtlRefetches()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-6);
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(3) - Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AgingTier_JustInsideTtlServesCache()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddYears(-1).AddMonths(-6); // 1-2 years -> 14-day tier
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(14) + Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AgingTier_JustOutsideTtlRefetches()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddYears(-1).AddMonths(-6);
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(14) - Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_StaleTier_JustInsideTtlServesCache()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddYears(-3); // older than 2 years -> 28-day tier
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(28) + Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_StaleTier_JustOutsideTtlRefetches()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddYears(-3);
        db.AnimeMetadata.Add(Anime(1, now - TimeSpan.FromDays(28) - Buffer, airedTo: airedTo));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls);
    }

    // Regression guard for the 130 live rows (e.g. 27775, 48556) stuck behind
    // the old Genres/RelatedAnime-count completeness proxy: a row that
    // genuinely has genres and zero relations must not be treated as
    // incomplete and refetched on every visit.
    [Fact]
    public async Task GetDetailAsync_GenresPresentButGenuinelyZeroRelations_DoesNotRefetchWithinTier()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var airedTo = DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-6);
        var anime = Anime(1, now - TimeSpan.FromDays(1), airedTo: airedTo);
        anime.Genres = ["Drama"];
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Empty(refresh.Calls);
    }

    // --- Studios: every stored studio reaches the response; none reads as an empty list ---

    [Fact]
    public async Task GetDetailAsync_ReportsEveryStoredStudioInOrder()
    {
        using var db = CreateDb();
        var anime = Anime(1, DateTimeOffset.UtcNow - TimeSpan.FromDays(1));
        anime.Studios = ["Bones", "Aniplex"];
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.Equal(["Bones", "Aniplex"], detail.Studios);
    }

    [Fact]
    public async Task GetDetailAsync_ReportsAnEmptyListWhenNoStudiosAreStored()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow - TimeSpan.FromDays(1)));
        await db.SaveChangesAsync();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.Empty(detail.Studios);
    }

    // --- 8.13: RefreshFailed ---

    [Fact]
    public async Task GetDetailAsync_LiveFetchThrows_FlagsRefreshFailedButStillServesCachedData()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Cached Title", LastSyncedAt = default });
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db, throwOnRefresh: true);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.True(detail.RefreshFailed);
        Assert.Equal("Cached Title", detail.Title);
    }

    [Fact]
    public async Task GetDetailAsync_SuccessfulFetch_DoesNotFlagRefreshFailed()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, default));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.False(detail.RefreshFailed);
    }

    [Fact]
    public async Task GetDetailAsync_FailedFetchLeavesLastSyncedAtUntouchedSoTheNextReadRetries()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, default));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db, throwOnRefresh: true);
        var service = CreateService(db, refresh);

        await service.GetDetailAsync(1);
        await service.GetDetailAsync(1);

        Assert.Equal(2, refresh.Calls.Count);
    }

    // --- 4.4: PicturesFetchPending ---

    [Fact]
    public async Task GetDetailAsync_MyListAnimeWithNoPictureSetAndFreshDetail_FlagsPicturesFetchPending()
    {
        using var db = CreateDb();
        var anime = Anime(1, DateTimeOffset.UtcNow); // fresh enough to skip the live fetch
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.True(detail.PicturesFetchPending);
        Assert.Empty(refresh.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_LiveFetchSuppliesPictures_ClearsPicturesFetchPending()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, default)); // never fetched -> triggers the live fetch
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1 });
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db, setsPicturesSyncedAt: true);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.False(detail.PicturesFetchPending);
    }

    [Fact]
    public async Task GetDetailAsync_AnimeWithNoEntry_NeverFlagsPicturesFetchPending()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.False(detail.PicturesFetchPending);
    }

    [Fact]
    public async Task GetDetailAsync_DtoCarriesStoredPictureSetAndMalMainPicture()
    {
        using var db = CreateDb();
        var anime = Anime(1, DateTimeOffset.UtcNow);
        anime.MalPictureUrl = "https://mal/main.jpg";
        anime.PictureUrls = ["https://mal/p1.jpg", "https://mal/p2.jpg"];
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Equal("https://mal/main.jpg", detail.MalPictureUrl);
        Assert.Equal(["https://mal/p1.jpg", "https://mal/p2.jpg"], detail.PictureUrls);
    }

    [Fact]
    public async Task GetDetailAsync_DtoCarriesNullSelectedPictureUrlForAnAnimeWithNoChoice()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Null(detail.SelectedPictureUrl);
    }

    [Fact]
    public async Task GetDetailAsync_DtoCarriesTheChosenPictureUrlForAnAnimeWithAChoice()
    {
        using var db = CreateDb();
        var anime = Anime(1, DateTimeOffset.UtcNow);
        anime.SelectedPictureUrl = "https://mal/chosen.jpg";
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db);

        var detail = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Equal("https://mal/chosen.jpg", detail.SelectedPictureUrl);
    }

    // --- 7.4: ImdbIds, Tmdb, TmdbFetchPending (anime-detail "The detail response
    // carries the anime's TMDB pictures and asks for a TMDB fetch when one is
    // due") ---

    // Anime 1: mapped to TV 1429 season 3, with a fresh detail so a read never
    // live-fetches it from MAL.
    private static void AddMappedAnime(AnimeTrackerDbContext db, bool inMyList = true, string[]? imdbIds = null) =>
        AddAnime(db, 1, inMyList, tvId: 1429, season: 3, imdbIds: imdbIds).LastSyncedAt = DateTimeOffset.UtcNow;

    [Fact]
    public async Task GetDetailAsync_MyListAnimeWithADueSeasonSet_FlagsTmdbFetchPendingAndNeverCallsTmdb()
    {
        using var db = CreateDb();
        AddMappedAnime(db);
        db.TmdbTvImageSets.Add(TvSet(1429, Fresh, Poster("/tv.jpg", "ja"))); // season 3 was never fetched
        await db.SaveChangesAsync();
        var tmdbClient = new FakeTmdbClient();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, tmdbClient)).GetDetailAsync(1);

        Assert.True(detail.TmdbFetchPending);
        Assert.Empty(tmdbClient.Calls); // the read serves the cache; the follow-up request does the fetching
        var tmdb = Assert.IsType<AnimeTmdbPicturesDto>(detail.Tmdb);
        Assert.True(tmdb.HasMapping);
        Assert.Equal(TmdbScope.Series, Assert.Single(tmdb.Scopes).Scope);
    }

    [Fact]
    public async Task GetDetailAsync_MyListAnimeWithFreshSets_CarriesTheirImagesAndNoFlag()
    {
        using var db = CreateDb();
        AddMappedAnime(db);
        db.TmdbTvImageSets.Add(TvSet(1429, Fresh, Poster("/tv.jpg", "ja")));
        db.TmdbSeasonImageSets.Add(SeasonSet(1429, 3, Fresh, Poster("/s3.jpg", "en")));
        await db.SaveChangesAsync();
        var tmdbClient = new FakeTmdbClient();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, tmdbClient)).GetDetailAsync(1);

        Assert.False(detail.TmdbFetchPending);
        var tmdb = Assert.IsType<AnimeTmdbPicturesDto>(detail.Tmdb);
        Assert.Equal([TmdbScope.Series, TmdbScope.Season], tmdb.Scopes.Select(scope => scope.Scope));
        var season = tmdb.Scopes[1];
        Assert.Equal(3, season.SeasonNumber);
        var english = Assert.Single(season.Languages);
        Assert.Equal("en", english.Language);
        Assert.Equal($"{ImageBase}/s3.jpg", Assert.Single(english.Pictures).Url);
        Assert.Empty(tmdbClient.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AnimeNotInMyList_CarriesImdbIdsButNoTmdbAndNoFlag()
    {
        using var db = CreateDb();
        AddMappedAnime(db, inMyList: false, imdbIds: ["tt2560140", "tt9999999"]);
        db.TmdbTvImageSets.Add(TvSet(1429, Fresh, Poster("/tv.jpg", "ja"))); // cached, and season 3 still to fetch — neither is offered
        await db.SaveChangesAsync();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, new FakeTmdbClient())).GetDetailAsync(1);

        Assert.Equal(["tt2560140", "tt9999999"], detail.ImdbIds); // in the mapping's order, list or no list
        Assert.Null(detail.Tmdb);
        Assert.False(detail.TmdbFetchPending);
    }

    [Fact]
    public async Task GetDetailAsync_WithNoKey_HasNoFlagButStillOffersImagesCachedEarlier()
    {
        using var db = CreateDb();
        AddMappedAnime(db);
        db.TmdbTvImageSets.Add(TvSet(1429, Fresh, Poster("/tv.jpg", "ja"))); // season 3 never fetched: due, were there a key
        await db.SaveChangesAsync();
        var tmdbClient = new FakeTmdbClient();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, tmdbClient, apiKey: "")).GetDetailAsync(1);

        Assert.False(detail.TmdbFetchPending);
        var tmdb = Assert.IsType<AnimeTmdbPicturesDto>(detail.Tmdb);
        Assert.Equal(TmdbScope.Series, Assert.Single(tmdb.Scopes).Scope);
        Assert.Empty(tmdbClient.Calls);
    }

    [Fact]
    public async Task GetDetailAsync_AnimeWithNoMapping_HasNoImdbIdsAndNoTmdbMatch()
    {
        using var db = CreateDb();
        AddAnime(db, 1, withMapping: false).LastSyncedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, new FakeTmdbClient())).GetDetailAsync(1);

        Assert.Empty(detail.ImdbIds); // an empty list, not null
        var tmdb = Assert.IsType<AnimeTmdbPicturesDto>(detail.Tmdb); // in my list, so asked: no match is the answer
        Assert.False(tmdb.HasMapping);
        Assert.Empty(tmdb.Scopes);
        Assert.False(detail.TmdbFetchPending);
    }

    // --- The custom id mapping (design.md D19): the detail read sees the merged view ---

    [Fact]
    public async Task GetDetailAsync_AnimeTheSourceDoesNotMap_TakesItsImdbIdsAndTmdbMatchFromTheCustomMapping()
    {
        using var db = CreateDb();
        AddAnime(db, 1, withMapping: false).LastSyncedAt = DateTimeOffset.UtcNow;
        db.TmdbTvImageSets.Add(TvSet(280564, Fresh, Poster("/tv.jpg", "ja")));
        db.TmdbSeasonImageSets.Add(SeasonSet(280564, 1, Fresh, Poster("/season.jpg", "en")));
        await db.SaveChangesAsync();
        var custom = new FakeCustomIdMappings(FakeCustomIdMappings.Fill(1, tv: 280564, season: 1, imdb: ["tt38754770"]));

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), ArtworkService(db, new FakeTmdbClient(), custom: custom), custom)
            .GetDetailAsync(1);

        Assert.Equal(["tt38754770"], detail.ImdbIds);
        var tmdb = Assert.IsType<AnimeTmdbPicturesDto>(detail.Tmdb);
        Assert.True(tmdb.HasMapping); // not "TMDB has no match"
        Assert.Equal([TmdbScope.Series, TmdbScope.Season], tmdb.Scopes.Select(scope => scope.Scope));
        Assert.False(detail.TmdbFetchPending); // both sets are cached and fresh
    }

    [Fact]
    public async Task GetDetailAsync_AnimeNotInMyList_StillCarriesTheCustomImdbIds()
    {
        // The IMDb link needs neither my list nor a key, and neither does a custom entry for it.
        using var db = CreateDb();
        AddAnime(db, 1, inMyList: false, withMapping: false).LastSyncedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var custom = new FakeCustomIdMappings(FakeCustomIdMappings.Fill(1, imdb: ["tt38754770"]));

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), custom: custom).GetDetailAsync(1);

        Assert.Equal(["tt38754770"], detail.ImdbIds);
        Assert.Null(detail.Tmdb);
    }

    [Fact]
    public async Task GetDetailAsync_ADefaultCustomEntryYieldsToTheSourcesImdbIds()
    {
        using var db = CreateDb();
        AddMappedAnime(db, imdbIds: ["tt2560140"]);
        await db.SaveChangesAsync();
        var custom = new FakeCustomIdMappings(FakeCustomIdMappings.Fill(1, imdb: ["tt0000099"]));

        var detail = await CreateService(db, new FakeMetadataRefreshService(db), custom: custom).GetDetailAsync(1);

        Assert.Equal(["tt2560140"], detail.ImdbIds); // the source has caught up: its ids apply
    }

    // --- add-score-history-graph task 4.4: HasScoreHistory ---

    private static void AddRecords(AnimeTrackerDbContext db, int animeId, params (int DaysAgo, double Score)[] records)
    {
        foreach (var (daysAgo, score) in records)
            db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = animeId, Score = score, DetectedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetDetailAsync_AnAnimeWhoseScoreHasChangedOffersScoreHistory_InMyListOrNot(bool inMyList)
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        if (inMyList)
            db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Dropped });
        AddRecords(db, 1, (5, 8.0), (1, 8.1));
        await db.SaveChangesAsync();

        var dto = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.True(dto.HasScoreHistory);
    }

    [Fact]
    public async Task GetDetailAsync_AnAnimeWithOneRecordOrNoneOffersNoScoreHistory()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        db.AnimeMetadata.Add(Anime(2, DateTimeOffset.UtcNow));
        AddRecords(db, 1, (5, 8.0));
        await db.SaveChangesAsync();
        var service = CreateService(db, new FakeMetadataRefreshService(db));

        Assert.False((await service.GetDetailAsync(1)).HasScoreHistory);
        Assert.False((await service.GetDetailAsync(2)).HasScoreHistory);
    }

    [Fact]
    public async Task GetDetailAsync_AChangeTheVisitFetchJustRecordedIsOfferedOnThatSameRead()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow - TimeSpan.FromDays(60)));
        AddRecords(db, 1, (60, 8.0));
        await db.SaveChangesAsync();
        var refresh = new FakeMetadataRefreshService(db, recordsScoreOnRefresh: 8.1);

        var dto = await CreateService(db, refresh).GetDetailAsync(1);

        Assert.Contains(1, refresh.Calls); // the visit fetched, and saved a second, different score
        Assert.True(dto.HasScoreHistory);
    }

    // --- anime-themes: the detail page lists the anime's openings and endings ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetDetailAsync_AnAnimeWithThemesListsThem_InMyListOrNot(bool inMyList)
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        if (inMyList)
            db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Watching });
        StoredThemes.MarkSynced(db);
        db.AnimeThemes.AddRange(
            StoredThemes.Row(1, 12, AnimeThemeKind.Ending, 1, songTitle: "The ending", artists: ["Singer"]),
            StoredThemes.Row(1, 11, AnimeThemeKind.Opening, 1, songTitle: "The opening", episodes: "1-12"),
            StoredThemes.Row(2, 21)); // another anime's
        await db.SaveChangesAsync();

        var dto = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.True(dto.Themes.Ready);
        Assert.Equal(["OP1", "ED1"], dto.Themes.Themes.Select(t => t.Label));
        Assert.Equal("The opening", dto.Themes.Themes[0].SongTitle);
        Assert.Equal("1-12", dto.Themes.Themes[0].Episodes);
        Assert.Equal(["Singer"], dto.Themes.Themes[1].Artists);
    }

    [Fact]
    public async Task GetDetailAsync_AnAnimeWithNoThemesHasAnEmptyList_AndTheRestOfThePageIsAsItWas()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        db.AnimeMetadata.Add(Anime(2, DateTimeOffset.UtcNow));
        StoredThemes.MarkSynced(db);
        db.AnimeThemes.Add(StoredThemes.Row(2, 20));
        await db.SaveChangesAsync();

        var dto = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.True(dto.Themes.Ready);
        Assert.Empty(dto.Themes.Themes);
        Assert.Equal(1, dto.AnimeId);
        Assert.Equal("Anime 1", dto.Title);
        Assert.False(dto.RefreshFailed);
    }

    [Fact]
    public async Task GetDetailAsync_BeforeTheFirstRefreshTheThemesAreNotReady()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var dto = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(1);

        Assert.False(dto.Themes.Ready);
        Assert.Empty(dto.Themes.Themes);
    }

    [Fact]
    public async Task GetDetailAsync_ReadsTheThemesOnceAndFromTheStoredCatalogueOnly()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Anime(1, DateTimeOffset.UtcNow));
        StoredThemes.MarkSynced(db);
        db.AnimeThemes.Add(StoredThemes.Row(1, 10));
        await db.SaveChangesAsync();
        var reads = new CountingThemesReads(AnimeThemesReadsTestKit.Create(db));

        var dto = await CreateService(db, new FakeMetadataRefreshService(db), themes: reads).GetDetailAsync(1);

        Assert.Equal([1], reads.AnimeCalls);
        Assert.Equal(0, reads.SeriesCalls);
        Assert.Single(dto.Themes.Themes);
    }

    // The page's read can reach the catalogue and nothing that reaches AnimeThemes: no
    // client, no sync and no HTTP in what it is built from (spec anime-themes "Opening a page").
    [Fact]
    public void TheDetailServiceCannotReachAnimeThemes()
    {
        var parameters = typeof(AnimeDetailService).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToList();

        Assert.Contains(typeof(IAnimeThemesReads), parameters);
        Assert.DoesNotContain(typeof(IAnimeThemesClient), parameters);
        Assert.DoesNotContain(typeof(IAnimeThemesCatalogueSyncService), parameters);
        Assert.DoesNotContain(typeof(HttpClient), parameters);
        Assert.DoesNotContain(typeof(IHttpClientFactory), parameters);
    }

    // --- add-my-rank-badges 1.2/1.4: the anime's rank rides the detail read ---

    // Five anime that hold a rank — 1 (a 10), 2 and 3 (9s, tied, so title order), 4 (a Music
    // entry, a 6) and 5 (a dropped 3) — and four that hold none: 6 is scored but at Plan to
    // watch, 7 is in my list unscored, 8 is scored but has not aired, 9 is not in my list.
    private static async Task SeedRankingAsync(AnimeTrackerDbContext db)
    {
        void Add(int id, int? score, WatchStatus? status, string mediaType = "tv", string airing = "finished_airing")
        {
            var anime = Anime(id, DateTimeOffset.UtcNow, airingStatus: airing);
            anime.MediaType = mediaType;
            db.AnimeMetadata.Add(anime);
            if (status is { } s)
                db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = id, Anime = anime, Status = s, MyScore = score });
        }

        Add(1, 10, WatchStatus.Completed);
        Add(2, 9, WatchStatus.Completed);
        Add(3, 9, WatchStatus.Completed);
        Add(4, 6, WatchStatus.Completed, mediaType: "music");
        Add(5, 3, WatchStatus.Dropped);
        Add(6, 7, WatchStatus.PlanToWatch);
        Add(7, null, WatchStatus.Completed);
        Add(8, 5, WatchStatus.Completed, airing: "not_yet_aired");
        Add(9, null, null);
        await db.SaveChangesAsync();
    }

    // RankedCount is the ranking's size for an anime that carries a score of mine (6 and 8 hold
    // no rank but are scored, so the ranking is read for them); an anime with no score has
    // nothing to rank, so the read does not build the ranking and sends 0.
    [Theory]
    [InlineData(1, 1, 5)]    // the top score
    [InlineData(2, 2, 5)]    // a tied 9, first by title
    [InlineData(3, 3, 5)]    // a tied 9, second by title
    [InlineData(4, 4, 5)]    // a Music entry holds a rank like any other
    [InlineData(5, 5, 5)]    // a dropped anime holds a rank
    [InlineData(6, null, 5)] // scored, but at Plan to watch
    [InlineData(7, null, 0)] // in my list, unscored
    [InlineData(8, null, 5)] // scored, but not yet aired
    [InlineData(9, null, 0)] // not in my list
    public async Task TheDetailReadCarriesTheAnimesRankAndTheRankingsSize(int animeId, int? expectedRank, int expectedCount)
    {
        using var db = CreateDb();
        await SeedRankingAsync(db);

        var dto = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(animeId);

        Assert.Equal(expectedRank, dto.MyRank);
        Assert.Equal(expectedCount, dto.MyRankedCount);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(5, 5)]
    [InlineData(6, null)]
    [InlineData(7, null)]
    [InlineData(8, null)]
    [InlineData(9, null)]
    public async Task TheMyRankEndpointAnswersWhatTheDetailReadDoes(int animeId, int? expectedRank)
    {
        using var db = CreateDb();
        await SeedRankingAsync(db);
        var ranking = new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db));
        var controller = new AnimeDetailController(
            detailService: null!, scoreHistoryService: null!, scoreHistoryRefreshService: null!, artworkSelectionService: null!, pictureRefreshService: null!,
            tmdbArtwork: null!, metadataRepository: null!, rankingService: ranking);

        var body = Assert.IsType<MyRankDto>(Assert.IsType<OkObjectResult>(await controller.GetMyRank(animeId, CancellationToken.None)).Value);
        var detail = await CreateService(db, new FakeMetadataRefreshService(db)).GetDetailAsync(animeId);

        Assert.Equal(expectedRank, body.Rank);
        // The endpoint always reports the ranking's size, the detail read only for a scored anime.
        Assert.Equal(5, body.RankedCount);
        Assert.Equal(body.Rank, detail.MyRank);
    }

    [Fact]
    public async Task TheDetailReadBuildsTheRankingOnlyForAScoredAnime()
    {
        using var db = CreateDb();
        await SeedRankingAsync(db);
        var counting = new CountingRankingService(new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)));
        var service = CreateService(db, new FakeMetadataRefreshService(db), ranking: counting);

        foreach (var unscoredId in new[] { 7, 9 })
            await service.GetDetailAsync(unscoredId);
        Assert.Equal(0, counting.SnapshotCalls);

        await service.GetDetailAsync(1);
        Assert.Equal(1, counting.SnapshotCalls);
    }

    private sealed class CountingThemesReads(IAnimeThemesReads inner) : IAnimeThemesReads
    {
        public List<int> AnimeCalls { get; } = [];
        public int SeriesCalls { get; private set; }

        public Task<AnimeThemesDto> GetForAnimeAsync(int animeId, CancellationToken ct = default)
        {
            AnimeCalls.Add(animeId);
            return inner.GetForAnimeAsync(animeId, ct);
        }

        public Task<SeriesThemesDto> GetForSeriesAsync(IReadOnlyList<int> animeIds, CancellationToken ct = default)
        {
            SeriesCalls++;
            return inner.GetForSeriesAsync(animeIds, ct);
        }
    }

    private sealed class FakeMetadataRefreshService(
        AnimeTrackerDbContext db, bool throwOnRefresh = false, bool setsPicturesSyncedAt = false, double? recordsScoreOnRefresh = null)
        : IMetadataRefreshService
    {
        public List<int> Calls { get; } = [];

        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public async Task RefreshOneAsync(int animeId, CancellationToken ct = default)
        {
            Calls.Add(animeId);
            if (throwOnRefresh)
                throw new InvalidOperationException("Simulated MAL failure.");

            var anime = await db.AnimeMetadata.FirstAsync(a => a.Id == animeId, ct);
            anime.LastSyncedAt = DateTimeOffset.UtcNow;
            if (setsPicturesSyncedAt)
                anime.PicturesSyncedAt = DateTimeOffset.UtcNow;
            if (recordsScoreOnRefresh is { } score)
                db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = animeId, Score = score, DetectedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(ct);
        }
    }

    private sealed class FakeEpisodeScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            Task.FromResult<ResolvedEpisode?>(null);
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult<int?>(null);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<int, int>());
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<int, int>());
    }

    private sealed class CountingRankingService(IAnimeRankingService inner) : IAnimeRankingService
    {
        public int SnapshotCalls { get; private set; }

        public Task<AnimeRankingSnapshot> GetSnapshotAsync(CancellationToken ct = default)
        {
            SnapshotCalls++;
            return inner.GetSnapshotAsync(ct);
        }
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

    private sealed class FakeAiringWatchStatusService : IAiringWatchStatusService
    {
        public Task SettleAsync(
            IReadOnlyCollection<UserAnimeEntry> entries, IReadOnlyDictionary<int, int> airedSoFarByAnimeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
