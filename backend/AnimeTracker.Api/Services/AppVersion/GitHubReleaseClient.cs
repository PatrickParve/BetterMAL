using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Services.Infrastructure;

namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>Reads the app's latest release from GitHub's REST API (add-update-notice
/// design D1, D4), with no login. GitHub's latest release is its newest published
/// release that is neither a draft nor a pre-release. The daily update check is the
/// only caller: nothing a page reads reaches GitHub.
/// <para>Only <c>tag_name</c>, <c>draft</c> and <c>prerelease</c> are read. The
/// release's name, notes and page address are never read, so nothing a release says
/// can reach the Settings page (design D8).</para></summary>
public class GitHubReleaseClient(HttpClient http) : IGitHubReleaseClient
{
    public const string ApiBaseAddress = "https://api.github.com/";

    /// <summary>"Get the latest release", relative to <see cref="ApiBaseAddress"/>.</summary>
    public const string LatestReleasePath = "repos/" + AppIdentity.Repository + "/releases/latest";

    /// <summary>The REST API version the request asks for, which pins the answer's
    /// shape. 2026-03-10 was GitHub's newest on 2026-12-11. GitHub answers a retired
    /// version with 410 and keeps each for at least 24 months after the next one comes
    /// out. A build that is never updated keeps sending what it was built with, so
    /// raise this in a release well before its end date.</summary>
    public const string ApiVersion = "2026-03-10";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A longer tag isn't a version (at most three numbers of nine digits),
    /// and is refused before anything tries to read it as one.</summary>
    public const int MaxTagLength = 64;

    /// <summary>What Program.cs's registration applies to the client.</summary>
    public static void Configure(HttpClient client)
    {
        client.BaseAddress = new Uri(ApiBaseAddress);
        client.Timeout = RequestTimeout;
    }

    public async Task<string?> GetLatestReleaseTagAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleasePath);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.ParseAdd(AppIdentity.UserAgent);

        using var response = await http.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        // 403 and 429 are GitHub's rate limits, and fail like any other status.
        if (response.StatusCode != HttpStatusCode.OK)
            throw new GitHubReleaseException($"GitHub answered with HTTP {(int)response.StatusCode}.");

        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static string Parse(string body)
    {
        ReleaseDto? release;
        try
        {
            release = JsonSerializer.Deserialize<ReleaseDto>(body);
        }
        catch (JsonException ex)
        {
            // The message names where reading stopped, never the body itself.
            throw new GitHubReleaseException("GitHub's answer could not be read.", ex);
        }

        if (release is null)
            throw new GitHubReleaseException("GitHub's answer was empty.");
        if (release.Draft)
            throw new GitHubReleaseException("GitHub's latest release is a draft.");
        if (release.Prerelease)
            throw new GitHubReleaseException("GitHub's latest release is a pre-release.");
        if (string.IsNullOrEmpty(release.TagName))
            throw new GitHubReleaseException("GitHub's latest release has no tag.");
        if (release.TagName.Length > MaxTagLength)
            throw new GitHubReleaseException($"GitHub's latest release has a tag of {release.TagName.Length} characters, longer than a version.");

        return release.TagName;
    }

    // Only the three fields the check reads are declared; System.Text.Json passes over
    // the rest of GitHub's answer and binds none of it.
    private sealed class ReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }
    }
}
