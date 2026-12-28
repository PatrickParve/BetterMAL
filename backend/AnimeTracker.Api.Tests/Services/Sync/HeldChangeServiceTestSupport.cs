using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using AnimeTracker.Api.Tests.Services.Airing;

namespace AnimeTracker.Api.Tests.Services.Sync;

// Records every SetTotal/ReportProgress call, in order, for asserting a
// bulk run's progress reporting (design.md D5: AcceptAllAsync/DeclineAllAsync
// report a total and per-item progress).
internal sealed class RecordingProgressSink : IJobProgressSink
{
    public List<int> Totals { get; } = [];
    public List<int> Progress { get; } = [];
    public void SetTotal(int total) => Totals.Add(total);
    public void ReportProgress(int done) => Progress.Add(done);
}

// Shared across the HeldChangeService test files (9.4-9.7): a configurable
// IMalClient covering exactly what HeldChangeService/EntryPushService need —
// a per-anime GetMyListStatusAsync result (or read failure) and a
// recorded/optionally-failing push. The date tests of UserAnimeEntryEditService
// read what a push sent from it too.
internal sealed class FakeHeldChangeMalClient : IMalClient
{
    private readonly Dictionary<int, MalListStatus?> _statuses = new();
    private readonly HashSet<int> _failReads = [];
    private readonly HashSet<int> _failPushes = [];

    public List<int> UpdatedAnimeIds { get; } = [];
    public List<MalListStatusUpdate> Updates { get; } = [];
    public List<int> DeletedAnimeIds { get; } = [];

    public void SetStatus(int animeId, MalListStatus? status) => _statuses[animeId] = status;
    public void FailReadFor(int animeId) => _failReads.Add(animeId);
    public void FailPushFor(int animeId) => _failPushes.Add(animeId);

    public Task<MalListStatus?> GetMyListStatusAsync(int animeId, CancellationToken ct = default)
    {
        if (_failReads.Contains(animeId))
            throw new InvalidOperationException("Simulated MyAnimeList read failure.");
        return Task.FromResult(_statuses.TryGetValue(animeId, out var status) ? status : null);
    }

    public Task<MalListStatus> UpdateMyListStatusAsync(int animeId, MalListStatusUpdate update, CancellationToken ct = default)
    {
        if (_failPushes.Contains(animeId))
            throw new InvalidOperationException("Simulated push failure.");
        UpdatedAnimeIds.Add(animeId);
        Updates.Add(update);
        return Task.FromResult(new MalListStatus());
    }

    public Task DeleteMyListStatusAsync(int animeId, CancellationToken ct = default)
    {
        if (_failPushes.Contains(animeId))
            throw new InvalidOperationException("Simulated push failure.");
        DeletedAnimeIds.Add(animeId);
        return Task.CompletedTask;
    }

    public Task<List<MalUserAnimeListEdge>> GetFullUserAnimeListAsync(Action<int>? onPageRead = null, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<MalAnimeNode> GetAnimeDetailsAsync(int animeId, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<MalPagedResponse<MalAnimeListEdge>> SearchAnimeAsync(string query, int limit = 5, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<MalPagedResponse<MalAnimeListEdge>> GetSeasonAsync(int year, string season, int limit = 100, int offset = 0, string? sort = null, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<List<MalAnimeListEdge>?> GetFullSeasonAsync(int year, string season, string? sort = null, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<MalPagedResponse<MalAnimeListEdge>> GetRankingAsync(string rankingType = "all", int limit = 100, CancellationToken ct = default) =>
        throw new NotImplementedException();
    public Task<MalPagedResponse<MalUserAnimeListEdge>> GetUserAnimeListAsync(string? status = null, int limit = 100, int offset = 0, CancellationToken ct = default) =>
        throw new NotImplementedException();
}

internal sealed class NoOpEntrySyncScheduler : IEntrySyncScheduler
{
    public void ScheduleSync(int animeId) { }
}

internal static class HeldChangeServiceTestFactory
{
    public static HeldChangeService Create(
        AnimeTrackerDbContext db, FakeHeldChangeMalClient malClient, RecordingNewEntryRefreshTrigger? trigger = null) => new(
        db,
        malClient,
        new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()),
        new EntryPushService(db, malClient, new NoOpEntrySyncScheduler(), NullLogger<EntryPushService>.Instance),
        trigger ?? new RecordingNewEntryRefreshTrigger(), NullLogger<HeldChangeService>.Instance);
}
