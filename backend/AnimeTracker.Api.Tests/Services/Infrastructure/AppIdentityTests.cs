using System.Text;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Tests.Services.AnimeThemes;

namespace AnimeTracker.Api.Tests.Services.Infrastructure;

// add-update-notice design D9: one home for the repository's name, and the name the
// app's outside requests go out under, which stays what it was.
public class AppIdentityTests
{
    private const string EmptyAnimeThemesPage = """{"data":{"animePagination":{"paginatorInfo":{"hasMorePages":false},"data":[]}}}""";

    [Fact]
    public void TheUserAgentIsPinnedByteForByte()
    {
        Assert.Equal(
            "BetterMAL (https://github.com/PatrickParve/BetterMAL)"u8.ToArray(),
            Encoding.UTF8.GetBytes(AppIdentity.UserAgent));
    }

    [Fact]
    public void TheRepositoryAndItsPageAreTheAppsOwn()
    {
        Assert.Equal("PatrickParve/BetterMAL", AppIdentity.Repository);
        Assert.Equal("https://github.com/PatrickParve/BetterMAL", AppIdentity.RepositoryUrl);
    }

    [Fact]
    public void AnimeThemesReadsUnderTheAppsUserAgent()
    {
        Assert.Equal(AppIdentity.UserAgent, AnimeThemesClient.UserAgent);
    }

    [Fact]
    public async Task AnAnimeThemesRequestCarriesExactlyThatUserAgent()
    {
        var handler = new FakeAnimeThemesHandler();
        handler.Enqueue(() => FakeAnimeThemesHandler.Json(EmptyAnimeThemesPage));

        await new InstantClient(handler).GetPageAsync(1);

        Assert.Equal("BetterMAL (https://github.com/PatrickParve/BetterMAL)", Assert.Single(handler.Requests).UserAgent);
    }
}
