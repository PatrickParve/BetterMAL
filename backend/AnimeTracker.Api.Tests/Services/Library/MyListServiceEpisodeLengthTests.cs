using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Library;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Library;

// add-compare-stats task 1.4 (design.md D4): each my-list row carries the anime's stored episode
// length, so the compare page works out my Days as the profile does. The rows come through the
// real repository's lean projection, so these also fail if the field ever leaves
// GetAllForListViewAsync's field list.
public class MyListServiceEpisodeLengthTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static MyListService BuildService(AnimeTrackerDbContext db) => new(
        new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db), new FakeEpisodeScheduleService(), new NoopAiringWatchStatusService());

    [Fact]
    public async Task EachRowCarriesItsOwnAnimesStoredEpisodeLengthInSeconds()
    {
        using var db = CreateDb();
        var series = new AnimeMetadata { Id = 1, Title = "Series", AiringStatus = "finished_airing", MediaType = "tv", AverageEpisodeDurationSeconds = 1440 };
        var film = new AnimeMetadata { Id = 2, Title = "Film", AiringStatus = "finished_airing", MediaType = "movie", AverageEpisodeDurationSeconds = 6000 };
        db.AnimeMetadata.AddRange(series, film);
        db.UserAnimeEntries.AddRange(
            new UserAnimeEntry { AnimeId = 1, Anime = series, Status = WatchStatus.Completed },
            new UserAnimeEntry { AnimeId = 2, Anime = film, Status = WatchStatus.Completed });
        await db.SaveChangesAsync();

        var list = await BuildService(db).GetMyListAsync();

        Assert.Equal(1440, list.Single(i => i.AnimeId == 1).AverageEpisodeDurationSeconds);
        Assert.Equal(6000, list.Single(i => i.AnimeId == 2).AverageEpisodeDurationSeconds);
    }

    [Fact]
    public async Task AnAnimeWithNoStoredLengthArrivesWithNull()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Bare", AiringStatus = "finished_airing" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Completed });
        await db.SaveChangesAsync();

        var item = (await BuildService(db).GetMyListAsync()).Single();

        Assert.Null(item.AverageEpisodeDurationSeconds);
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

    private sealed class NoopAiringWatchStatusService : IAiringWatchStatusService
    {
        public Task SettleAsync(IReadOnlyCollection<UserAnimeEntry> entries, IReadOnlyDictionary<int, int> airedSoFarByAnimeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
