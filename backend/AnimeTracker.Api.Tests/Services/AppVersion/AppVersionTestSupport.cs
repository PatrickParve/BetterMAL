using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// Shared by the update check's tests: GitHub's answer, a fake HTTP handler, a fake
// release client, a clock that only moves when told, and the service over InMemory.

/// <summary>GitHub's answer to "Get the latest release" (REST API version 2026-03-10).
/// docs.github.com gives the answer as a schema, the same as "Create a release", with
/// no literal example (checked 2026-12-11), so this has every field that schema lists,
/// in its order, with the docs' usual <c>octocat/Hello-World</c> values. The client
/// reads only <c>tag_name</c>, <c>draft</c> and <c>prerelease</c>.</summary>
internal static class GitHubAnswers
{
    public const string LatestRelease = """
        {
          "url": "https://api.github.com/repos/octocat/Hello-World/releases/1",
          "html_url": "https://github.com/octocat/Hello-World/releases/v1.0.0",
          "assets_url": "https://api.github.com/repos/octocat/Hello-World/releases/1/assets",
          "upload_url": "https://uploads.github.com/repos/octocat/Hello-World/releases/1/assets{?name,label}",
          "tarball_url": "https://api.github.com/repos/octocat/Hello-World/tarball/v1.0.0",
          "zipball_url": "https://api.github.com/repos/octocat/Hello-World/zipball/v1.0.0",
          "id": 1,
          "node_id": "MDc6UmVsZWFzZTE=",
          "tag_name": "v1.0.0",
          "target_commitish": "master",
          "name": "v1.0.0",
          "body": "Description of the release",
          "draft": false,
          "prerelease": false,
          "immutable": false,
          "created_at": "2013-02-27T19:35:32Z",
          "published_at": "2013-02-27T19:35:32Z",
          "updated_at": "2013-02-27T19:35:32Z",
          "author": {
            "login": "octocat",
            "id": 1,
            "node_id": "MDQ6VXNlcjE=",
            "avatar_url": "https://github.com/images/error/octocat_happy.gif",
            "gravatar_id": "",
            "url": "https://api.github.com/users/octocat",
            "html_url": "https://github.com/octocat",
            "followers_url": "https://api.github.com/users/octocat/followers",
            "following_url": "https://api.github.com/users/octocat/following{/other_user}",
            "gists_url": "https://api.github.com/users/octocat/gists{/gist_id}",
            "starred_url": "https://api.github.com/users/octocat/starred{/owner}{/repo}",
            "subscriptions_url": "https://api.github.com/users/octocat/subscriptions",
            "organizations_url": "https://api.github.com/users/octocat/orgs",
            "repos_url": "https://api.github.com/users/octocat/repos",
            "events_url": "https://api.github.com/users/octocat/events{/privacy}",
            "received_events_url": "https://api.github.com/users/octocat/received_events",
            "type": "User",
            "site_admin": false
          },
          "assets": [
            {
              "url": "https://api.github.com/repos/octocat/Hello-World/releases/assets/1",
              "browser_download_url": "https://github.com/octocat/Hello-World/releases/download/v1.0.0/example.zip",
              "id": 1,
              "node_id": "MDEyOlJlbGVhc2VBc3NldDE=",
              "name": "example.zip",
              "label": "short description",
              "state": "uploaded",
              "content_type": "application/zip",
              "size": 1024,
              "digest": "sha256:2151b604e3429bff440b9fbc03eb3617bc2603cda96c95b9bb05277f9ddba255",
              "download_count": 42,
              "created_at": "2013-02-27T19:35:32Z",
              "updated_at": "2013-02-27T19:35:32Z",
              "uploader": {
                "login": "octocat",
                "id": 1,
                "node_id": "MDQ6VXNlcjE=",
                "avatar_url": "https://github.com/images/error/octocat_happy.gif",
                "gravatar_id": "",
                "url": "https://api.github.com/users/octocat",
                "html_url": "https://github.com/octocat",
                "followers_url": "https://api.github.com/users/octocat/followers",
                "following_url": "https://api.github.com/users/octocat/following{/other_user}",
                "gists_url": "https://api.github.com/users/octocat/gists{/gist_id}",
                "starred_url": "https://api.github.com/users/octocat/starred{/owner}{/repo}",
                "subscriptions_url": "https://api.github.com/users/octocat/subscriptions",
                "organizations_url": "https://api.github.com/users/octocat/orgs",
                "repos_url": "https://api.github.com/users/octocat/repos",
                "events_url": "https://api.github.com/users/octocat/events{/privacy}",
                "received_events_url": "https://api.github.com/users/octocat/received_events",
                "type": "User",
                "site_admin": false
              }
            }
          ],
          "body_html": "<p>Description of the release</p>",
          "body_text": "Description of the release",
          "mentions_count": 0,
          "discussion_url": "https://github.com/octocat/Hello-World/discussions/90",
          "reactions": {
            "url": "https://api.github.com/repos/octocat/Hello-World/releases/1/reactions",
            "total_count": 0,
            "+1": 0,
            "-1": 0,
            "laugh": 0,
            "confused": 0,
            "heart": 0,
            "hooray": 0,
            "eyes": 0,
            "rocket": 0
          }
        }
        """;

