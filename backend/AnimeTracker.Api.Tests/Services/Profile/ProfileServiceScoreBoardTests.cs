using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Profile;

// The scored anime the profile's all-time score board lays out, sent with the
// rating distribution they are counted in (add-profile-score-board task 1.2,
// design.md D1/D2). Constructed like ProfileServiceStatsTests, with a
// stored-order fake of its own so MyRank can follow a hand order.
public class ProfileServiceScoreBoardTests
{
    // The JSON options the controller pipeline uses (Program.cs: the web
    // defaults, so camelCase, plus the string enum converter).
    private static readonly JsonSerializerOptions PipelineJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ProfileService CreateService(AnimeTrackerDbContext db, List<UserAnimeEntry> entries, List<int>? storedOrder = null) =>
        new(
            new FakeUserAnimeEntryRepository(entries),
            new FakeActivityLogRepository(),
            new FakeTopAnimeSelectionRepository(storedOrder ?? []),
            new SeriesRankingLookup(db),
            new FakeSeriesBuildTrigger(),
            new FakeEpisodeScheduleService(),
            new UnusedAnimeRankingService());

    private static UserAnimeEntry Entry(
        int animeId, int? myScore, WatchStatus status = WatchStatus.Completed, string? title = null,
        string? englishTitle = null, string? pictureUrl = null, double? malScore = null,
        string airingStatus = "finished_airing") =>
        new()
        {
            AnimeId = animeId,
            Anime = new AnimeMetadata
            {
                Id = animeId,
                Title = title ?? $"Anime {animeId}",
                EnglishTitle = englishTitle,
                PictureUrl = pictureUrl,
                MediaType = "tv",
                MalScore = malScore,
                AiringStatus = airingStatus,
            },
            Status = status,
            MyScore = myScore,
        };

    [Fact]
    public async Task EveryScoredEntryIsAnItemWhateverItsStatus()
    {
        using var db = CreateDb();
        List<UserAnimeEntry> entries =
        [
            Entry(1, myScore: 8, status: WatchStatus.Completed),
            Entry(2, myScore: 7, status: WatchStatus.Watching),
            Entry(3, myScore: 9, status: WatchStatus.Rewatching),
            Entry(4, myScore: 6, status: WatchStatus.OnHold),
            Entry(5, myScore: 3, status: WatchStatus.Dropped),
            Entry(6, myScore: 5, status: WatchStatus.PlanToWatch),
        ];

        var items = (await CreateService(db, entries).GetProfileAsync()).ScoreDistribution.Items;

        Assert.Equal(
            [(1, 8), (2, 7), (3, 9), (4, 6), (5, 3), (6, 5)],
            items.Select(i => (i.AnimeId, i.MyScore)));
    }

    [Fact]
    public async Task AnUnscoredEntryIsNotAnItem()
    {
        using var db = CreateDb();
        List<UserAnimeEntry> entries =
        [
            Entry(1, myScore: null, status: WatchStatus.Completed),
            Entry(2, myScore: 8, status: WatchStatus.Completed),
            Entry(3, myScore: null, status: WatchStatus.Watching),
            Entry(4, myScore: null, status: WatchStatus.PlanToWatch),
        ];

        var items = (await CreateService(db, entries).GetProfileAsync()).ScoreDistribution.Items;

        Assert.Equal(2, Assert.Single(items).AnimeId);
    }

