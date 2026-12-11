namespace AnimeTracker.Api.Models;

/// <summary>Singleton row (one ever, Id 1) for the update check (spec `app-version`,
/// add-update-notice design D6). The daily check writes the first three columns when
/// it succeeds, and creates the row on its first success. The Settings page's seen
/// report writes the last. EF updates only the columns it changed, so the two never
/// overwrite each other. Not part of the device-transfer export or the list backup:
/// it describes this install, not the list.</summary>
public class UpdateCheckState
{
    public int Id { get; set; }

    /// <summary>The latest published release the last successful check found, as
    /// normalised <c>M.m.p</c>; null when the repository had none.</summary>
    public string? LatestVersion { get; set; }

    /// <summary>That release's tag exactly as GitHub gave it, such as <c>v1.3.0</c>,
    /// for the link to its page (design D8).</summary>
    public string? LatestTag { get; set; }

    /// <summary>When the last successful check was made. A failed check leaves it as
    /// it was, so the next hourly tick is due again.</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>The version whose notice was reported as seen. The notice for the
    /// latest version is seen while this equals <see cref="LatestVersion"/>, so a
    /// later release reads as unseen with nothing to reset.</summary>
    public string? SeenVersion { get; set; }
}