    /// <summary><see cref="LatestRelease"/> with some of its fields changed: each
    /// change sets a field to a new value, or removes it when the value is null.</summary>
    public static string LatestReleaseWith(params (string Field, JsonNode? Value)[] changes)
    {
        var release = JsonNode.Parse(LatestRelease)!.AsObject();
        foreach (var (field, value) in changes)
        {
            if (value is null)
                release.Remove(field);
            else
                release[field] = value;
        }

        return release.ToJsonString();
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>GitHub's answer when the repository has no published release, or
    /// can't be seen without a login.</summary>
    public static HttpResponseMessage NotFound() =>
        Json("""{"message":"Not Found","documentation_url":"https://docs.github.com/rest/releases/releases#get-the-latest-release","status":"404"}""", HttpStatusCode.NotFound);
}

/// <summary>A request as the handler saw it, headers included.</summary>
internal sealed record GitHubRequest(
    HttpMethod Method, Uri Uri, string Accept, string? ApiVersion, string UserAgent, bool HasAuthorization, string[] HeaderNames);

/// <summary>Answers each request with the next queued response, or the fallback, and
/// remembers what was asked.</summary>
internal sealed class FakeGitHubHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();

    public List<GitHubRequest> Requests { get; } = [];

    public Func<HttpResponseMessage> Fallback { get; set; } = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);

    // A delegate rather than a response: a response body can be read only once.
    public void Enqueue(Func<HttpResponseMessage> response) => _responses.Enqueue(response);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(new GitHubRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.Accept.ToString(),
            request.Headers.TryGetValues("X-GitHub-Api-Version", out var versions) ? string.Join(",", versions) : null,
            request.Headers.UserAgent.ToString(),
            request.Headers.Authorization is not null || request.Headers.Contains("Authorization"),
            [.. request.Headers.Select(h => h.Key)]));
        return Task.FromResult((_responses.Count > 0 ? _responses.Dequeue() : Fallback)());
    }
}

/// <summary>The release client the update check is given: answers from a queue, or
/// fails the test when it is called while <see cref="FailIfCalled"/> is set.</summary>
internal sealed class FakeReleaseClient : IGitHubReleaseClient
{
    private readonly Queue<Func<string?>> _answers = new();

    public int Calls { get; private set; }

    /// <summary>For reads that must never reach GitHub: any call throws an exception
    /// the code under test doesn't catch, and is counted.</summary>
    public bool FailIfCalled { get; init; }

    /// <summary>What answers once the queue is empty: no release.</summary>
    public Func<string?> Fallback { get; set; } = () => null;

    public FakeReleaseClient Answer(string? tag)
    {
        _answers.Enqueue(() => tag);
        return this;
    }

    public FakeReleaseClient Throw(Exception exception)
    {
        _answers.Enqueue(() => throw exception);
        return this;
    }

    /// <summary>Answers the next call by running <paramref name="answer"/>.</summary>
    public FakeReleaseClient Do(Func<string?> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    public Task<string?> GetLatestReleaseTagAsync(CancellationToken ct = default)
    {
        Calls++;
        if (FailIfCalled)
            throw new CalledGitHubException();

        ct.ThrowIfCancellationRequested();
        return Task.FromResult((_answers.Count > 0 ? _answers.Dequeue() : Fallback)());
    }
}

/// <summary>Thrown by a <see cref="FakeReleaseClient"/> that must not be called. The
/// read and the seen report catch nothing, so from them it reaches the test. A check
/// would catch it as a failed check, so the check's own tests count
/// <see cref="FakeReleaseClient.Calls"/> instead.</summary>
internal sealed class CalledGitHubException() : InvalidOperationException("GitHub was called.");

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class SettableClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>The update check over an InMemory database.</summary>
internal static class UpdateCheckTestKit
{
    /// <summary>The instant every test's clock starts at.</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A database of its own, by name, so a fresh context over the same name
    /// stands in for a restart.</summary>
    public static AnimeTrackerDbContext CreateDb(string? name = null) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options);

    public static UpdateCheckService CreateService(
        AnimeTrackerDbContext db,
        IGitHubReleaseClient? client = null,
        string? current = "1.2.0",
        CapturingLogger<UpdateCheckService>? logger = null,
        TimeProvider? clock = null) =>
        new(db,
            client ?? new FakeReleaseClient { FailIfCalled = true },
            Running(current),
            logger ?? new CapturingLogger<UpdateCheckService>(),
            clock ?? new SettableClock(Start));

    /// <summary>The running version, or none when <paramref name="current"/> is null.</summary>
    public static RunningVersion Running(string? current) =>
        new(current is null ? null : Parse(current));

    public static ReleaseVersion Parse(string text) =>
        ReleaseVersion.TryParse(text, out var version) ? version : throw new ArgumentException($"{text} isn't a version.");

    /// <summary>Stores the record as a check (and a seen report) would have left it.</summary>
    public static async Task SeedAsync(
        AnimeTrackerDbContext db, string? latestVersion, string? latestTag, DateTimeOffset? checkedAt, string? seenVersion = null)
    {
        db.UpdateCheckStates.Add(new UpdateCheckState
        {
            Id = UpdateCheckService.StateId,
            LatestVersion = latestVersion,
            LatestTag = latestTag,
            CheckedAt = checkedAt,
            SeenVersion = seenVersion,
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>The stored record as a fresh read sees it, or null when there is none.</summary>
    public static Task<UpdateCheckState?> StoredAsync(AnimeTrackerDbContext db) =>
        db.UpdateCheckStates.AsNoTracking().SingleOrDefaultAsync();
}
