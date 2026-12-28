using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>The one answer to "is this entry a rewatch?" (fix-log-records-rewatches-and-undo
/// design D8). A Rewatching entry is one. So is an On hold or Dropped one whose anime has aired in
/// full, if it has a finish date or was Rewatching when I set it aside. No other status is, and a
/// rewatch count says nothing by itself.</summary>
public static class RewatchCheck
{
    /// <summary>Asks about the entry as it is given, so an edit has to ask before it changes it.
    /// Reads the activity log only where the entry itself can't tell.</summary>
    public static async Task<bool> IsRewatchAsync(
        AnimeTrackerDbContext db, AnimeMetadata anime, UserAnimeEntry entry, int? episodesAired, CancellationToken ct = default)
    {
        if (entry.Status == WatchStatus.Rewatching)
            return true;

        if (entry.Status is not (WatchStatus.OnHold or WatchStatus.Dropped)
            || !AiredEpisodeGate.EverythingHasAired(anime, episodesAired))
            return false;

        return entry.CompletedAt is not null || await WasRewatchingWhenSetAsideAsync(db, entry.AnimeId, ct);
    }

    // The last change of the anime's status decides, passing over moves between On hold and
    // Dropped. A sync logs none, so a rewatch that one set aside isn't known as one (design D14).
    private static async Task<bool> WasRewatchingWhenSetAsideAsync(AnimeTrackerDbContext db, int animeId, CancellationToken ct)
    {
        var onHoldToDropped = ActivityDetail.StatusChange(WatchStatus.OnHold, WatchStatus.Dropped);
        var droppedToOnHold = ActivityDetail.StatusChange(WatchStatus.Dropped, WatchStatus.OnHold);

        var setAside = await db.ActivityLogs.AsNoTracking()
            .Where(l => l.AnimeId == animeId
                && (l.ChangeType == ActivityChangeType.StatusChanged
                    || l.ChangeType == ActivityChangeType.Completed
                    || l.ChangeType == ActivityChangeType.Added
                    || l.ChangeType == ActivityChangeType.Removed)
                && l.ChangeDetail != onHoldToDropped
                && l.ChangeDetail != droppedToOnHold)
            .OrderByDescending(l => l.Timestamp)
            .ThenByDescending(l => l.Id)
            .FirstOrDefaultAsync(ct);

        return setAside is not null && ActivityDetail.SetsRewatchAside(setAside);
    }
}
