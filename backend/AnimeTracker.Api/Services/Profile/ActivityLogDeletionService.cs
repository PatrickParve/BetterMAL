using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Profile;

public interface IActivityLogDeletionService
{
    /// <summary>Deletes the stored log records carrying these ids, and remembers their ids
    /// as deleted. An id that matches no stored record is ignored and not remembered.</summary>
    Task DeleteAsync(IReadOnlyCollection<Guid> logIds, CancellationToken ct = default);
}

/// <summary>Deletes activity-log records and remembers their identifiers, in one save, so
/// either both happen or neither does (spec `data-persistence` "Deleted log records are
/// remembered by identifier", delete-edit-history-logs design D4).
///
/// It changes the history and nothing else: no list entry, ranking position or pending-sync
/// mark is touched, nothing is sent or queued to MyAnimeList, and the deletion is not itself
/// recorded in the log (spec `activity-recording` "Recorded changes can be deleted").</summary>
public class ActivityLogDeletionService(AnimeTrackerDbContext db) : IActivityLogDeletionService
{
    // Another tab or an import deleting the same record between the read and the save
    // makes the save fail on the missing row or the duplicate key; the deletion then
    // starts over from a fresh read, where that record is already gone.
    private const int MaxAttempts = 3;

    public async Task DeleteAsync(IReadOnlyCollection<Guid> logIds, CancellationToken ct = default)
    {
        var ids = logIds.Distinct().ToList();
        if (ids.Count == 0)
            return;

        for (var attempt = 1; ; attempt++)
        {
            // Nothing from the failed attempt may survive into this one.
            db.ChangeTracker.Clear();

            if (!await PrepareAsync(db, ids, ct))
                return;

            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // fall through to a fresh read
            }
        }
    }

    /// <summary>Prepares a deletion on the context and saves nothing, so that an edit can delete
    /// records in its own save, with whatever else that holds: all of it happens or none
    /// (fix-log-records-rewatches-and-undo design D12).</summary>
    /// <returns>Whether any of the ids matches a stored record.</returns>
    public static async Task<bool> PrepareAsync(AnimeTrackerDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var stored = await db.ActivityLogs.Where(l => ids.Contains(l.EventId)).ToListAsync(ct);
        if (stored.Count == 0)
            return false;

        // An id is remembered at most once. None of these should be remembered already,
        // since a stored record never carries one, but a second row for one would turn
        // the deletion into a duplicate-key failure it could never get past.
        var alreadyRemembered = (await db.DeletedActivityLogs
            .Where(d => ids.Contains(d.EventId)).Select(d => d.EventId).ToListAsync(ct)).ToHashSet();

        db.ActivityLogs.RemoveRange(stored);
        db.DeletedActivityLogs.AddRange(stored
            .Select(l => l.EventId)
            .Where(id => !alreadyRemembered.Contains(id))
            .Select(id => new DeletedActivityLog { EventId = id }));
        return true;
    }
}
