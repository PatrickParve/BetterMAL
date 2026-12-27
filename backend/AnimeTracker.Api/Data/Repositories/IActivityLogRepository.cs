using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;

namespace AnimeTracker.Api.Data.Repositories;

/// <summary>Read-only access to the activity feed. Backs every page read —
/// never call the MAL client on a render path.</summary>
public interface IActivityLogRepository
{
    Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default);

    /// <summary>Every log newer than <paramref name="cutoffUtc"/>, most recent
    /// first, bounded by <paramref name="maxRows"/> as a safety valve — backs
    /// the "Latest updates" feed's 30-day window. Ordering matches <see
    /// cref="GetRecentAsync"/> (<c>Timestamp desc, Id desc</c>); that ordering
    /// is not optional, since <see
    /// cref="AnimeTracker.Api.Services.Profile.ProfileService.BuildActivityFeed"/>'s
    /// completion/score merge depends on rows arriving in this exact
    /// order.</summary>
    Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default);

    /// <summary>Full history, most recent first — backs the "Latest updates"
    /// box's edit-history overlay.</summary>
    Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Every <see cref="ActivityChangeType.EpisodeIncremented"/> row
    /// in range, oldest first (Timestamp, then Id), whose Timestamp falls in the
    /// half-open instant range [fromUtc, toUtc) — the log holds only changes made
    /// in the app, so every row is mine. A lowering of the count is such a row too.
    /// Also returned are the rows that start a new viewing: a <see
    /// cref="ActivityChangeType.Removed"/> row and a <see
    /// cref="ActivityChangeType.StatusChanged"/> row moving the entry to
    /// Rewatching (the watching days read them, taste-stats "A period's watching
    /// days"); every other consumer ignores rows that are not episode progress.
    /// Backs the recap's per-period logged-progress arm (list-recaps "Dynamic time
    /// filter", design.md decision 3/5) — raw rows, not yet reduced to a per-anime
    /// figure, since <see cref="AnimeTracker.Api.Services.Recap.RecapWatchLog"/>
    /// does that reduction.</summary>
    Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>The records that what I watched is counted from (<see
    /// cref="AnimeTracker.Api.Services.Watching.WatchedEpisodes"/>), oldest first (Timestamp,
    /// then Id): every change of an episode count, every completion and removal, and every move
    /// to Rewatching. No range: the whole log, whatever period is asked about, because a later
    /// day can take back an earlier one's episodes. The default implementation is as <see
    /// cref="GetFirstTimestampAsync"/>'s.</summary>
    async Task<List<ActivityLog>> GetWatchRecordsAsync(CancellationToken ct = default) =>
        (await GetAllOldestFirstAsync(ct))
            .Where(l => l.ChangeType is ActivityChangeType.EpisodeIncremented
                    or ActivityChangeType.Completed
                    or ActivityChangeType.Removed
                || ActivityDetail.MovesToRewatching(l))
            .ToList();

    /// <summary>Every record, oldest first: <see cref="GetRecentAsync"/> and
    /// <see cref="GetAllAsync"/>'s <c>(Timestamp, Id)</c> descending order,
    /// reversed. That order is what lets an import reproduce each save's
    /// internal order (device-transfer). No <c>Include</c>: the export reads
    /// anime ids only, never anime metadata.</summary>
    Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default);

    /// <summary>When the log began: the instant of its earliest record of any kind, or
    /// null while it holds none. A year's Wrapped gives a month's episodes, and an anime's
    /// rewatch count, only for a time the log covers (redesign-wrapped-data design.md
    /// D3). The default implementation reads the whole log, so a test double need not
    /// restate it; any implementation backed by a database MUST override it.</summary>
    async Task<DateTimeOffset?> GetFirstTimestampAsync(CancellationToken ct = default) =>
        (await GetAllOldestFirstAsync(ct)).FirstOrDefault()?.Timestamp;

    /// <summary>What the log says of these anime being rewatched, oldest first (Timestamp,
    /// then Id): every move to Rewatching and every <see
    /// cref="ActivityChangeType.RewatchCountChanged"/> row. No end date, because a past
    /// year's Wrapped has to see whether an anime was rewatched again after its period
    /// (redesign-wrapped-data design.md D3/D6). The default implementation is as <see
    /// cref="GetFirstTimestampAsync"/>'s.</summary>
    async Task<List<ActivityLog>> GetRewatchRecordsAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default) =>
        (await GetAllOldestFirstAsync(ct))
            .Where(l => animeIds.Contains(l.AnimeId)
                && (l.ChangeType == ActivityChangeType.RewatchCountChanged || ActivityDetail.MovesToRewatching(l)))
            .ToList();
}
