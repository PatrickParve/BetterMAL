using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>Applies list-entry edits with the app's business rules
/// (start/complete date lifecycle, unknown-episode completion guard, activity
/// logging, sync triggering). Reads/writes the DbContext directly with
/// tracking — unlike the read-only repositories that back page renders, this
/// is the write path.</summary>
public class UserAnimeEntryEditService(
    AnimeTrackerDbContext db,
    IEntrySyncScheduler syncScheduler,
    IEpisodeScheduleService scheduleService,
    INewEntryRefreshTrigger newEntryRefreshTrigger,
    IAnimeRankingService rankingService,
    IBroadcastLocalTimeConverter localTimeConverter,
    IServiceScopeFactory scopeFactory,
    ILogger<UserAnimeEntryEditService> logger,
    TimeProvider? clock = null) : IUserAnimeEntryEditService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<UserAnimeEntryDto> UpdateEntryAsync(int animeId, UserAnimeEntryEditRequest request, CancellationToken ct = default)
    {
        var anime = await db.AnimeMetadata.FirstOrDefaultAsync(a => a.Id == animeId, ct)
            ?? throw new AnimeNotFoundException(animeId);

        var entry = await db.UserAnimeEntries.FirstOrDefaultAsync(e => e.AnimeId == animeId, ct);
        var isNew = entry is null;
        if (entry is null)
        {
            entry = new UserAnimeEntry { AnimeId = animeId, Status = WatchStatus.PlanToWatch };
            db.UserAnimeEntries.Add(entry);

            // Re-adding an anime cancels any removal still queued for it —
            // otherwise a delete that failed while offline could fire on the
            // next retry sweep and erase the entry just recreated.
            var pendingDeletion = await db.PendingEntryDeletions.FirstOrDefaultAsync(d => d.AnimeId == animeId, ct);
            if (pendingDeletion is not null)
                db.PendingEntryDeletions.Remove(pendingDeletion);
        }

        // Read once, for the dates filled in and for their log records, so the
        // two never fall on different days (add-time-zone-setting-and-fix-dates
        // design D5).
        var now = _clock.GetUtcNow();
        var today = localTimeConverter.GetLocalDate(now);
        var changes = new List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)>();

        // Lowering the count takes back the raises of the last hour that it goes below. What is
        // left of the edit then starts from the entry as it was before them.
        var takesBack = await TakeRaisesBackAsync(request, entry, anime, now, ct);

        // Captured before either Apply* runs: the editor always resends the
        // status it loaded with (never omits it), so this is the only reliable
        // way to tell "no explicit status change requested" from a real one once
        // ApplyEpisodesWatched may have already flipped entry.Status itself.
        var originalStatus = entry.Status;
        var originalEpisodesWatched = entry.EpisodesWatched;
        var originalRewatchCount = entry.RewatchCount;

        // Save in the completion prompt with the score the anime already has.
        // Only its record comes of it: the log couldn't tell Save from Cancel
        // without one, and the score didn't change
        // (fix-log-records-rewatches-and-undo design D13).
        var confirmsScore = request is { ScoresCompletion: true, MyScore: > 0 } && request.MyScore == entry.MyScore;

        // Resolved once so every Apply* step below gates against the same
        // answer (design.md D1/D2) — this is the same call
        // ApplyEpisodesWatchedAsync made on its own before this change.
        var airedSoFar = await scheduleService.EpisodesAiredAsOfAsync(anime, now, ct);
        var hasAired = AiredEpisodeGate.HasAired(anime, airedSoFar);

        // Of the entry as it was before this edit.
        var isRewatch = await RewatchCheck.IsRewatchAsync(db, anime, entry, airedSoFar, ct);

        // An anime that has aired in full can't become Watching while it has a finish
        // date, by the one this save ends with (fix-log-records-rewatches-and-undo
        // design D8). So raising the count of one I had set aside makes it Rewatching
        // where this same edit gives the date too.
        var watchingIsRuledOut = (request.HasCompletedAt ? request.CompletedAt : entry.CompletedAt) is not null
            && AiredEpisodeGate.HasAiredInFull(anime, airedSoFar);
        var resumesAs = originalStatus is WatchStatus.OnHold or WatchStatus.Dropped && (isRewatch || watchingIsRuledOut)
            ? WatchStatus.Rewatching
            : WatchStatus.Watching;

        // The quick raises before this one. Whether a row's last episode finished the rewatch
        // may depend on them, and a No to that question takes them back
        // (fix-log-records-rewatches-and-undo design D10).
        var run = isRewatch
            && (request.RewatchFinished == false || (request.Status is null && request.EpisodesWatched == anime.TotalEpisodes))
            ? RewatchRun.Before(await ReadLogAsync(animeId, ct), originalEpisodesWatched, request.AskedAt ?? now)
            : null;

        ApplyEpisodesWatched(
            request, entry, anime, animeId, originalStatus, isRewatch, run, resumesAs, today, airedSoFar, hasAired, changes);
        ApplyStatus(
            request, entry, anime, animeId, originalStatus, isRewatch, run, watchingIsRuledOut, originalEpisodesWatched, today, airedSoFar,
            hasAired, changes);
        ApplyPickUp(request, entry, asRewatch: hasAired && (isRewatch || watchingIsRuledOut), changes);
        ApplyDates(request, entry, today, changes);
        ApplyScore(request, entry, animeId, hasAired, changes);
        ApplyRewatchCount(request, entry, animeId, originalRewatchCount, hasAired, changes);

        // An addition is one record. The episodes marked with it are the one
        // thing recorded beside it.
        var records = !isNew ? changes :
        [
            (ActivityChangeType.Added, ActivityDetail.Added(entry.Status), null),
            .. changes.Where(c => c.Type == ActivityChangeType.EpisodeIncremented && AdditionMarksEpisodes(entry, today)),
        ];
        if (confirmsScore)
            records = [.. records, (ActivityChangeType.ScoreChanged, ActivityDetail.Score(entry.MyScore), null)];

        foreach (var (type, detail, previousEpisodesWatched) in records)
            db.ActivityLogs.Add(new ActivityLog
            {
                AnimeId = animeId,
                Timestamp = now,
                ChangeType = type,
                ChangeDetail = detail,
                PreviousEpisodesWatched = previousEpisodesWatched,
            });

        // Answered No, and so backed out: the quick raises leave the log in this same save
        // (design D12).
        if (run is not null && request.RewatchFinished == false && entry.Status == WatchStatus.Completed)
            await ActivityLogDeletionService.PrepareAsync(db, run.Records.Select(l => l.EventId).ToList(), ct);

        // Also where the entry ends as it began: MyAnimeList may have the raise by now.
        var triggersSync = isNew || takesBack || changes.Count > 0;
        if (triggersSync)
        {
            entry.PendingSync = true;

            // A deliberate edit is current by definition and supersedes
            // whatever stale value was held (design.md D15) — unlike
            // AiringWatchStatusService's automatic transitions, which leave a
            // hold in place since they are inferences, not statements of intent.
            entry.HeldForReviewAt = null;
        }

        await db.SaveChangesAsync(ct);

        // list-editing "A saved score places the anime in the ranking"
        // (design.md D6): runs once the score itself is durably saved, so a
        // failure here never leaves a save half-applied from the caller's
        // perspective — the whole UpdateEntryAsync call still fails and the
        // client never sees success without both. Only a genuine score
        // change places anything; re-saving the same score is a no-op here
        // exactly as ApplyScore already made it one for the entry itself.
        if (changes.Any(c => c.Type == ActivityChangeType.ScoreChanged) && entry.MyScore is { } placedScore)
            await rankingService.PlaceLastInTierAsync(animeId, placedScore, ct);

        if (triggersSync)
            syncScheduler.ScheduleSync(animeId);

        // Fire-and-forget: any anime just added gets its data fetched now
        // (full MyAnimeList detail if it never had one, then its episode
        // history) rather than waiting for the hourly catch-up or the metadata
        // job, without delaying this response on either round-trip.
        if (isNew)
            newEntryRefreshTrigger.Enqueue(animeId);

        return UserAnimeEntryDto.FromEntity(entry);
    }

    // Puts the entry back and prepares what leaves the log and what is written to it, for this
    // edit's own save (fix-log-records-rewatches-and-undo design D11, D12). Not when the edit
    // chooses Completed or Rewatching, which say themselves what the count becomes.
    private async Task<bool> TakeRaisesBackAsync(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, AnimeMetadata anime, DateTimeOffset now, CancellationToken ct)
    {
        if (request.EpisodesWatched is not { } newEpisodes || newEpisodes >= entry.EpisodesWatched
            || (request.Status is WatchStatus.Completed or WatchStatus.Rewatching && request.Status != entry.Status))
            return false;

        var log = await ReadLogAsync(entry.AnimeId, ct);
        if (RaiseTakeBack.Plan(EntrySnapshot.Of(entry), log, newEpisodes, anime.TotalEpisodes, now, localTimeConverter) is not { } plan)
            return false;

        // The stored status, sent along, is what an editor shows and not one I chose.
        if (request.Status == entry.Status)
            request.Status = null;

        entry.Status = plan.Entry.Status;
        entry.EpisodesWatched = plan.Entry.EpisodesWatched;
        entry.StartedAt = plan.Entry.StartedAt;
        entry.CompletedAt = plan.Entry.CompletedAt;
        entry.RewatchCount = plan.Entry.RewatchCount;
        await ActivityLogDeletionService.PrepareAsync(db, plan.Deleted.Select(l => l.EventId).ToList(), ct);
        db.ActivityLogs.AddRange(plan.Written);
        return true;
    }

    // The anime's records, newest first.
    private Task<List<ActivityLog>> ReadLogAsync(int animeId, CancellationToken ct) =>
        db.ActivityLogs
            .Where(l => l.AnimeId == animeId)
            .OrderByDescending(l => l.Timestamp)
            .ThenByDescending(l => l.Id)
            .ToListAsync(ct);

    public async Task<EntryResumeDto> GetResumeAsync(int animeId, CancellationToken ct = default)
    {
        var anime = await db.AnimeMetadata.AsNoTracking().FirstOrDefaultAsync(a => a.Id == animeId, ct)
            ?? throw new AnimeNotFoundException(animeId);
        var entry = await db.UserAnimeEntries.AsNoTracking().FirstOrDefaultAsync(e => e.AnimeId == animeId, ct)
            ?? throw new EntryNotFoundException(animeId);

        var airedSoFar = await scheduleService.EpisodesAiredAsOfAsync(anime, _clock.GetUtcNow(), ct);
        return new EntryResumeDto(
            await RewatchCheck.IsRewatchAsync(db, anime, entry, airedSoFar, ct) ? WatchStatus.Rewatching : WatchStatus.Watching);
    }

    public async Task RemoveEntryAsync(int animeId, CancellationToken ct = default)
    {
        var entry = await db.UserAnimeEntries.FirstOrDefaultAsync(e => e.AnimeId == animeId, ct)
            ?? throw new EntryNotFoundException(animeId);

        var now = _clock.GetUtcNow();
        db.UserAnimeEntries.Remove(entry);
        db.ActivityLogs.Add(new ActivityLog
        {
            AnimeId = animeId,
            Timestamp = now,
            ChangeType = ActivityChangeType.Removed,
            ChangeDetail = ActivityDetail.Removed,
        });
        db.PendingEntryDeletions.Add(new PendingEntryDeletion { AnimeId = animeId, RequestedAt = now });

        await db.SaveChangesAsync(ct);

        // A removed entry has nothing left to coalesce with, so push it now
        // instead of through the edit debounce — fire-and-forget (like
        // newEntryRefreshTrigger.Enqueue above) so the response doesn't wait on
        // MAL. Runs in its own scope since this request's DbContext will be
        // disposed once the response returns.
        _ = PushRemovalAsync(animeId);
    }

    private async Task PushRemovalAsync(int animeId)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var pushService = scope.ServiceProvider.GetRequiredService<IEntryPushService>();
            await pushService.PushPendingDeletionAsync(animeId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Immediate removal push failed for anime {AnimeId}; it remains pending.", animeId);
        }
    }

    // design.md D4: the one completion gate shared by the automatic
    // (ApplyEpisodesWatched) and explicit (ApplyStatus) paths, so they can
    // never disagree about when a run is done.
    private static bool CanComplete(AnimeMetadata anime, int? airedSoFar, bool hasAired) =>
        hasAired && anime.TotalEpisodes is not null && AiredEpisodeGate.EverythingHasAired(anime, airedSoFar);

    // The finish date a completion fills in, shared by the same two paths. Only
    // where the entry has none, and only where the request says nothing about it,
    // so one it leaves empty on purpose stays empty
    // (add-time-zone-setting-and-fix-dates design D5). Skipped too where the
    // entry's start date will be later than today, which a move to a time zone
    // further west allows for a few hours: ApplyDates would refuse the whole edit
    // over a date the user never entered.
    private static void FillFinishDate(UserAnimeEntryEditRequest request, UserAnimeEntry entry, DateOnly today)
    {
        var resolvedStartedAt = request.HasStartedAt ? request.StartedAt : entry.StartedAt;
        if (entry.CompletedAt is null && !request.HasCompletedAt && !(resolvedStartedAt > today))
            entry.CompletedAt = today;
    }

    // Whether I finished the rewatch that this edit ends
    // (fix-log-records-rewatches-and-undo design D10). The answer says so where it was
    // asked, and in the editor, which alone sends a status, a raised rewatch count. On a
    // row the last episode says it by itself, unless I got there in a rush.
    private static bool FinishesRewatch(UserAnimeEntryEditRequest request, UserAnimeEntry entry, RewatchRun? run, int total)
    {
        if (request.RewatchFinished is { } answer)
            return answer;
        if (request.Status is not null)
            return request.RewatchCount > entry.RewatchCount;

        return !run!.IsRushTo(total) ? true : throw new RewatchFinishedQuestionException(entry.RewatchCount, run.At);
    }

    // Takes a rewatch to Completed, shared by the same two paths. It never fills in a finish
    // date: that is the first watch's, also when nobody knows it (design D7). One I didn't
    // finish keeps its rewatch count, and its record the count before the run that led here.
    private static void EndRewatch(
        UserAnimeEntry entry, WatchStatus originalStatus, bool finished, RewatchRun? run, int originalEpisodesWatched, int total,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        var episodesBefore = finished ? originalEpisodesWatched : run?.From ?? originalEpisodesWatched;
        changes.AddRange(RewatchEnding.Records(originalStatus, finished, episodesBefore, total));

        entry.EpisodesWatched = total;
        entry.Status = WatchStatus.Completed;
        if (finished)
            entry.RewatchCount++;
    }

    // Whether the episodes an anime is added with were watched now: as Watching,
    // or as Completed today. With another finish date, or none, the finish date
    // speaks for the whole watch, and On hold or Dropped says where I left it.
    private static bool AdditionMarksEpisodes(UserAnimeEntry entry, DateOnly today) =>
        entry.Status == WatchStatus.Watching
        || (entry.Status == WatchStatus.Completed && entry.CompletedAt == today);

    // Whether the episodes that choosing Completed for a first watch fills in get a
    // record. Not when I don't know when I finished it, which the request says by
    // leaving the finish date empty. And not where nothing was marked and the anime
    // had a finish date before: that counts the whole watch, and a record would
    // count it twice.
    private static bool RecordsFilledInEpisodes(UserAnimeEntryEditRequest request, UserAnimeEntry entry, int originalEpisodesWatched) =>
        !(request.HasCompletedAt && request.CompletedAt is null)
        && (originalEpisodesWatched > 0 || entry.CompletedAt is null);

    private static void ApplyEpisodesWatched(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, AnimeMetadata anime, int animeId, WatchStatus originalStatus, bool isRewatch,
        RewatchRun? run, WatchStatus resumesAs, DateOnly today, int? airedSoFar, bool hasAired,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        if (request.EpisodesWatched is not { } newEpisodes || newEpisodes == entry.EpisodesWatched)
            return;

        // Choosing Rewatching starts over at 0, whatever count comes with it. The
        // editor also sends it for a rewatch picked up again, because it sends what its
        // status control shows. The raised count tells that apart, and is kept
        // (fix-log-records-rewatches-and-undo design D8).
        var picksUpRewatch = resumesAs == WatchStatus.Rewatching && newEpisodes > entry.EpisodesWatched;
        if (request.Status == WatchStatus.Rewatching && originalStatus != WatchStatus.Rewatching && !picksUpRewatch)
            return;

        if (newEpisodes < 0)
            throw new EntryEditRejectedException("Episodes watched cannot be negative.");

        // Cap against what's actually out, not just the eventual total: a
        // still-airing show can't be watched past its aired-so-far count even
        // once its total episode count is known. The lower of the two wins
        // when both are known, so stored airing data reporting more episodes
        // than the published total (AniList grouping two MAL entries into
        // one, or numbering a season continuously from an earlier one) never
        // raises the ceiling past the total (design.md D3/D4 of
        // fix-auto-date-fill-and-episode-cap — frontend counterpart:
        // episodeCeiling in frontend/src/utils/anime.ts). A finished show has
        // no stored rows in the future, so airedSoFar already resolves to its
        // last stored episode — either figure alone stands in for the other
        // when only one is known. An anime that has aired no episode has no
        // fallback: its ceiling is 0 outright (gate-editing-on-aired-episodes
        // design.md D1).
        var maxEpisodes = !hasAired ? 0
            : airedSoFar is { } aired && anime.TotalEpisodes is { } total ? Math.Min(aired, total)
            : airedSoFar ?? anime.TotalEpisodes;
        if (maxEpisodes is { } cap && newEpisodes > cap)
        {
            if (!hasAired)
                throw new EpisodesWatchedRequiresAiredEpisodeException(animeId);
            throw new EntryEditRejectedException($"Episodes watched cannot exceed the number of episodes available ({cap}).");
        }

        var previousEpisodesWatched = entry.EpisodesWatched;

        // Watching every episode out marks the show completed, mirroring MAL's own UI,
        // unless this same request is already setting a different status explicitly,
        // which Rewatching isn't here: only a rewatch picked up again gets this far
        // with it. The completion target is always the anime's total (design.md D4) —
        // never the aired-so-far count. The cap above already guarantees an
        // entry can only reach the total once every episode has aired, so
        // using the total here (rather than a currently-airing-only aired
        // count) never lets a partial run complete early.
        var completionTarget = anime.TotalEpisodes;
        var leavesStatusToTheCount = request.Status is null || request.Status == originalStatus || request.Status == WatchStatus.Rewatching;
        var reachesTheEnd = leavesStatusToTheCount && originalStatus != WatchStatus.Completed
            && newEpisodes == completionTarget && CanComplete(anime, airedSoFar, hasAired);

        // Null where this edit doesn't end a rewatch. An entry is one only once its anime has
        // aired in full, so newEpisodes is always the real total where it reaches the end.
        // Choosing Completed is ApplyStatus's to do.
        bool? finishesRewatch = isRewatch && (reachesTheEnd || request.Status == WatchStatus.Completed)
            ? FinishesRewatch(request, entry, run, newEpisodes)
            : null;

        // The finish date this entry will hold once the whole request is
        // applied — the value it's arriving with, or the one already stored
        // otherwise (design.md D1).
        var resolvedCompletedAt = request.HasCompletedAt ? request.CompletedAt : entry.CompletedAt;

        // Started-date rule fires on the 0 -> >0 transition, and fills only
        // where the user has said nothing about either date: skipped
        // whenever a start date is already stored or this same request
        // supplies one (even to clear it — ApplyDates would overwrite
        // whatever the fill wrote anyway, so filling first is a no-op in
        // outcome — design.md D2), and skipped whenever a finish date will
        // stand once this request is applied, stored or supplied here. A
        // finish date means this is a rewatch's first episode or a backfill
        // rather than a first start, and filling today would otherwise trip
        // ApplyDates's "Finish date cannot be earlier than start date" check
        // over a pair the user never entered. Backing out of a rewatch starts nothing.
        if (entry.EpisodesWatched == 0 && newEpisodes > 0
            && entry.StartedAt is null && !request.HasStartedAt
            && resolvedCompletedAt is null
            && finishesRewatch != false)
            entry.StartedAt = today;

        // One I had set aside is picked up and finished in the same edit.
        if (reachesTheEnd && finishesRewatch is { } finished)
        {
            EndRewatch(entry, originalStatus, finished, run, previousEpisodesWatched, newEpisodes, changes);
            return;
        }

        entry.EpisodesWatched = newEpisodes;

        // Choosing Completed fills in the rest too, and ApplyStatus records it
        // all as one raise.
        if (request.Status != WatchStatus.Completed || originalStatus == WatchStatus.Completed)
            changes.Add((ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(newEpisodes), previousEpisodesWatched));

        if (reachesTheEnd)
        {
            entry.Status = WatchStatus.Completed;
            FillFinishDate(request, entry, today);
            changes.Add((ActivityChangeType.Completed, ActivityDetail.CompletedFrom(originalStatus), null));
        }
        // The strict Completed rule (design.md D3): a count drop moves the
        // entry out of Completed — into Rewatching where a rewatch is
        // possible (the anime has finished airing and this same entry, still
        // Completed here, always satisfies D0's "finished once" clause),
        // Watching otherwise — which is also the only outcome for a
        // currently-airing anime, since Rewatching's own eligibility rule
        // refuses anything that hasn't finished airing.
        else if (leavesStatusToTheCount && originalStatus == WatchStatus.Completed && newEpisodes < completionTarget)
        {
            entry.Status = RewatchingEligibility.IsEligible(anime, entry, airedSoFar) ? WatchStatus.Rewatching : WatchStatus.Watching;
            changes.Add((ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(originalStatus, entry.Status), null));
        }

        // Resuming (design.md D4): raising the count without reaching everything
        // available is a statement that the anime is being watched now, or watched
        // again where it is a rewatch I had set aside. Unlike the two rules above, this
        // one still applies when the target is unknown, since a raise can then reach
        // nothing by definition. HasStatus (not just Status) gates this so an
        // explicit resend of the stored status suppresses the rule (design.md D5),
        // which the two rules above don't need since an equal Status leaves them
        // alone regardless. Rewatching only says what the rule does by itself.
        if (newEpisodes > previousEpisodesWatched
            && newEpisodes != completionTarget
            && originalStatus is not (WatchStatus.Watching or WatchStatus.Rewatching or WatchStatus.Completed)
            && (!request.HasStatus || request.Status == WatchStatus.Rewatching))
        {
            entry.Status = resumesAs;
            changes.Add((ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(originalStatus, entry.Status), null));
        }
    }

    private static void ApplyStatus(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, AnimeMetadata anime, int animeId, WatchStatus originalStatus, bool isRewatch,
        RewatchRun? run, bool watchingIsRuledOut, int originalEpisodesWatched, DateOnly today, int? airedSoFar, bool hasAired,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        if (request.Status is not { } newStatus || newStatus == originalStatus)
            return;

        // A rewatch picked up again: ApplyEpisodesWatched has done it, and keeps a
        // raised count beside Rewatching only then.
        var isRaised = entry.EpisodesWatched > originalEpisodesWatched;
        if (newStatus == WatchStatus.Rewatching && isRaised)
            return;

        // A planned anime becomes Watching by its raised count, with or without a
        // finish date, so the editor may send that too.
        if (newStatus == WatchStatus.Watching && watchingIsRuledOut && !(originalStatus == WatchStatus.PlanToWatch && isRaised))
            throw new WatchingNotPossibleWithFinishDateException(animeId);

        // gate-editing-on-aired-episodes: Completed, Dropped, and On hold all
        // record having settled the anime, which nothing has aired to settle
        // yet. Rewatching needs no entry here — RewatchingEligibility already
        // refuses it whenever the anime hasn't finished airing, which every
        // anime with nothing aired satisfies trivially.
        if (!hasAired && newStatus is WatchStatus.Completed or WatchStatus.Dropped or WatchStatus.OnHold)
            throw new StatusRequiresAiredEpisodeException(animeId, newStatus);

        if (newStatus == WatchStatus.Completed)
        {
            // design.md D4: Completed means every episode of the total has
            // aired and been watched. An unknown total refuses outright;
            // a known total that hasn't fully aired yet (CanComplete, which
            // reads AiredEpisodeGate.EverythingHasAired rather than MAL's own
            // routinely-stale airing status) refuses too, rather than filling
            // to the aired-so-far count as "done".
            if (anime.TotalEpisodes is not { } total)
                throw new CannotCompleteUnknownEpisodeCountException(animeId);
            if (!CanComplete(anime, airedSoFar, hasAired))
                throw new CannotCompleteBeforeFullyAiredException(animeId);

            if (isRewatch)
            {
                EndRewatch(
                    entry, originalStatus, FinishesRewatch(request, entry, run, total), run, originalEpisodesWatched, total, changes);
                return;
            }

            // One record for all of them, or else the completion itself holds the
            // count before it, so that it can be taken back
            // (fix-log-records-rewatches-and-undo design D4).
            int? heldEpisodesWatched = null;
            if (total > originalEpisodesWatched)
            {
                if (RecordsFilledInEpisodes(request, entry, originalEpisodesWatched))
                    changes.Add((ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(total), originalEpisodesWatched));
                else
                    heldEpisodesWatched = originalEpisodesWatched;
            }

            FillFinishDate(request, entry, today);
            entry.EpisodesWatched = total; // mirror MAL's own UI, which auto-fills episodes on completion

            changes.Add((ActivityChangeType.Completed, ActivityDetail.CompletedFrom(originalStatus), heldEpisodesWatched));
        }
        else if (newStatus == WatchStatus.Rewatching)
        {
            if (!RewatchingEligibility.IsEligible(anime, entry, airedSoFar, request.CompletedAt))
                throw new RewatchingNotEligibleException(animeId, RewatchingEligibility.IneligibilityReason(anime, entry, airedSoFar));

            entry.EpisodesWatched = 0; // entering Rewatching restarts progress (design.md D1); dates/score/rewatch count are left alone
            changes.Add((ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(entry.Status, newStatus), null));
        }
        else
        {
            changes.Add((ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(entry.Status, newStatus), null));
        }

        entry.Status = newStatus;
    }

    // "Add to watching": the entry goes on where it stands
    // (fix-log-records-rewatches-and-undo design D8). A status of its own could not say
    // that, since Watching is refused for an anime I finished, and Rewatching starts
    // over at 0. One that is being watched or is Completed, as on a page that is out of
    // date, has nothing to pick up.
    private static void ApplyPickUp(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, bool asRewatch,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        if (request.PicksUpWatching != true || request.Status is not null || request.EpisodesWatched is not null
            || entry.Status is not (WatchStatus.PlanToWatch or WatchStatus.OnHold or WatchStatus.Dropped))
            return;

        var newStatus = asRewatch ? WatchStatus.Rewatching : WatchStatus.Watching;
        changes.Add((ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(entry.Status, newStatus), null));
        entry.Status = newStatus;
    }

    // Runs after ApplyEpisodesWatchedAsync/ApplyStatus so an explicit manual
    // date in this same request is what the entry ends up with — the automatic
    // rules only ever fill an empty date this request says nothing about, never
    // overwrite one, so a manual value sent alongside a completing edit is
    // untouched by them.
    private static void ApplyDates(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, DateOnly today,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        // Neither date may be set into the future — checked against the submitted
        // values before either is applied, so a request touching only one field
        // never trips over a pre-existing stored date it didn't send.
        if (request.HasStartedAt && request.StartedAt > today)
            throw new EntryEditRejectedException("Start date cannot be in the future.");
        if (request.HasCompletedAt && request.CompletedAt > today)
            throw new EntryEditRejectedException("Finish date cannot be in the future.");

        if (request.HasStartedAt && request.StartedAt != entry.StartedAt)
        {
            entry.StartedAt = request.StartedAt;
            changes.Add((ActivityChangeType.StartDateChanged, ActivityDetail.StartDate(entry.StartedAt), null));
        }

        if (request.HasCompletedAt && request.CompletedAt != entry.CompletedAt)
        {
            entry.CompletedAt = request.CompletedAt;
            changes.Add((ActivityChangeType.FinishDateChanged, ActivityDetail.FinishDate(entry.CompletedAt), null));
        }

        // Compares the resulting (post-edit) values, not the stored ones, so
        // this catches e.g. a finish date set earlier than a start date left
        // unchanged from a prior edit, not just both dates changed together.
        if (entry.StartedAt is { } start && entry.CompletedAt is { } finish && finish < start)
            throw new EntryEditRejectedException("Finish date cannot be earlier than start date.");
    }

    private static void ApplyScore(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, int animeId, bool hasAired,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        if (request.MyScore is not { } newScore || newScore == (entry.MyScore ?? 0))
            return;

        if (newScore is < 0 or > 10)
            throw new EntryEditRejectedException("Score must be between 0 and 10.");

        // Clearing back to "no score" (0) always stays possible even with
        // nothing aired, so an entry that already carries one is never trapped.
        if (!hasAired && newScore > 0)
            throw new ScoreRequiresAiredEpisodeException(animeId);

        entry.MyScore = newScore == 0 ? null : newScore; // MAL convention: 0 means "no score"
        changes.Add((ActivityChangeType.ScoreChanged, ActivityDetail.Score(entry.MyScore), null));
    }

    private static void ApplyRewatchCount(
        UserAnimeEntryEditRequest request, UserAnimeEntry entry, int animeId, int originalRewatchCount, bool hasAired,
        List<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> changes)
    {
        if (request.RewatchCount is { } newRewatchCount && newRewatchCount != entry.RewatchCount)
        {
            if (newRewatchCount is < 0 or > 100)
                throw new EntryEditRejectedException("Rewatch count must be between 0 and 100.");

            // Clearing back to 0 always stays possible even with nothing aired,
            // so an entry that already carries a rewatch count is never trapped.
            if (!hasAired && newRewatchCount > 0)
                throw new RewatchCountRequiresAiredEpisodeException(animeId);

            entry.RewatchCount = newRewatchCount;
        }

        // Against the count before the whole edit, so that the one a finished
        // rewatch raised by itself is recorded too, and only once.
        if (entry.RewatchCount != originalRewatchCount)
            changes.Add((ActivityChangeType.RewatchCountChanged, ActivityDetail.RewatchCount(entry.RewatchCount), null));
    }
}
