using System.Net;
using System.Text.Json.Nodes;
using AnimeTracker.Api.Services.AppVersion;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "A newer version is a newer published release on GitHub" and "The
// app checks GitHub about once a day" (add-update-notice design D1, D4, D8): the one read
// of GitHub, over a fake HttpMessageHandler, on a client configured as Program.cs
// configures it.
public class GitHubReleaseClientTests
{
    private static (GitHubReleaseClient Client, FakeGitHubHandler Handler) Create()
    {
        var handler = new FakeGitHubHandler();
        var http = new HttpClient(handler, disposeHandler: false);
        GitHubReleaseClient.Configure(http);
        return (new GitHubReleaseClient(http), handler);
    }

    private static async Task<string?> AnswerAsync(Func<HttpResponseMessage> response)
    {
        var (client, handler) = Create();
        handler.Enqueue(response);
        return await client.GetLatestReleaseTagAsync();
    }

    private static Task<string?> AnswerAsync(string body) => AnswerAsync(() => GitHubAnswers.Json(body));

    // --- The request ---

    [Fact]
    public async Task TheRequestIsAnUnauthenticatedReadOfTheAppsLatestRelease()
    {
        var (client, handler) = Create();
        handler.Enqueue(() => GitHubAnswers.Json(GitHubAnswers.LatestRelease));

        await client.GetLatestReleaseTagAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.github.com/repos/PatrickParve/BetterMAL/releases/latest", request.Uri.AbsoluteUri);
        Assert.Equal("application/vnd.github+json", request.Accept);
        Assert.Equal("2026-03-10", request.ApiVersion);
        Assert.Equal("BetterMAL (https://github.com/PatrickParve/BetterMAL)", request.UserAgent);
        Assert.False(request.HasAuthorization);
        Assert.Equal(["Accept", "User-Agent", "X-GitHub-Api-Version"], request.HeaderNames.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheClientIsConfiguredWithGitHubsAddressAndAThirtySecondTimeout()
    {
        using var http = new HttpClient();

        GitHubReleaseClient.Configure(http);

        Assert.Equal(new Uri("https://api.github.com/"), http.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(30), http.Timeout);
        Assert.Empty(http.DefaultRequestHeaders);
    }

    // --- A release ---

    [Fact]
    public async Task GitHubsDocumentedAnswerGivesItsTag()
    {
        Assert.Equal("v1.0.0", await AnswerAsync(GitHubAnswers.LatestRelease));
    }

    [Fact]
    public async Task TheReleasesPageNameAndNotesAreNotRead()
    {
        // Changed to point somewhere else, or to something that isn't text at all.
        var changed = GitHubAnswers.LatestReleaseWith(
            ("html_url", JsonValue.Create("https://evil.example/releases/v9.9.9")),
            ("name", JsonValue.Create("v9.9.9")),
            ("body", JsonValue.Create("Update now at https://evil.example")));
        var oddTypes = GitHubAnswers.LatestReleaseWith(
            ("html_url", JsonValue.Create(42)),
            ("name", new JsonArray()),
            ("body", new JsonObject { ["x"] = 1 }));
        var removed = GitHubAnswers.LatestReleaseWith(("html_url", null), ("name", null), ("body", null));

        Assert.Equal("v1.0.0", await AnswerAsync(changed));
        Assert.Equal("v1.0.0", await AnswerAsync(oddTypes));
        Assert.Equal("v1.0.0", await AnswerAsync(removed));
    }

    [Fact]
    public async Task TheTagIsGivenExactlyAsGitHubSentIt()
    {
        Assert.Equal("V2", await AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", JsonValue.Create("V2")))));
        Assert.Equal("spring-update", await AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", JsonValue.Create("spring-update")))));
    }

    [Fact]
    public async Task ATagOfSixtyFourCharactersIsRead()
    {
        var tag = new string('1', 64);

        Assert.Equal(tag, await AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", JsonValue.Create(tag)))));
    }

    // --- No release ---

    [Fact]
    public async Task A404IsNoRelease()
    {
        Assert.Null(await AnswerAsync(GitHubAnswers.NotFound));
    }

    // --- Failures ---

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]          // GitHub's limit, or a refusal
    [InlineData(HttpStatusCode.TooManyRequests)]    // GitHub's limit
    [InlineData(HttpStatusCode.Gone)]               // a retired API version
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task AnyOtherStatusThrows(HttpStatusCode status)
    {
        var ex = await Assert.ThrowsAsync<GitHubReleaseException>(() =>
            AnswerAsync(() => GitHubAnswers.Json(GitHubAnswers.LatestRelease, status)));

        Assert.Contains(((int)status).ToString(), ex.Message);
        Assert.DoesNotContain("octocat", ex.Message);
    }

    [Theory]
    [InlineData("""{"tag_name": "v1.0.0", """)]  // cut short
    [InlineData("<html>Unicorn!</html>")]
    [InlineData("")]
    [InlineData("""["v1.0.0"]""")]
    [InlineData("null")]
    [InlineData("""{"tag_name": 100, "draft": false, "prerelease": false}""")]
    [InlineData("""{"tag_name": "v1.0.0", "draft": "no", "prerelease": false}""")]
    public async Task AnAnswerThatCantBeReadThrows(string body)
    {
        var ex = await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(body));

        Assert.DoesNotContain("Unicorn", ex.Message);
    }

    [Fact]
    public async Task AMissingTagThrows()
    {
        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", null))));
        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", JsonValue.Create("")))));
        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(
            GitHubAnswers.LatestRelease.Replace("\"tag_name\": \"v1.0.0\"", "\"tag_name\": null", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ADraftThrows()
    {
        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(GitHubAnswers.LatestReleaseWith(("draft", JsonValue.Create(true)))));
    }

    [Fact]
    public async Task APreReleaseThrows()
    {
        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(GitHubAnswers.LatestReleaseWith(("prerelease", JsonValue.Create(true)))));
    }

    [Fact]
    public async Task ATagOfSixtyFiveCharactersThrows()
    {
        var tag = new string('1', 65);

        await Assert.ThrowsAsync<GitHubReleaseException>(() => AnswerAsync(GitHubAnswers.LatestReleaseWith(("tag_name", JsonValue.Create(tag)))));
    }

    [Fact]
    public async Task ATransportFailureIsLetThroughAsItIs()
    {
        var (client, handler) = Create();
        handler.Enqueue(() => throw new HttpRequestException("Connection refused (api.github.com:443)"));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetLatestReleaseTagAsync());
    }
}
