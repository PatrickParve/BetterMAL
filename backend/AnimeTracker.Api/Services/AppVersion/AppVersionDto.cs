namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>The version state the app-status read carries (add-update-notice design
/// D7): the running version, and the newer one while one is out. <see cref="Current"/>
/// is null when the running version can't be read, and then <see cref="Newer"/> is
/// null too.</summary>
public record AppVersionDto(string? Current, NewerVersionDto? Newer);

/// <summary>A newer release: its version, the link to its page on GitHub, built by
/// the app from the stored tag (design D8), and whether its notice has been reported
/// as seen.</summary>
public record NewerVersionDto(string Version, string ReleaseUrl, bool Seen);
