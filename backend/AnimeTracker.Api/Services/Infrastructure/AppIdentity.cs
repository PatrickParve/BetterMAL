namespace AnimeTracker.Api.Services.Infrastructure;

/// <summary>Where the app lives, in one place (add-update-notice design D9): the
/// GitHub repository the update check reads releases from and builds release links
/// into, and the name the app's outside requests go out under. A fork changes
/// <see cref="Repository"/> and nothing else.</summary>
public static class AppIdentity
{
    /// <summary>The app's GitHub repository, as owner/name.</summary>
    public const string Repository = "PatrickParve/BetterMAL";

    /// <summary>The repository's page on GitHub.</summary>
    public const string RepositoryUrl = "https://github.com/" + Repository;

    /// <summary>Names the app and where to find it, so a service can see who is
    /// reading and reach whoever runs it. GitHub refuses a request without one.</summary>
    public const string UserAgent = "BetterMAL (" + RepositoryUrl + ")";
}
