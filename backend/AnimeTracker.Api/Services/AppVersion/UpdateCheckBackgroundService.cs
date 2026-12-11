namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>Hourly tick that runs the daily update check when it is due (spec
/// `app-version`, add-update-notice design D4), shaped as the AnimeThemes catalogue's
/// tick is. It runs at once on start, so a first start checks GitHub within moments,
/// and then every hour, which is also how a failed check is retried. It calls neither
/// MyAnimeList nor AniList, so it doesn't wait for first-run setup. Each iteration
/// gets a scope, and so a DbContext, of its own, and a failure is logged and the loop
/// carries on. It is routine work: it reports nothing to the navbar or the Settings
/// page, which only read what it stored.</summary>
public class UpdateCheckBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<UpdateCheckBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunIterationAsync(stoppingToken);
            }
            // Only our own shutdown ends the loop. An HttpClient timeout is a
            // TaskCanceledException too, and must not end it until the next restart.
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // CheckIfDueAsync logs GitHub's failures itself and never throws them;
                // this is the backstop for anything around them, such as opening its
                // scope, resolving it, or the database.
                logger.LogError(ex, "Update check step failed.");
            }

            try
            {
                await Task.Delay(TickInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One loop iteration. Exposed internally so tests can drive a single
    /// one without the hourly delay (`InternalsVisibleTo`).</summary>
    internal async Task RunIterationAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var check = scope.ServiceProvider.GetRequiredService<UpdateCheckService>();
        await check.CheckIfDueAsync(ct);
    }
}
