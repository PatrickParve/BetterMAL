using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Profile;

/// <summary>What the tests of deleting from the edit history (delete-edit-history-logs tasks.md
/// 2.1-2.4) share: a store, the real <see cref="ProfileService"/> over the real activity-log
/// repository (so a history read is the one the endpoint makes), and log rows added in order,
/// so the ids the store gives them follow it as a database's do.</summary>
internal static class ActivityDeletionKit
{
    public static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public static DbContextOptions<AnimeTrackerDbContext> Options(string name) =>
        new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(name).Options;

    public static AnimeTrackerDbContext CreateDb(string? name = null) => new(Options(name ?? Guid.NewGuid().ToString()));

    public static ProfileService ProfileOver(AnimeTrackerDbContext db) =>
        new(
            new EmptyEntries(),
            new ActivityLogRepository(db),
            new NoRanking(),
            new SeriesRankingLookup(db),
            new IgnoredBuilds(),
            new NoSchedule(),
            new EmptyRanking());

    public static async Task SeedAnimeAsync(AnimeTrackerDbContext db, params int[] ids)
    {
        db.AnimeMetadata.AddRange(ids.Select(id => new AnimeMetadata { Id = id, Title = $"Anime {id}" }));
        await db.SaveChangesAsync();
    }

    public static ActivityLog Row(int animeId, DateTimeOffset at, ActivityChangeType type, string? detail, int? previous = null) => new()
    {
        AnimeId = animeId, Timestamp = at, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous,
    };

    public static ActivityLog Episode(int animeId, DateTimeOffset at, int from, int to) =>
        Row(animeId, at, ActivityChangeType.EpisodeIncremented, $"Episode {to}", from);

    public static ActivityLog Score(int animeId, DateTimeOffset at, int score) =>
        Row(animeId, at, ActivityChangeType.ScoreChanged, $"Score {score}");

    public static ActivityLog Completed(int animeId, DateTimeOffset at) =>
        Row(animeId, at, ActivityChangeType.Completed, "Completed");

    /// <summary>Stores the rows in the order given, one save, so their local ids follow it.</summary>
    public static async Task AddInOrderAsync(AnimeTrackerDbContext db, params ActivityLog[] rows)
    {
        db.ActivityLogs.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private sealed class EmptyEntries : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(new List<UserAnimeEntry>());
        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class NoRanking : ITopAnimeSelectionRepository
    {
        public Task<List<int>> GetOrderedAnimeIdsAsync(CancellationToken ct = default) => Task.FromResult(new List<int>());
        public Task ReplaceOrderAsync(IReadOnlyList<int> orderedAnimeIds, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task ReplaceAllAsync(IReadOnlyList<int> animeIds, DateTimeOffset modifiedAt, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> GetModifiedAtAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class IgnoredBuilds : ISeriesBuildTrigger
    {
        public void Enqueue(int animeId) { }
        public Task<int> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class NoSchedule : IEpisodeScheduleService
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

    private sealed class EmptyRanking : IAnimeRankingService
    {
        public Task<AnimeRankingSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(AnimeRankingSnapshot.Empty);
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
