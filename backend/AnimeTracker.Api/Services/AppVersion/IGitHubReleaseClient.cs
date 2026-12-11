namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>GitHub answered the latest-release read with something the update check
/// can't use: a status other than 200 or 404 (a refusal or a rate limit included), a
/// body that doesn't parse, no tag, a tag too long to be a version, or a release
/// marked as a draft or a pre-release. The check treats it, like a transport failure
/// or a timeout, as a failed check (spec `app-version`).</summary>
public class GitHubReleaseException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>The one question the update check asks GitHub (add-update-notice design
/// D4): the tag of the app's latest published release.</summary>
public interface IGitHubReleaseClient
{
    /// <summary>The tag of the repository's latest published release, exactly as
    /// GitHub gives it, or null when the repository has none (GitHub's 404, which is
    /// also its answer while the repository is private). Throws
    /// <see cref="GitHubReleaseException"/> when GitHub's answer can't be used, and lets
    /// a transport failure or a timeout through as it is.</summary>
    Task<string?> GetLatestReleaseTagAsync(CancellationToken ct = default);
}
