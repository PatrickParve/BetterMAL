using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Services.Import;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Mal.Auth;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Transfer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Controllers;

public record AppStatusSeenJob(string Name, DateTimeOffset FinishedAt);

/// <summary>What the Settings page reports as seen: ended jobs, the weekly check's
/// outcome, and the update notice's version (add-update-notice design D7).</summary>
public record AppStatusSeenRequest(
    IReadOnlyList<AppStatusSeenJob>? Jobs, DateTimeOffset? WeeklyCheckLastRunAt, string? UpdateVersion = null);

/// <summary>One cheap read of every job's state, the MyAnimeList connection
/// state, the weekly check's last outcome, what's waiting for a decision
/// (design.md D1, D15), the version state (add-update-notice design D7), and the
/// app's time zone with today's date in it (add-time-zone-setting-and-fix-dates
/// design D6): in-memory state, plus a handful of indexed, single-table reads of
/// its own database. Never calls MyAnimeList, AniList or GitHub, so it's cheap
/// enough for the Settings page and the navbar to repeat every second while a job
/// runs.</summary>
[ApiController]
public class AppStatusController(
    AnimeTrackerDbContext db,
    IMalTokenStore tokenStore,
    IUserAnimeEntryRepository entryRepository,
    ListImportProgress listImportProgress,
    SyncNowProgress syncNowProgress,
    ReconcileProgress reconcileProgress,
    HeldDecisionProgress heldDecisionProgress,
    AiringFullRefreshProgress airingRefreshProgress,
    SeriesBulkBuildProgress seriesBuildProgress,
    ITransferImportProgressTracker transferImportProgress,
    UpdateCheckService updateCheck,
    AppTimeZone appTimeZone) : ControllerBase
{
    [HttpGet("api/app-status")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var token = await tokenStore.GetAsync(ct);
        var malConnection = new
        {
            state = token is null ? "NotConnected" : token.ConnectionLostAt is not null ? "Lost" : "Connected",
            lostAt = token?.ConnectionLostAt,
        };

        var runLog = await db.ReconciliationRunLogs.AsNoTracking().FirstOrDefaultAsync(ct);
        var weeklyCheck = runLog is null
            ? null
            : new { lastRunAt = runLog.LastRunAt, failed = runLog.LastRunFailed, error = runLog.LastRunError, outcomeSeen = runLog.LastRunOutcomeSeen };

        // The same method GET api/sync/status used, so the two can't disagree
        // (design.md D1). heldCount is the stored count, before any item that
        // MyAnimeList already agrees with has been pruned by the Settings
        // page's own held-list read.
        var (pendingCount, heldCount, lastSyncedAt) = await entryRepository.GetSyncStatusAsync(ct);
        var diffPending = await db.PendingReconciliationDiffs.AnyAsync(ct);
        var sync = new { pendingCount, heldCount, lastSyncedAt, diffPending };

        // From the stored record and the version read at startup; the daily
        // check is the only thing that asks GitHub.
        var appVersion = await updateCheck.ReadAsync(ct);

        return Ok(new
        {
            malConnection,
            weeklyCheck,
            sync,
            appVersion,
            time = appTimeZone.Read(),
            jobs = new
            {
                // The list import is reported as it's shown, so a quiet run
                // reads as not started (design.md D15). These seven names are
                // exactly what MarkSeen's switch below maps, so a job added
                // to one and not the other is visible in review.
                listImport = JobDto.From(listImportProgress.Snapshot),
                syncNow = JobDto.From(syncNowProgress.Snapshot),
                reconcile = JobDto.From(reconcileProgress.Snapshot),
                heldDecision = HeldDecisionJobDto.From(heldDecisionProgress),
                airingRefresh = JobDto.From(airingRefreshProgress.Snapshot),
                seriesBuild = JobDto.From(seriesBuildProgress.Snapshot),
                fileImport = JobDto.From(transferImportProgress.ToJobSnapshot()),
            },
        });
    }

    /// <summary>Reports one or more job outcomes, the weekly check's, and/or
    /// the update notice's version as seen (design.md D5; add-update-notice
    /// design D7). Each is guarded by what the reporter saw: an end time that no
    /// longer matches, or a version that is no longer the latest found, records
    /// nothing. An unknown job name refuses the whole report before anything is
    /// recorded, rather than applying the rest and failing partway.</summary>
    [HttpPost("api/app-status/seen")]
    public async Task<IActionResult> MarkSeen([FromBody] AppStatusSeenRequest? request, CancellationToken ct)
    {
        var toMark = new List<(Action<DateTimeOffset> MarkSeen, DateTimeOffset FinishedAt)>();
        foreach (var job in request?.Jobs ?? [])
        {
            // The same seven names as the read's `jobs` object above.
            Action<DateTimeOffset>? markSeen = job.Name switch
            {
                "listImport" => listImportProgress.MarkOutcomeSeen,
                "syncNow" => syncNowProgress.MarkOutcomeSeen,
                "reconcile" => reconcileProgress.MarkOutcomeSeen,
                "heldDecision" => heldDecisionProgress.MarkOutcomeSeen,
                "airingRefresh" => airingRefreshProgress.MarkOutcomeSeen,
                "seriesBuild" => seriesBuildProgress.MarkOutcomeSeen,
                "fileImport" => transferImportProgress.MarkOutcomeSeen,
                _ => null,
            };

            if (markSeen is null)
                return BadRequest(new { error = $"Unknown job '{job.Name}'." });

            toMark.Add((markSeen, job.FinishedAt));
        }

        foreach (var (markSeen, finishedAt) in toMark)
            markSeen(finishedAt);

        if (request?.WeeklyCheckLastRunAt is { } lastRunAt)
        {
            var log = await db.ReconciliationRunLogs.FirstOrDefaultAsync(ct);
            if (log is not null && log.LastRunAt == lastRunAt)
            {
                log.LastRunOutcomeSeen = true;
                await db.SaveChangesAsync(ct);
            }
        }

        if (request?.UpdateVersion is { } updateVersion)
            await updateCheck.MarkSeenAsync(updateVersion, ct);

        return NoContent();
    }
}
