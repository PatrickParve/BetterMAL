using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Airing;

// episode-airing-data "A finished show counts as fully aired"
// (fix-aired-counts-for-batch-and-split-shows design D1). Every count is read
// both ways, for one anime and as part of many, and the two must agree.
public class EpisodeScheduleServiceAiredCountTests
{
    private static readonly IBroadcastLocalTimeConverter LocalTime = new BroadcastLocalTimeConverter();

    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Aired = Now.AddDays(-4);

    private const string Finished = "finished_airing";
    private const string Airing = "currently_airing";

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeMetadata Anime(int id, string? airingStatus, int? total) =>
        new() { Id = id, Title = $"Anime {id}", AiringStatus = airingStatus, TotalEpisodes = total };

    private static async Task StoreAsync(AnimeTrackerDbContext db, int animeId, DateTimeOffset airsAt, params int[] episodes)
    {
        db.EpisodeAirings.AddRange(episodes.Select(e => new EpisodeAiring { AnimeId = animeId, Episode = e, AirsAtUtc = airsAt }));
        await db.SaveChangesAsync();
    }

    private static async Task AssertAiredAsync(AnimeTrackerDbContext db, AnimeMetadata anime, int? expected)
    {
        var repository = new CountingEpisodeAiringRepository(new EpisodeAiringRepository(db));
        var service = new EpisodeScheduleService(repository, LocalTime);

        var single = await service.EpisodesAiredAsOfAsync(anime, Now);
        var bulk = await service.EpisodesAiredAsOfAsync(new List<AnimeMetadata> { anime }, Now);

        Assert.Equal(expected, single);
        Assert.Equal(expected, bulk.TryGetValue(anime.Id, out var count) ? (int?)count : null);
        Assert.Equal(1, repository.BulkReads);
    }

    [Fact]
    public async Task AFinishedShowWithADateForItsFirstEpisodeOnlyCountsAllOfThem()
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, 1);

        await AssertAiredAsync(db, Anime(1, Finished, 3), 3);
    }

    [Fact]
    public async Task AFinishedShowWithoutAnyDatesCountsItsTotal()
    {
        using var db = CreateDb();

        await AssertAiredAsync(db, Anime(1, Finished, 12), 12);
    }

    [Fact]
    public async Task MoreStoredEpisodesThanTheTotalStand()
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, 1, 13);

        await AssertAiredAsync(db, Anime(1, Finished, 12), 13);
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4 }, 4)]
    [InlineData(new int[0], null)]
    public async Task AFinishedShowWithAnUnknownTotalCountsWhatIsStored(int[] stored, int? expected)
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, stored);

        await AssertAiredAsync(db, Anime(1, Finished, null), expected);
    }

    [Fact]
    public async Task AShowStillAiringCountsWhatIsStored()
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, 1, 2, 3, 4, 5, 6, 7);

        await AssertAiredAsync(db, Anime(1, Airing, 12), 7);
    }

    [Theory]
    [InlineData(Airing)]
    [InlineData("not_yet_aired")]
    [InlineData(null)]
    public async Task OnlyAFinishedShowIsCountedByItsTotal(string? airingStatus)
    {
        using var db = CreateDb();

        await AssertAiredAsync(db, Anime(1, airingStatus, 12), null);
    }

    // design D1: MyAnimeList says finished while AniList still has an episode to come.
    [Fact]
    public async Task AFinishedShowCountsAnEpisodeAniListStillHasToCome()
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, 1);
        await StoreAsync(db, 1, Now.AddDays(3), 3);

        await AssertAiredAsync(db, Anime(1, Finished, 3), 3);
    }

    [Fact]
    public async Task NoDatesAreMadeUp()
    {
        using var db = CreateDb();
        await StoreAsync(db, 1, Aired, 1);
        var anime = Anime(1, Finished, 3);

        await AssertAiredAsync(db, anime, 3);

        var service = new EpisodeScheduleService(new EpisodeAiringRepository(db), LocalTime);
        var released = LocalTime.GetLocalDate(Aired);
        Assert.Equal(1, Assert.Single((await service.ResolveOnLocalDateAsync(new List<AnimeMetadata> { anime }, released))[1]).EpisodeNumber);
        Assert.Equal(1, Assert.Single(await db.EpisodeAirings.ToListAsync()).Episode);
    }

    [Fact]
    public async Task ManyAnimeHalfOfThemFinishedTakeOneRead()
    {
        using var db = CreateDb();
        var anime = Enumerable.Range(1, 200)
            .Select(id => Anime(id, id % 2 == 0 ? Finished : Airing, 12))
            .ToList();
        foreach (var a in anime)
            db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = a.Id, Episode = 1, AirsAtUtc = Aired });
        await db.SaveChangesAsync();
        var repository = new CountingEpisodeAiringRepository(new EpisodeAiringRepository(db));
        var service = new EpisodeScheduleService(repository, LocalTime);

        var bulk = await service.EpisodesAiredAsOfAsync(anime, Now);

        Assert.Equal(1, repository.BulkReads);
        Assert.Equal(0, repository.SingleReads);
        Assert.All(anime, a => Assert.Equal(a.AiringStatus == Finished ? 12 : 1, bulk[a.Id]));
    }

    private sealed class CountingEpisodeAiringRepository(IEpisodeAiringRepository inner) : IEpisodeAiringRepository
    {
        public int SingleReads { get; private set; }
        public int BulkReads { get; private set; }

        public Task<int?> GetMaxAiredEpisodeAsync(int animeId, DateTimeOffset asOfUtc, CancellationToken ct = default)
        {
            SingleReads++;
            return inner.GetMaxAiredEpisodeAsync(animeId, asOfUtc, ct);
        }

        public Task<Dictionary<int, int>> GetMaxAiredEpisodesAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset asOfUtc, CancellationToken ct = default)
        {
            BulkReads++;
            return inner.GetMaxAiredEpisodesAsync(animeIds, asOfUtc, ct);
        }

        public Task<DateTimeOffset?> GetNextAiringInstantAsync(int animeId, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            inner.GetNextAiringInstantAsync(animeId, afterUtc, ct);
        public Task<Dictionary<int, DateTimeOffset>> GetNextAiringInstantsAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            inner.GetNextAiringInstantsAsync(animeIds, afterUtc, ct);
        public Task<List<EpisodeAiring>> GetRowsInRangeAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            inner.GetRowsInRangeAsync(animeIds, fromUtc, toUtc, ct);
        public Task ReplaceForAnimeAsync(int animeId, IReadOnlyList<EpisodeAiring> rows, CancellationToken ct = default) =>
            inner.ReplaceForAnimeAsync(animeId, rows, ct);
    }
}