    // A seeded mix of every status, some entries unscored and some not yet
    // aired, reaching every score from 1 to 10.
    [Fact]
    public async Task EachScoresItemsNumberExactlyItsBucketsCount()
    {
        using var db = CreateDb();
        var random = new Random(20261206);
        var statuses = Enum.GetValues<WatchStatus>();
        var entries = Enumerable.Range(1, 400)
            .Select(id =>
            {
                var roll = random.Next(0, 12);
                return Entry(
                    id,
                    myScore: roll is >= 1 and <= 10 ? roll : null,
                    status: statuses[random.Next(statuses.Length)],
                    airingStatus: random.Next(0, 20) == 0 ? "not_yet_aired" : "finished_airing");
            })
            .ToList();

        var distribution = (await CreateService(db, entries).GetProfileAsync()).ScoreDistribution;

        Assert.Equal(Enumerable.Range(1, 10), distribution.Buckets.Select(b => b.Score));
        foreach (var bucket in distribution.Buckets)
        {
            Assert.True(bucket.Count > 0, $"the mix should reach score {bucket.Score}");
            Assert.Equal(entries.Count(e => e.MyScore == bucket.Score), bucket.Count);
            Assert.Equal(bucket.Count, distribution.Items.Count(i => i.MyScore == bucket.Score));
        }
        Assert.Equal(distribution.Buckets.Sum(b => b.Count), distribution.Items.Count);
        Assert.Contains(entries, e => e.MyScore is null);
    }

    [Fact]
    public async Task MyRankFollowsTheStoredOrderAndLeavesAScoredPlanToWatchUnranked()
    {
        using var db = CreateDb();
        // The stored order runs against the hand-ordered 9s' titles. The
        // dropped 9 sorts first by title and is stored first, but its band
        // still puts it after every hand-ordered 9. The Plan to watch 9 and
        // the not-yet-aired 9 have no rank at all.
        List<UserAnimeEntry> entries =
        [
            Entry(10, myScore: 9, title: "B"),
            Entry(20, myScore: 9, title: "C"),
            Entry(30, myScore: 9, title: "D"),
            Entry(40, myScore: 9, status: WatchStatus.Dropped, title: "A"),
            Entry(50, myScore: 9, status: WatchStatus.PlanToWatch, title: "A plan"),
            Entry(60, myScore: 10, title: "Z"),
            Entry(70, myScore: 8, title: "A eight"),
            Entry(80, myScore: 9, title: "A soon", airingStatus: "not_yet_aired"),
        ];
        List<int> storedOrder = [40, 30, 10, 20];

        var items = (await CreateService(db, entries, storedOrder).GetProfileAsync()).ScoreDistribution.Items;
        var rankById = items.ToDictionary(i => i.AnimeId, i => i.MyRank);

        Assert.Equal(1, rankById[60]);
        Assert.Equal(2, rankById[30]);
        Assert.Equal(3, rankById[10]);
        Assert.Equal(4, rankById[20]);
        Assert.Equal(5, rankById[40]);
        Assert.Equal(6, rankById[70]);
        Assert.Null(rankById[50]);
        Assert.Null(rankById[80]);

        var snapshot = AnimeRankingSnapshot.Build(entries, storedOrder);
        Assert.Equal(entries.Count, items.Count);
        Assert.All(items, i => Assert.Equal(snapshot.RankOf(i.AnimeId), i.MyRank));
    }

