using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>What one run of <see cref="UpdateCheckService.CheckIfDueAsync"/> did.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>A check succeeded within the last day, so GitHub wasn't asked.</summary>
    NotDue,

    /// <summary>GitHub named its latest release, and it was stored.</summary>
    Found,

    /// <summary>GitHub said the repository has no published release, and what was
    /// stored was cleared.</summary>
    NoRelease,

    /// <summary>GitHub couldn't be reached or understood. Nothing was changed.</summary>
    Failed,
}

/// <summary>Whether a newer BetterMAL has been released (spec `app-version`,
/// add-update-notice design D4, D7, D8). The daily check is the one part that asks
/// GitHub. The read and the seen report answer from the stored record, so the
/// app-status read stays as cheap as its other single-row reads.</summary>
public class UpdateCheckService(
    AnimeTrackerDbContext db,
    IGitHubReleaseClient client,
    RunningVersion runningVersion,
    ILogger<UpdateCheckService> logger,
    TimeProvider? clock = null)
{
    /// <summary>The record's one row.</summary>
    public const int StateId = 1;

    /// <summary>How long a successful check lasts. The hourly tick asks again once it
    /// has passed, and after a failure, which stamps nothing.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Asks GitHub for the latest release when no check has succeeded in the
    /// last 24 hours, and stores the answer. A failure, such as GitHub being down, a
    /// limit, an answer that can't be read or a tag that isn't a version, changes
    /// nothing, including when the last check was, and so it is tried again on the
    /// next tick. It is logged and shown nowhere (design D5).</summary>
    public async Task<UpdateCheckOutcome> CheckIfDueAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var state = await db.UpdateCheckStates.FirstOrDefaultAsync(s => s.Id == StateId, ct);
        if (!IsDue(state, now))
            return UpdateCheckOutcome.NotDue;

        string? tag;
        try
        {
            tag = await client.GetLatestReleaseTagAsync(ct);
        }
        // An HttpClient timeout also surfaces as an OperationCanceledException, but
        // with this token still live, so only a caller's own cancellation is let
        // through; a timeout is a failed check like any other.
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The type and the message only: the client's messages give the status
            // code, and none carries GitHub's answer.
            logger.LogWarning(
                "Checking GitHub for a newer BetterMAL failed ({ErrorType}: {Error}). Keeping what was found before; the next check is within the hour.",
                ex.GetType().Name, ex.Message);
            return UpdateCheckOutcome.Failed;
        }

        ReleaseVersion? latest = null;
        if (tag is not null)
        {
            if (!ReleaseVersion.TryParse(tag, out var parsed))
            {
                logger.LogWarning(
                    "Checking GitHub for a newer BetterMAL failed: the latest release's tag, {Tag}, isn't a version. Keeping what was found before; the next check is within the hour.",
                    tag);
                return UpdateCheckOutcome.Failed;
            }

            latest = parsed;
        }

        if (state is null)
        {
            state = new UpdateCheckState { Id = StateId };
            db.UpdateCheckStates.Add(state);
        }

        // SeenVersion is the seen report's, and is left alone: the same version
        // found again stays seen, and a later one is unseen because it differs.
        state.LatestVersion = latest?.ToString();
        state.LatestTag = latest is null ? null : tag;
        state.CheckedAt = now;
        await db.SaveChangesAsync(ct);

        if (latest is null)
        {
            logger.LogInformation("Checked GitHub for a newer BetterMAL: the repository has no published release.");
            return UpdateCheckOutcome.NoRelease;
        }

        logger.LogInformation(
            "Checked GitHub for a newer BetterMAL: the latest release is {Latest} (tag {Tag}), and this is {Current}.",
            latest.Value.ToString(), tag, runningVersion.Current?.ToString() ?? "an unknown version");
        return UpdateCheckOutcome.Found;
    }

    /// <summary>Due when no check has ever succeeded, or the last success is at least
    /// a day old. One stamped later than now means the clock has gone back since; it
    /// is due too, so a wrong date can't hold the check off.</summary>
    private static bool IsDue(UpdateCheckState? state, DateTimeOffset now) =>
        state?.CheckedAt is not { } checkedAt
        || checkedAt > now
        || now - checkedAt >= CheckInterval;

    /// <summary>The version state for the app-status read (design D7), from the stored
    /// record and the running version, and never from GitHub. A newer version is out
    /// only while the stored one is higher than the running one, decided on every
    /// read, so updating ends it as soon as the updated app runs.</summary>
    public async Task<AppVersionDto> ReadAsync(CancellationToken ct = default)
    {
        if (runningVersion.Current is not { } current)
            return new AppVersionDto(null, null);

        var state = await db.UpdateCheckStates.AsNoTracking().FirstOrDefaultAsync(s => s.Id == StateId, ct);
        if (state is not { LatestVersion: { } latestText, LatestTag: { } tag }
            || !ReleaseVersion.TryParse(latestText, out var latest)
            || !latest.IsNewerThan(current))
            return new AppVersionDto(current.ToString(), null);

        return new AppVersionDto(
            current.ToString(),
            new NewerVersionDto(latest.ToString(), ReleaseUrl(tag), Seen: state.SeenVersion == latestText));
    }

    /// <summary>The release's page in the app's own repository, built from its tag
    /// (design D8). GitHub's own <c>html_url</c> is never read, so a release can't
    /// point the link anywhere else.</summary>
    public static string ReleaseUrl(string tag) =>
        $"{AppIdentity.RepositoryUrl}/releases/tag/{Uri.EscapeDataString(tag)}";

    /// <summary>Records that the notice for <paramref name="version"/> was seen, only
    /// while that is still the latest version found. A report for any other version,
    /// such as one sent just before a later release was found, records nothing, as a
    /// stale job report does. Returns whether it recorded.</summary>
    public async Task<bool> MarkSeenAsync(string version, CancellationToken ct = default)
    {
        var state = await db.UpdateCheckStates.FirstOrDefaultAsync(s => s.Id == StateId, ct);
        if (state?.LatestVersion is null || state.LatestVersion != version)
            return false;

        if (state.SeenVersion != version)
        {
            state.SeenVersion = version;
            await db.SaveChangesAsync(ct);
        }

        return true;
    }
}
