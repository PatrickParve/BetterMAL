using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Setup;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Series;

/// <summary>Runs the settings page's manual "build all series from my list"
/// action when signaled — builds a series for every my-list anime that
/// belongs to no stored series yet, so the Top series ranking can be
/// completed on demand rather than only filling in through the on-read
/// backfill (design.md decision 6). Manual-only, mirroring
/// AiringFullRefreshBackgroundService: no auto-signal on startup, and nothing
/// to resume on a restart.</summary>
public class SeriesBulkBuildBackgroundService(
    IServiceScopeFactory scopeFactory,
    ISeriesBulkBuildTrigger trigger,
    SeriesBulkBuildProgress progress,
    SetupGate setupGate,
    ILogger<SeriesBulkBuildBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The API refuses the button until setup has finished, and setup's own
        // series step does this job's work; the job never runs before then
        // (add-first-run-setup design D2).
        await setupGate.WhenFinished.WaitAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await trigger.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Manual series bulk build failed.");
                progress.Fail(JobFailure.Describe(ex, "MyAnimeList"));
            }
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();
        var entryRepository = scope.ServiceProvider.GetRequiredService<IUserAnimeEntryRepository>();
        var seriesService = scope.ServiceProvider.GetRequiredService<ISeriesService>();

        var targets = await GetTargetsAsync(db, entryRepository, ct);
        progress.SetTotal(targets.Count);

        var processed = 0;
        var failed = 0;
        foreach (var animeId in targets)
        {
            ct.ThrowIfCancellationRequested();

            // Re-check membership before each target: building one anime's
            // franchise can store several of its other members too, so a
            // later target in this same run may already be covered — count
            // it as processed without building it again, so progress reflects
            // real remaining work (design.md decision 6). "Covered" also
            // requires the member's series to be built under the current
            // classification rules, so a franchise rebuilt earlier in this
            // same run short-circuits its other members while one that
            // predates the run and hasn't been touched yet still gets
            // rebuilt (design.md decision 4). Filtered to the primary
            // membership (split-series-by-version task 8.5) — an anime held
            // only as a shared or boundary member of some other telling isn't
            // covered by that telling being up to date; it still needs its
            // own. The primary is the one the series read itself resolves to
            // (fix-series-links-followed-breaks-and-settings-dot design.md
            // D3), so a stray second primary row in an up-to-date series can't
            // hide that the anime's own series is out of date.
            var primarySeriesId = await db.SeriesMembers.AsNoTracking()
                .PrimaryMembershipsOf(animeId)
                .Select(m => (int?)m.SeriesId)
                .FirstOrDefaultAsync(ct);
            var alreadyCovered = primarySeriesId is { } coveringSeriesId &&
                await db.Series.AsNoTracking()
                    .AnyAsync(s => s.Id == coveringSeriesId && s.BuiltAt >= SeriesGraphBuilder.ClassificationRevisedAt, ct);
            if (!alreadyCovered)
            {
                try
                {
                    await seriesService.GetSeriesAsync(animeId, ct);
                }
                catch (SeriesNotFoundException)
                {
                    // The anime's story relations resolve to nothing else —
                    // not a failure, just nothing to store, exactly as a
                    // visit-triggered build behaves for a lone anime (task 5.4).
                }
                // Filtered on the token, not the exception type: an HttpClient
                // timeout is a TaskCanceledException with ct still live, and
                // fails this target alone rather than ending the run.
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Bulk series build failed for anime {AnimeId}.", animeId);
                    failed++;
                }
            }

            processed++;
            progress.ReportProgress(processed);
        }

        if (failed > 0)
            progress.Fail($"{failed} of {targets.Count} series couldn't be built.");
        else
            progress.Complete();
    }

    // My-list anime with no up-to-date *primary* membership — no
    // SeriesMembers row at all, a stored series built before the current
    // classification rules took effect, or (split-series-by-version task 8.5)
    // held only as a shared or boundary member of some other telling — so one
    // press of the Settings button fills in missing series, heals ones stored
    // under superseded rules, and builds a telling's own series even when it
    // already appears as another telling's boundary member (design.md
    // decision 4; series-versions spec "A boundary-only membership does not
    // count as covered").
    private static async Task<List<int>> GetTargetsAsync(
        AnimeTrackerDbContext db, IUserAnimeEntryRepository entryRepository, CancellationToken ct)
    {
        var entries = await entryRepository.GetAllAsync(ct);
        var animeIds = entries.Select(e => e.AnimeId).Distinct().ToList();

        // Every primary row is loaded, not only up-to-date ones, so the
        // per-anime pick is the same one the series read makes (design.md D3)
        // before its series' build time is judged.
        var primaryRows = await db.SeriesMembers.AsNoTracking()
            .Where(m => animeIds.Contains(m.AnimeId) && m.IsPrimary)
            .Join(db.Series.AsNoTracking(), m => m.SeriesId, s => s.Id,
                (m, s) => new { m.AnimeId, m.SeriesId, m.MembershipKind, s.BuiltAt })
            .ToListAsync(ct);
        var upToDateMembers = SeriesPrimaryMembership
            .PickPerAnime(primaryRows, r => r.AnimeId, r => r.MembershipKind, r => r.SeriesId)
            .Where(kvp => kvp.Value.BuiltAt >= SeriesGraphBuilder.ClassificationRevisedAt)
            .Select(kvp => kvp.Key)
            .ToHashSet();

        return animeIds.Where(id => !upToDateMembers.Contains(id)).ToList();
    }
}
