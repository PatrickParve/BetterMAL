using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>SettleAsync picks entries to move with no database access, then
/// makes one tracked read, at most one read of the log and one save for
/// however many qualify — nothing touches the database when none do (design.md
/// D5-D7).</summary>
public class AiringWatchStatusService(
    AnimeTrackerDbContext db,
    IEntrySyncScheduler syncScheduler,
    IBroadcastLocalTimeConverter localTimeConverter,
    ILogger<AiringWatchStatusService> logger,
    TimeProvider? clock = null) : IAiringWatchStatusService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private enum Direction { Reopen, Complete }

    public async Task SettleAsync(
        IReadOnlyCollection<UserAnimeEntry> entries,
        IReadOnlyDictionary<int, int> airedSoFarByAnimeId,
        CancellationToken ct = default)
    {
        // Read once, for a finish date of today and for its log record, so the
        // two never fall on different days (add-time-zone-setting-and-fix-dates
        // design D5).
        var now = _clock.GetUtcNow();
        var today = localTimeConverter.GetLocalDate(now);

        // Pass 1, no database access: pick which entries qualify from the
        // caller's own read.
        var picked = new List<(UserAnimeEntry CallerEntry, Direction Direction)>();
        foreach (var entry in entries)
        {
            // Re-open: kept to currently-airing anime, and load-bearing for
            // it — MAL lists commonly hold entries marked completed at a
            // partial count on a *finished* show (people do this on MAL's own
            // site), and dropping this guard would re-open every one of them
            // on the next page read and push watching back to MAL. Reads the
            // total rather than the aired count so a stale currently_airing
            // status can never repeatedly un-complete a run the user has
            // actually finished (design.md D3/D5).
            if (entry.Status == WatchStatus.Completed
                && entry.Anime.AiringStatus == "currently_airing"
                && !(entry.Anime.TotalEpisodes is { } reopenTotal && entry.EpisodesWatched >= reopenTotal))
            {
                picked.Add((entry, Direction.Reopen));
                continue;
            }

            // Complete: the increment path (UserAnimeEntryEditService)
            // already completes an entry the moment it reaches the total, so
            // the only entries this catches are ones that reached a total
            // *before it was known* — the AniList-fallback case (design.md
            // D6). EverythingHasAired's status arm still lets a finished show
            // with incomplete AniList airing rows complete here.
            if (entry.Status == WatchStatus.Watching
                && entry.Anime.TotalEpisodes is { } completeTotal
                && entry.EpisodesWatched >= completeTotal
                && AiredEpisodeGate.EverythingHasAired(entry.Anime, airedSoFarByAnimeId.TryGetValue(entry.AnimeId, out var aired) ? aired : null))
            {
                picked.Add((entry, Direction.Complete));
            }
        }

        if (picked.Count == 0)
            return;

        // One tracked read for every picked entry.
        var ids = picked.Select(p => p.CallerEntry.AnimeId).Distinct().ToList();
        var trackedById = await db.UserAnimeEntries.Where(e => ids.Contains(e.AnimeId)).ToDictionaryAsync(e => e.AnimeId, ct);

        // And one read of the log, for the completions that need a finish date.
        var undated = picked
            .Where(p => p.Direction == Direction.Complete
                && trackedById.TryGetValue(p.CallerEntry.AnimeId, out var entry)
                && entry is { Status: WatchStatus.Watching, CompletedAt: null })
            .Select(p => p.CallerEntry.AnimeId)
            .ToList();
        var lastEpisodeDays = undated.Count > 0 ? await ReadLastEpisodeDaysAsync(undated, ct) : [];

        // Pass 2, in caller order: re-check under the fresh read, then queue
        // the change and its log rows.
        var applied = new Dictionary<int, (UserAnimeEntry Entry, List<ActivityLog> Logs, Direction Direction)>();
        foreach (var (callerEntry, direction) in picked)
        {
            if (!trackedById.TryGetValue(callerEntry.AnimeId, out var tracked))
                continue;

            var logs = direction == Direction.Reopen
                ? TryReopen(tracked, now)
                : TryComplete(tracked, now, today, lastEpisodeDays.TryGetValue(tracked.AnimeId, out var day) ? day : null);
            if (logs.Count > 0)
                applied[callerEntry.AnimeId] = (tracked, logs, direction);
        }

        await SaveDroppingConflictsAsync(applied, ct);

        foreach (var animeId in applied.Keys)
            syncScheduler.ScheduleSync(animeId);

        foreach (var (callerEntry, _) in picked)
            if (trackedById.TryGetValue(callerEntry.AnimeId, out var tracked))
                callerEntry.Status = tracked.Status;
    }

    // The local day of the last episode I marked in each anime's present watch,
    // which its last move to Rewatching or its removal began. None where the log
    // has no such episode (fix-log-records-rewatches-and-undo design D7).
    private async Task<Dictionary<int, DateOnly>> ReadLastEpisodeDaysAsync(List<int> animeIds, CancellationToken ct)
    {
        var records = await db.ActivityLogs.AsNoTracking()
            .Where(l => animeIds.Contains(l.AnimeId)
                && (l.ChangeType == ActivityChangeType.EpisodeIncremented
                    || l.ChangeType == ActivityChangeType.Removed
                    || (l.ChangeType == ActivityChangeType.StatusChanged
                        && l.ChangeDetail != null && l.ChangeDetail.EndsWith(ActivityDetail.ToRewatching))))
            .OrderBy(l => l.Timestamp)
            .ThenBy(l => l.Id)
            .ToListAsync(ct);

        var days = new Dictionary<int, DateOnly>();
        foreach (var record in records)
        {
            if (record.ChangeType != ActivityChangeType.EpisodeIncremented)
                days.Remove(record.AnimeId);
            else if (ProfileService.ParseNewEpisodesWatched(record) > record.PreviousEpisodesWatched)
                days[record.AnimeId] = localTimeConverter.GetLocalDate(record.Timestamp);
        }

        return days;
    }

    private List<ActivityLog> TryReopen(UserAnimeEntry tracked, DateTimeOffset now)
    {
        // Re-checked under this fresh, tracked read: a concurrent settle (or
        // an interactive edit) may have already moved the entry off Completed
        // since the caller's own read resolved the condition that got us here.
        if (tracked.Status != WatchStatus.Completed)
            return [];

        tracked.Status = WatchStatus.Watching;
        tracked.PendingSync = true;
        var activityLog = new ActivityLog
        {
            AnimeId = tracked.AnimeId,
            Timestamp = now,
            ChangeType = ActivityChangeType.StatusChanged,
            ChangeDetail = ActivityDetail.StatusChange(WatchStatus.Completed, WatchStatus.Watching),
        };
        db.ActivityLogs.Add(activityLog);
        return [activityLog];
    }

    private List<ActivityLog> TryComplete(UserAnimeEntry tracked, DateTimeOffset now, DateOnly today, DateOnly? lastEpisodeDay)
    {
        // Re-checked under this fresh, tracked read for the same reason as
        // TryReopen — the entry may already have moved off Watching.
        if (tracked.Status != WatchStatus.Watching)
            return [];

        tracked.Status = WatchStatus.Completed;
        tracked.PendingSync = true;
        var activityLogs = new List<ActivityLog>
        {
            new()
            {
                AnimeId = tracked.AnimeId,
                Timestamp = now,
                ChangeType = ActivityChangeType.Completed,
                ChangeDetail = ActivityDetail.CompletedFrom(WatchStatus.Watching),
            },
        };

        // The day I watched it to its end, which may be long before its total
        // became known. Never overwrites an existing finish date, nor fills one in
        // before the start date, as UserAnimeEntryEditService's FillFinishDate
        // does. Recorded only when it isn't the day of the records themselves.
        var finishedOn = lastEpisodeDay ?? today;
        if (tracked.CompletedAt is null && !(tracked.StartedAt > finishedOn))
        {
            tracked.CompletedAt = finishedOn;
            if (finishedOn != today)
                activityLogs.Add(new ActivityLog
                {
                    AnimeId = tracked.AnimeId,
                    Timestamp = now,
                    ChangeType = ActivityChangeType.FinishDateChanged,
                    ChangeDetail = ActivityDetail.FinishDate(finishedOn),
                });
        }

        db.ActivityLogs.AddRange(activityLogs);
        return activityLogs;
    }

    private async Task SaveDroppingConflictsAsync(
        Dictionary<int, (UserAnimeEntry Entry, List<ActivityLog> Logs, Direction Direction)> applied,
        CancellationToken ct)
    {
        // This needs a loop, not one pass over ex.Entries: a failed save
        // rolls back every command in it, so the entries that didn't
        // conflict weren't saved either and still need saving again; and EF
        // raises at the first command with the wrong affected-row count and
        // stops reading results there, so a second conflicting entry in the
        // same batch only surfaces on the next attempt. Every attempt either
        // succeeds, removes at least one entry from applied, or rethrows, so
        // the loop always ends. There's no re-apply after a reload, the same
        // as before this change — the reloaded entry may still qualify, and
        // the next read or the schedule job settles it. This relies on
        // SaveChangesAsync's own transaction, so it must not run inside a
        // caller's explicit transaction.
        while (applied.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException ex)
            {
                var conflicted = ex.Entries.Select(e => e.Entity).OfType<UserAnimeEntry>().ToList();
                if (conflicted.Count == 0 || conflicted.Any(c => !applied.ContainsKey(c.AnimeId)))
                    throw;

                foreach (var entry in conflicted)
                {
                    var (_, logs, direction) = applied[entry.AnimeId];
                    applied.Remove(entry.AnimeId);
                    db.ActivityLogs.RemoveRange(logs);
                    await db.Entry(entry).ReloadAsync(ct);
                    logger.LogInformation(
                        direction == Direction.Reopen
                            ? "Anime {AnimeId} was reopened by a concurrent read; nothing further to do."
                            : "Anime {AnimeId} was settled by a concurrent read; nothing further to do.",
                        entry.AnimeId);
                }
            }
        }
    }
}