    // Neither score order, ascending or descending, is the anime-id order
    // here, and neither is the order the entries are read in.
    [Fact]
    public async Task TitlesAndPictureAreCarriedThroughAndTheItemsAreInAnimeIdOrder()
    {
        using var db = CreateDb();
        List<UserAnimeEntry> entries =
        [
            Entry(31, myScore: 4, title: "Kara no Kyoukai", englishTitle: "The Garden of Sinners", pictureUrl: "https://img.test/31.jpg", malScore: 8.12),
            Entry(7, myScore: 7, title: "Mushishi", englishTitle: null, pictureUrl: null, malScore: 8.65),
            Entry(19, myScore: 10, title: "Hyouka", englishTitle: "Hyouka", pictureUrl: "https://img.test/19.jpg", malScore: 8.06),
        ];

        var items = (await CreateService(db, entries).GetProfileAsync()).ScoreDistribution.Items;

        Assert.Equal([7, 19, 31], items.Select(i => i.AnimeId));
        Assert.Equal(new ScoreBoardItemDto(7, "Mushishi", null, null, 7, 2), items[0]);
        Assert.Equal(new ScoreBoardItemDto(19, "Hyouka", "Hyouka", "https://img.test/19.jpg", 10, 1), items[1]);
        Assert.Equal(new ScoreBoardItemDto(31, "Kara no Kyoukai", "The Garden of Sinners", "https://img.test/31.jpg", 4, 3), items[2]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task NothingScoredGivesNoItemsTenZeroBucketsAndNoMean(int unscoredEntries)
    {
        using var db = CreateDb();
        var entries = Enumerable.Range(1, unscoredEntries).Select(id => Entry(id, myScore: null)).ToList();

        var distribution = (await CreateService(db, entries).GetProfileAsync()).ScoreDistribution;

        Assert.Empty(distribution.Items);
        Assert.Equal(Enumerable.Range(1, 10), distribution.Buckets.Select(b => b.Score));
        Assert.All(distribution.Buckets, b => Assert.Equal(0, b.Count));
        Assert.Null(distribution.MeanScore);
    }

    // The names the frontend reads. An unranked item still carries myRank, as
    // null, rather than leaving it out.
    [Fact]
    public async Task TheDistributionSerializesItsBucketsMeanAndItemsInCamelCase()
    {
        using var db = CreateDb();
        List<UserAnimeEntry> entries =
        [
            Entry(5, myScore: 8, title: "Monster", englishTitle: "Monster", pictureUrl: "https://img.test/5.jpg"),
            Entry(9, myScore: 6, status: WatchStatus.PlanToWatch),
        ];

        var profile = await CreateService(db, entries).GetProfileAsync();

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(profile, PipelineJson));
        var distribution = json.RootElement.GetProperty("scoreDistribution");
        Assert.Equal(["buckets", "meanScore", "items"], distribution.EnumerateObject().Select(p => p.Name));
        Assert.Equal(7, distribution.GetProperty("meanScore").GetDouble());

        var items = distribution.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(
            ["animeId", "title", "englishTitle", "pictureUrl", "myScore", "myRank"],
            items[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(5, items[0].GetProperty("animeId").GetInt32());
        Assert.Equal("Monster", items[0].GetProperty("title").GetString());
        Assert.Equal("Monster", items[0].GetProperty("englishTitle").GetString());
        Assert.Equal("https://img.test/5.jpg", items[0].GetProperty("pictureUrl").GetString());
        Assert.Equal(8, items[0].GetProperty("myScore").GetInt32());
        Assert.Equal(1, items[0].GetProperty("myRank").GetInt32());

        Assert.Equal(9, items[1].GetProperty("animeId").GetInt32());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("myRank").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("pictureUrl").ValueKind);
    }

    private sealed class FakeUserAnimeEntryRepository(List<UserAnimeEntry> entries) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(entries);
        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeActivityLogRepository : IActivityLogRepository
    {
        public Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default) =>
            Task.FromResult(new List<ActivityLog>());
        public Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default) =>
            Task.FromResult(new List<ActivityLog>());
        public Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeTopAnimeSelectionRepository(List<int> storedOrder) : ITopAnimeSelectionRepository
    {
        public Task<List<int>> GetOrderedAnimeIdsAsync(CancellationToken ct = default) => Task.FromResult(storedOrder);
        public Task ReplaceOrderAsync(IReadOnlyList<int> orderedAnimeIds, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task ReplaceAllAsync(IReadOnlyList<int> animeIds, DateTimeOffset modifiedAt, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> GetModifiedAtAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeSeriesBuildTrigger : ISeriesBuildTrigger
    {
        public void Enqueue(int animeId) { }
        public Task<int> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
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
            Task.FromResult(new Dictionary<int, int>());
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<int, int>());
    }

    // GetProfileAsync builds its ranking from the entries and the stored
    // order itself; this service is never asked.
    private sealed class UnusedAnimeRankingService : IAnimeRankingService
    {
        public Task<AnimeRankingSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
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
