using System.Net;
using System.Text.Json;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Season;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Updates;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static AnimeTracker.Api.Tests.Services.Compare.CompareTestKit;

namespace AnimeTracker.Api.Tests.Services.Compare;

// add-list-comparison task 2.2: the compare page's fetch of an anime the app has never stored
// (design.md D8). A stored record is answered with no MyAnimeList call; otherwise the anime's
// RefreshGate is taken, the record checked again, and the anime fetched lean and stored exactly
// as the season ingest stores an anime it hasn't seen. A 404 or a failure stores nothing.
public class CompareAnimeServiceFetchTests
{
    private const int Frieren = 52991;

    // ---- when it calls MyAnimeList ----

    [Fact]
    public async Task AStoredAnimeIsAnsweredWithNoMyAnimeListCall()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(Frieren, english: "Frieren"));
        await db.SaveChangesAsync();
        var mal = new FakeMal();

        var answer = await Service(db, mal).FetchAsync(Frieren);

        Assert.Empty(mal.Calls);
        Assert.NotNull(answer);
        Assert.Equal("Frieren", answer.EnglishTitle);
    }

    [Fact]
    public async Task AStoredAnimeIsAnsweredAtOnceEvenWhileItsGateIsHeld()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(Frieren));
        await db.SaveChangesAsync();
        var gate = new RefreshGate();
        var mal = new FakeMal();

        // The detail page is fetching this anime in full; a stored record doesn't wait for it.
        using var held = await gate.LockAsync($"anime:{Frieren}", CancellationToken.None);
        var answer = await Service(db, mal, gate).FetchAsync(Frieren).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(answer);
        Assert.Empty(mal.Calls);
    }

    [Fact]
    public async Task AnAnimeNeverStoredIsFetchedOnceLeanAndStoredAsASeasonListingStoresIt()
    {
        using var db = CreateDb();
        var mal = new FakeMal();
        var searchIndex = new FakeAnimeSearchIndex();

        var answer = await Service(db, mal, searchIndex: searchIndex).FetchAsync(Frieren);

        Assert.Equal([Frieren], mal.Calls);

        var row = await db.AnimeMetadata.AsNoTracking().SingleAsync();
        Assert.Equal(Frieren, row.Id);
        Assert.Equal("Sousou no Frieren", row.Title);
        Assert.Equal("Frieren: Beyond Journey's End", row.EnglishTitle);
        Assert.Equal("https://cdn.myanimelist.net/images/anime/1015/138006l.jpg", row.MalPictureUrl);
        Assert.Equal(row.MalPictureUrl, row.PictureUrl);
        Assert.Equal(9.3, row.MalScore);
        Assert.Equal("tv", row.MediaType);
        Assert.Equal("pg_13", row.Rating);
        Assert.Equal(28, row.MalTotalEpisodes);
        Assert.Equal(28, row.TotalEpisodes);
        Assert.Equal(150, row.PopularityRank);
        Assert.Equal(1, row.Rank);
        Assert.Equal(new DateOnly(2023, 9, 29), row.AiredFrom);
        Assert.NotNull(row.LastScoreSyncedAt);

        // Never fully fetched, so the detail page still makes its first full fetch.
        Assert.Equal(default, row.LastSyncedAt);

        // Nothing a full-detail fetch writes, even though MyAnimeList's answer carried it.
        Assert.Null(row.AiringStatus);
        Assert.Null(row.AiredTo);
        Assert.Null(row.Studios);
        Assert.Null(row.BroadcastDayOfWeek);
        Assert.Null(row.BroadcastTime);
        Assert.Null(row.Genres);
        Assert.Null(row.Synopsis);
        Assert.Null(row.Background);
        Assert.Null(row.AverageEpisodeDurationSeconds);
        Assert.Null(row.Source);
        Assert.Null(row.PictureUrls);
        Assert.Null(row.PicturesSyncedAt);

        Assert.Equal(0, await db.AnimeRelatedAnime.CountAsync());
        Assert.Equal(0, await db.SeasonAnimeListings.CountAsync());
        Assert.Equal(0, await db.SeasonFetchLogs.CountAsync());
        Assert.Equal(0, await db.AnimeUpdates.CountAsync());
        Assert.Equal(0, await db.AnimeScoreRecords.CountAsync());
        Assert.Equal(0, await db.UserAnimeEntries.CountAsync());
        Assert.Equal(0, await db.Series.CountAsync());

        // The new title is searchable from the type-ahead's cache.
        Assert.Equal(1, searchIndex.InvalidateCallCount);

        Assert.NotNull(answer);
        Assert.Equal(Frieren, answer.AnimeId);
        Assert.Equal("Sousou no Frieren", answer.Title);
        Assert.Equal("Frieren: Beyond Journey's End", answer.EnglishTitle);
        Assert.Equal(row.PictureUrl, answer.PictureUrl);
        Assert.Equal("tv", answer.MediaType);
        Assert.Equal(28, answer.TotalEpisodes);
        Assert.Equal(9.3, answer.MalScore);
        Assert.Null(answer.AiringStatus);
        Assert.Null(answer.EpisodesAired);
        Assert.False(answer.IsHentai);
    }

    [Fact]
    public async Task AnRxAnimeFetchedIsAnsweredAsHentai()
    {
        using var db = CreateDb();
        var mal = new FakeMal(id => { var node = Node(id); node.Rating = "rx"; return node; });

        var answer = await Service(db, mal).FetchAsync(Frieren);

        Assert.True(answer!.IsHentai);
    }

    [Fact]
    public async Task TheStoredRowIsTheRowASeasonListingStoresForAnAnimeItHasNotSeen()
    {
        // The season ingest's created branch, run for real over the same answer.
        using var seasonDb = CreateDb();
        var season = new SeasonBrowseService(
            seasonDb,
            new SeasonMal(Node(Frieren)),
            new AnimeMetadataChangeDetector(
                seasonDb,
                new AnimeUpdateRecorder(seasonDb, new AnimeUpdateRelevance(seasonDb, new RelationResolver(seasonDb))),
                new SeriesBuildTrigger(),
                ScoreRecorderTestKit.Create(seasonDb)),
            new SeasonRepository(seasonDb),
            new BroadcastLocalTimeConverter(),
            new RefreshGate(),
            new FakeAnimeSearchIndex(),
            NullLogger<SeasonBrowseService>.Instance);
        Assert.Equal(SeasonRefreshOutcome.Fetched, (await season.RefreshAsync(2023, "fall")).Outcome);
        var bySeason = await seasonDb.AnimeMetadata.AsNoTracking().SingleAsync();

        using var compareDb = CreateDb();
        await Service(compareDb, new FakeMal()).FetchAsync(Frieren);
        var byCompare = await compareDb.AnimeMetadata.AsNoTracking().SingleAsync();

        foreach (var property in typeof(AnimeMetadata).GetProperties())
        {
            if (property.Name is nameof(AnimeMetadata.RelatedAnime) or nameof(AnimeMetadata.UserEntry))
                continue; // navigations; the relation rows are checked by count above

            var seasonValue = property.GetValue(bySeason);
            var compareValue = property.GetValue(byCompare);
            if (property.Name == nameof(AnimeMetadata.LastScoreSyncedAt))
            {
                // Each write stamps its own moment.
                Assert.NotNull(seasonValue);
                Assert.NotNull(compareValue);
                continue;
            }

            Assert.True(
                JsonSerializer.Serialize(seasonValue) == JsonSerializer.Serialize(compareValue),
                $"{property.Name}: the season listing stored {JsonSerializer.Serialize(seasonValue)}, the compare fetch {JsonSerializer.Serialize(compareValue)}");
        }
    }

    [Fact]
    public void NothingTheFetchStandsOnCanQueueASeriesBuildOrFetchInFull()
    {
        // A series build is queued through ISeriesBuildTrigger, which the change detector calls
        // when a write finds new relations; a full fetch goes through IMalClient or the metadata
        // refresh. The compare service takes none of them, so its fetch can do neither.
        var dependencies = typeof(CompareAnimeService).GetConstructors().Single()
            .GetParameters().Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(typeof(ISeriesBuildTrigger), dependencies);
        Assert.DoesNotContain(typeof(IAnimeMetadataChangeDetector), dependencies);
        Assert.DoesNotContain(typeof(IMetadataRefreshService), dependencies);
        Assert.DoesNotContain(typeof(IMalClient), dependencies);
        Assert.Contains(typeof(IMalCompareClient), dependencies);
    }

    // ---- MyAnimeList hasn't got it, or fails ----

    [Fact]
    public async Task AnAnimeMyAnimeListDoesNotHaveIsAnsweredNullAndNothingIsStored()
    {
        using var db = CreateDb();
        var mal = new FakeMal(_ => null);
        var searchIndex = new FakeAnimeSearchIndex();

        var answer = await Service(db, mal, searchIndex: searchIndex).FetchAsync(Frieren);

        Assert.Null(answer);
        Assert.Equal([Frieren], mal.Calls);
        Assert.Equal(0, await db.AnimeMetadata.CountAsync());
        Assert.Equal(0, searchIndex.InvalidateCallCount);
    }

    [Theory]
    [InlineData("no answer", "MyAnimeList couldn't be reached.")]
    [InlineData("500", "MyAnimeList couldn't be reached.")]
    [InlineData("403", "MyAnimeList couldn't be reached.")]
    [InlineData("400", "MyAnimeList didn't give its details.")]
    [InlineData("unreadable", "MyAnimeList didn't give its details.")]
    public async Task AFailedCallStoresNothingAndIsReportedWithItsReason(string failure, string reason)
    {
        using var db = CreateDb();
        Exception thrown = failure switch
        {
            "no answer" => new HttpRequestException("No such host is known."),
            "500" => new HttpRequestException("Server error", null, HttpStatusCode.InternalServerError),
            "403" => new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden),
            "400" => new HttpRequestException("Bad request", null, HttpStatusCode.BadRequest),
            "unreadable" => new JsonException("'<' is an invalid start of a value."),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };
        var mal = new FakeMal { Failure = thrown };

        var refused = await Assert.ThrowsAsync<CompareAnimeFetchFailedException>(
            () => Service(db, mal).FetchAsync(Frieren));

        Assert.Equal(reason, refused.Message);
        Assert.Same(thrown, refused.InnerException);
        Assert.Equal(0, await db.AnimeMetadata.CountAsync());
    }

    [Fact]
    public async Task AFailedFetchIsTriedAgainByTheNextCall()
    {
        using var db = CreateDb();
        var mal = new FakeMal { Failure = new HttpRequestException("MyAnimeList is down") };
        var service = Service(db, mal);

        await Assert.ThrowsAsync<CompareAnimeFetchFailedException>(() => service.FetchAsync(Frieren));
        mal.Failure = null;
        var answer = await service.FetchAsync(Frieren);

        Assert.NotNull(answer);
        Assert.Equal([Frieren, Frieren], mal.Calls);
        Assert.Equal(1, await db.AnimeMetadata.CountAsync());
    }

    [Fact]
    public async Task AFailedFetchLetsGoOfTheGate()
    {
        using var db = CreateDb();
        var gate = new RefreshGate();
        var mal = new FakeMal { Failure = new HttpRequestException("MyAnimeList is down") };

        await Assert.ThrowsAsync<CompareAnimeFetchFailedException>(() => Service(db, mal, gate).FetchAsync(Frieren));

        using var shortWait = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var taken = await gate.LockAsync($"anime:{Frieren}", shortWait.Token);
    }

    [Fact]
    public async Task ACancelledRequestIsNotReportedAsAFailureAndStoresNothing()
    {
        using var db = CreateDb();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mal = new FakeMal { OnFetch = async ct => { entered.TrySetResult(); await never.Task.WaitAsync(ct); } };
        using var leaving = new CancellationTokenSource();

        var fetch = Service(db, mal).FetchAsync(Frieren, leaving.Token);
        await entered.Task;
        await leaving.CancelAsync();

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        Assert.IsNotType<CompareAnimeFetchFailedException>(cancelled);
        Assert.Equal(0, await db.AnimeMetadata.CountAsync());
    }

    // ---- the gate ----

    [Fact]
    public async Task TwoOverlappingFetchesOfOneAnimeMakeOneCall()
    {
        var name = Guid.NewGuid().ToString();
        using var firstDb = CreateDb(name);
        using var secondDb = CreateDb(name);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mal = new FakeMal { OnFetch = async _ => { entered.TrySetResult(); await release.Task; } };
        var gate = new RefreshGate();

        var first = Service(firstDb, mal, gate).FetchAsync(Frieren);
        await entered.Task;
        var second = Service(secondDb, mal, gate).FetchAsync(Frieren);
        await Task.Delay(100);
        Assert.False(second.IsCompleted); // waiting behind the first fetch
        release.SetResult();

        var firstAnswer = await first;
        var secondAnswer = await second;

        Assert.Equal([Frieren], mal.Calls);
        Assert.Equal("Sousou no Frieren", firstAnswer!.Title);
        Assert.Equal("Sousou no Frieren", secondAnswer!.Title);
        using var check = CreateDb(name);
        Assert.Equal(1, await check.AnimeMetadata.CountAsync());
    }

    [Fact]
    public async Task AFetchWaitingBehindTheDetailPagesFetchMakesNoneOfItsOwn()
    {
        var name = Guid.NewGuid().ToString();
        using var db = CreateDb(name);
        var gate = new RefreshGate();
        var mal = new FakeMal();

        // The detail page's first visit holds the anime's gate while it fetches in full.
        var held = await gate.LockAsync($"anime:{Frieren}", CancellationToken.None);
        var waiting = Service(db, mal, gate).FetchAsync(Frieren);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);

        // That fetch stores the anime, then lets go.
        using (var detailPage = CreateDb(name))
        {
            var full = Stored(Frieren, english: "Frieren: Beyond Journey's End");
            full.LastSyncedAt = DateTimeOffset.UtcNow;
            detailPage.AnimeMetadata.Add(full);
            await detailPage.SaveChangesAsync();
        }
        held.Dispose();

        var answer = await waiting;

        Assert.Empty(mal.Calls);
        Assert.Equal("Frieren: Beyond Journey's End", answer!.EnglishTitle);
    }

    [Fact]
    public async Task AFetchOfOneAnimeDoesNotWaitForAnother()
    {
        using var db = CreateDb();
        var gate = new RefreshGate();
        var mal = new FakeMal();

        using var held = await gate.LockAsync("anime:1", CancellationToken.None);
        var answer = await Service(db, mal, gate).FetchAsync(2).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(answer);
        Assert.Equal([2], mal.Calls);
    }

    /// <summary>Stands in for MyAnimeList's lean read: records each call, can hold a call open
    /// or fail it, and otherwise answers with <see cref="CompareTestKit.Node"/>.</summary>
    private sealed class FakeMal(Func<int, MalAnimeNode?>? answer = null) : IMalCompareClient
    {
        private readonly object _callsLock = new();
        private readonly List<int> _calls = [];

        public List<int> Calls
        {
            get { lock (_callsLock) return [.. _calls]; }
        }

        public Exception? Failure { get; set; }
        public Func<CancellationToken, Task>? OnFetch { get; init; }

        public async Task<MalAnimeNode?> GetLeanAnimeAsync(int animeId, CancellationToken ct = default)
        {
            lock (_callsLock) _calls.Add(animeId);
            if (OnFetch is not null)
                await OnFetch(ct);
            if (Failure is not null)
                throw Failure;
            return (answer ?? Node)(animeId);
        }
    }

    /// <summary>MyAnimeList's season listing holding one anime, for the season ingest.</summary>
    private sealed class SeasonMal(MalAnimeNode node) : IMalClient
    {
        public Task<List<MalAnimeListEdge>?> GetFullSeasonAsync(int year, string season, string? sort = null, CancellationToken ct = default) =>
            Task.FromResult<List<MalAnimeListEdge>?>([new MalAnimeListEdge { Node = node }]);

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
        public Task DeleteMyListStatusAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MalListStatus?> GetMyListStatusAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
