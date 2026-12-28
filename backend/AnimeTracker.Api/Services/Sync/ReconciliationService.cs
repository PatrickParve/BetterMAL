using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Search;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Sync;

public class ReconciliationService(
    IMalClient malClient,
    AnimeTrackerDbContext db,
    ReconciliationRunGate runGate,
    IAnimeSearchIndex searchIndex,
    INewEntryRefreshTrigger newEntryRefreshTrigger,
    ILogger<ReconciliationService> logger) : IReconciliationService
{
    public async Task<ReconciliationResult> RunAsync(IJobProgressSink? progress = null, CancellationToken ct = default)
    {
        await runGate.WaitAsync(ct);
        try
        {
            return await RunLockedAsync(progress, ct);
        }
        finally
        {
            runGate.Release();
        }
    }

    private async Task<ReconciliationResult> RunLockedAsync(IJobProgressSink? progress, CancellationToken ct)
    {
        // Captured before the read so a local entry pushed while a long list
        // is being paged (and therefore absent from the edges just read) is
        // never mistaken for one MAL removed (design.md D5).
        var readStartedAt = DateTimeOffset.UtcNow;

        // MyAnimeList never says how long the list is, so this never calls
        // SetTotal — the run stays "Starting…"/"N anime read" throughout
        // (design.md D5).
        var remoteEdges = await malClient.GetFullUserAnimeListAsync(
            onPageRead: done => progress?.ReportProgress(done), ct: ct);
        var now = DateTimeOffset.UtcNow;

        var localEntries = await db.UserAnimeEntries.ToDictionaryAsync(e => e.AnimeId, ct);
        var existingAnimeIds = (await db.AnimeMetadata.Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var pendingDeletionAnimeIds = (await db.PendingEntryDeletions.Select(d => d.AnimeId).ToListAsync(ct)).ToHashSet();
        var airedInFull = await MalAiredInFull.ReadAsync(db, remoteEdges, now, ct);

        int added = 0, updated = 0, unchanged = 0, skippedPending = 0, skippedRemoval = 0, removedOnMal = 0, skippedUnrecognized = 0;
        var diffEntries = new List<PendingReconciliationDiffEntry>();
        var seenAnimeIds = new HashSet<int>();

        foreach (var edge in remoteEdges)
        {
            ct.ThrowIfCancellationRequested();
            var animeId = edge.Node.Id;

            // An anime MAL lists is never "removed on MAL", whichever branch
            // below skips it.
            seenAnimeIds.Add(animeId);

            // MAL still listing an anime whose removal hasn't been pushed yet
            // is an expected in-flight state, not a difference to review —
            // including it would offer to restore the entry the user just deleted.
            if (pendingDeletionAnimeIds.Contains(animeId))
            {
                skippedRemoval++;
                continue;
            }

            // mal-write-sync: an unrecognized status is never guessed at — the
            // anime is left out entirely, before anything (even lean metadata)
            // is written for it.
            if (!edge.ListStatus.HasRecognizedStatus())
            {
                logger.LogWarning(
                    "Reconciliation left out anime {AnimeId} whose MyAnimeList list status '{Status}' this app doesn't recognize.",
                    animeId, edge.ListStatus?.Status);
                skippedUnrecognized++;
                continue;
            }

            // Anime missing locally (e.g. added directly on MAL's site) needs a
            // metadata row cached — this is just cache data, not user data, so
            // it's added immediately rather than held for review. The my-list
            // payload only carries listing fields (no synopsis/genres/related),
            // so cache it lean: LastSyncedAt stays default and the detail page
            // fills in the rich fields via a full fetch on first visit — same as
            // a Season/Top-Anime browse row. Stamping the full ToAnimeMetadata
            // here would set LastSyncedAt on a rich-field-empty row and suppress
            // that upgrade.
            //
            // This is create-only, and deliberately stays that way: an anime
            // already cached is left untouched here, because reconciliation is
            // about the user's *entries* — refreshing an existing row's metadata
            // is the metadata refresh's job, on its own cadence. So unlike the
            // Season/Top-Anime browses, which do re-write existing rows leanly
            // and therefore now detect (spec "Every path that writes anime data
            // detects the updates it can"), there is nothing here to detect
            // against: creating a row is a first observation, and the else-path
            // writes no anime data at all. A detector call could never fire.
            if (existingAnimeIds.Add(animeId))
                db.AnimeMetadata.Add(edge.Node.ToLeanAnimeMetadata(now));

            // Read against the entry as it is here, so its status is already the one
            // the entry will end up with (design.md D2), not MAL's raw `watching`:
            // accepting a difference in some other field must not demote a rewatch.
            localEntries.TryGetValue(animeId, out var local);
            var remote = MalMappingExtensions.ToUserAnimeEntry(
                animeId, edge.ListStatus, local?.Status, airedInFull.Contains(animeId), now);

            if (local is null)
            {
                diffEntries.Add(ToDiffEntry(animeId, ReconciliationDiffChangeType.Added, remote));
                added++;
                continue;
            }

            if (local.PendingSync)
            {
                skippedPending++;
                continue;
            }

            // mal-write-sync: a Rewatching entry is pushed to MAL as `watching`
            // (design.md D4), so MAL reports it back as `watching` too — treated
            // by MalStatusResolution.MatchesRemote as matching rather than a
            // difference, so reconciliation never demotes a rewatch back to
            // Watching on that basis alone.
            if (MalStatusResolution.MatchesRemote(local, remote))
            {
                unchanged++;
                continue;
            }

            diffEntries.Add(ToDiffEntry(animeId, ReconciliationDiffChangeType.Updated, remote));
            updated++;
        }

        // PF3: a local entry MAL no longer lists is proposed for removal —
        // guarded by everything the forward walk already excludes (a pending
        // local edit, a queued removal) plus a timestamp check: an entry
        // pushed while this run's (possibly slow) list read was still in
        // flight is newer than the list just read, so it's absent from
        // seenAnimeIds through no fault of MAL's — proposing its removal
        // would be wrong (design.md D5).
        foreach (var local in localEntries.Values)
        {
            if (seenAnimeIds.Contains(local.AnimeId)) continue;
            if (local.PendingSync) continue;
            if (pendingDeletionAnimeIds.Contains(local.AnimeId)) continue;
            if (local.LastSyncedAt >= readStartedAt) continue;

            diffEntries.Add(ToDiffEntry(local.AnimeId, ReconciliationDiffChangeType.RemovedOnMal, local));
            removedOnMal++;
        }

        // Only the most recent run's diff is ever held for review — replace
        // whatever a previous, still-unreviewed run left behind.
        var previousDiffs = await db.PendingReconciliationDiffs.ToListAsync(ct);
        db.PendingReconciliationDiffs.RemoveRange(previousDiffs);

        if (diffEntries.Count > 0)
            db.PendingReconciliationDiffs.Add(new PendingReconciliationDiff { ComputedAt = now, Entries = diffEntries });

        await db.SaveChangesAsync(ct);

        // This save may have added AnimeMetadata rows for anime MAL lists
        // but this app hadn't cached — the search index must not keep
        // serving pre-run rows now that they're committed.
        searchIndex.Invalidate();

        logger.LogInformation(
            "Reconciliation complete: {Added} added, {Updated} updated, {Unchanged} unchanged, {Skipped} skipped (pending local edits), {SkippedRemovals} skipped (pending removal), {RemovedOnMal} removed on MAL, {SkippedUnrecognized} skipped (unrecognized status) — diff held for review.",
            added, updated, unchanged, skippedPending, skippedRemoval, removedOnMal, skippedUnrecognized);

        return new ReconciliationResult(added, updated, unchanged, skippedPending, skippedRemoval, removedOnMal, skippedUnrecognized);
    }

    public async Task<PendingReconciliationDiffDto?> GetPendingDiffAsync(CancellationToken ct = default)
    {
        var diff = await db.PendingReconciliationDiffs
            .Include(d => d.Entries)
            .AsNoTracking()
            .OrderByDescending(d => d.ComputedAt)
            .FirstOrDefaultAsync(ct);

        if (diff is null)
            return null;

        var animeIds = diff.Entries.Select(e => e.AnimeId).ToList();
        var titles = await db.AnimeMetadata.AsNoTracking()
            .Where(a => animeIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Title, a.PictureUrl })
            .ToDictionaryAsync(a => a.Id, ct);

        return ToDto(diff, titles.ToDictionary(kv => kv.Key, kv => (kv.Value.Title, kv.Value.PictureUrl)));
    }

    public async Task<bool> AcceptPendingDiffAsync(CancellationToken ct = default)
    {
        var diff = await db.PendingReconciliationDiffs.Include(d => d.Entries).FirstOrDefaultAsync(ct);
        if (diff is null)
            return false;

        var animeIds = diff.Entries.Select(e => e.AnimeId).ToList();
        var localEntries = await db.UserAnimeEntries
            .Where(e => animeIds.Contains(e.AnimeId))
            .ToDictionaryAsync(e => e.AnimeId, ct);

        var now = DateTimeOffset.UtcNow;
        var createdAnimeIds = new List<int>();
        foreach (var entry in diff.Entries)
        {
            localEntries.TryGetValue(entry.AnimeId, out var local);
            // Taken before an entry is created below: a new one says Watching.
            var localStatus = local?.Status;

            if (entry.ChangeType == ReconciliationDiffChangeType.RemovedOnMal)
            {
                // Already gone locally, or edited/pushed since this diff was
                // computed — either way there's nothing this removal should
                // still do (design.md D6).
                if (local is null || local.PendingSync || local.LastSyncedAt > diff.ComputedAt)
                    continue;

                // MyAnimeList is already in this state, so nothing is pushed;
                // this is a sync path, so nothing is recorded in ActivityLog
                // (activity-recording: "The sync paths record nothing"), and
                // no PendingEntryDeletion is queued since there's nothing left
                // to push.
                db.UserAnimeEntries.Remove(local);
                continue;
            }

            if (local is not null)
            {
                // Mirror the compute-time guard: don't let a stale diff overwrite a
                // local edit made (and not yet pushed) after this diff was computed.
                if (local.PendingSync)
                    continue;
            }
            else
            {
                local = new UserAnimeEntry { AnimeId = entry.AnimeId };
                db.UserAnimeEntries.Add(local);
                createdAnimeIds.Add(entry.AnimeId);
            }

            // Re-resolve against the entry as it stands now, not as it stood
            // when the diff was computed (design.md D2) — it may have become a
            // rewatch in the meantime, and a stale diff must not demote that.
            local.Status = MalStatusResolution.ResolveAgainstLocal(localStatus, entry.Status);
            local.EpisodesWatched = entry.EpisodesWatched;
            local.MyScore = entry.MyScore;
            local.StartedAt = entry.StartedAt;
            local.CompletedAt = entry.CompletedAt;
            local.RewatchCount = entry.RewatchCount;
            local.PendingSync = false;
            local.LastSyncedAt = now;
        }

        db.PendingReconciliationDiffs.Remove(diff);
        await db.SaveChangesAsync(ct);

        // Each new entry is queued once it is saved, so the acceptance doesn't
        // wait on a fetch and the worker sees the entry; a burst of them is
        // fetched as one batch.
        foreach (var animeId in createdAnimeIds)
            newEntryRefreshTrigger.Enqueue(animeId);
        return true;
    }

    public async Task<bool> CancelPendingDiffAsync(CancellationToken ct = default)
    {
        var diffs = await db.PendingReconciliationDiffs.ToListAsync(ct);
        if (diffs.Count == 0)
            return false;

        db.PendingReconciliationDiffs.RemoveRange(diffs);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static PendingReconciliationDiffEntry ToDiffEntry(int animeId, ReconciliationDiffChangeType changeType, UserAnimeEntry values) => new()
    {
        AnimeId = animeId,
        ChangeType = changeType,
        Status = values.Status,
        EpisodesWatched = values.EpisodesWatched,
        MyScore = values.MyScore,
        StartedAt = values.StartedAt,
        CompletedAt = values.CompletedAt,
        RewatchCount = values.RewatchCount,
    };

    private static PendingReconciliationDiffDto ToDto(
        PendingReconciliationDiff diff, IReadOnlyDictionary<int, (string Title, string? PictureUrl)> titles) => new(
        diff.Id,
        diff.ComputedAt,
        diff.Entries.Select(e =>
        {
            var (title, pictureUrl) = titles.TryGetValue(e.AnimeId, out var found) ? found : (e.AnimeId.ToString(), null);
            return new PendingReconciliationDiffEntryDto(
                e.AnimeId, title, pictureUrl, e.ChangeType.ToString(), e.Status.ToString(),
                e.EpisodesWatched, e.MyScore, e.StartedAt, e.CompletedAt, e.RewatchCount);
        }).ToList());
}
