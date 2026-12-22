using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Services.Library;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Tests.Controllers;

// TopAnimeController: an unsupported `type` is rejected with 400 rather than
// silently falling back to All (design.md D4) — a silent fallback would
// render the All list under a highlighted, wrong button. Get and Refresh both
// apply that same rule, before either touches the service (design D2, tasks
// 2.5/3.5).
public class TopAnimeControllerTests
{
    [Fact]
    public async Task Get_UnsupportedTypeIsRejectedWithoutReachingTheService()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Get("ona", CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.RequestedTypes); // never called through to the service
    }

    [Fact]
    public async Task Get_OmittedTypeDefaultsToAll()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Get(null, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(["all"], service.RequestedTypes);
    }

    [Fact]
    public async Task Get_SupportedTypeIsPassedThrough()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Get("movie", CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(["movie"], service.RequestedTypes);
    }

    [Fact]
    public async Task Refresh_UnsupportedTypeIsRejectedWithoutReachingTheService()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Refresh("ona", CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.RefreshedTypes);
    }

    [Fact]
    public async Task Refresh_OmittedTypeDefaultsToAll()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Refresh(null, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(["all"], service.RefreshedTypes);
    }

    [Fact]
    public async Task Refresh_SupportedTypeIsPassedThrough()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        var result = await controller.Refresh("movie", CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(["movie"], service.RefreshedTypes);
    }

    // design D6 of add-my-top-anime-studio-search-and-instant-games: my ranking has a route
    // of its own, and `mine` is never a ranking that could be asked of MyAnimeList.
    [Fact]
    public async Task MineIsNotARankingTypeOfEitherRoute()
    {
        var service = new RecordingTopAnimeService();
        var controller = new TopAnimeController(service, new StoredMyTopAnime());

        Assert.IsType<BadRequestObjectResult>(await controller.Get("mine", CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.Refresh("mine", CancellationToken.None));
        Assert.Empty(service.RequestedTypes);
        Assert.Empty(service.RefreshedTypes);
    }

    [Fact]
    public async Task MineAnswersMyRankingWithoutTouchingMyAnimeListsLists()
    {
        var service = new RecordingTopAnimeService();
        var mine = new StoredMyTopAnime(new TopAnimeItemDto(1, 21, "First", null, null, null, null, null, null, null, null));
        var controller = new TopAnimeController(service, mine);

        var result = Assert.IsType<OkObjectResult>(await controller.Mine(CancellationToken.None));

        Assert.Equal(21, Assert.Single(Assert.IsType<List<TopAnimeItemDto>>(result.Value)).AnimeId);
        Assert.Empty(service.RequestedTypes);
        Assert.Empty(service.RefreshedTypes);
    }

    private sealed class StoredMyTopAnime(params TopAnimeItemDto[] items) : IMyTopAnimeService
    {
        public Task<List<TopAnimeItemDto>> GetAsync(CancellationToken ct = default) => Task.FromResult(items.ToList());
    }

    private sealed class RecordingTopAnimeService : ITopAnimeService
    {
        public List<string> RequestedTypes { get; } = [];
        public List<string> RefreshedTypes { get; } = [];

        public Task<List<TopAnimeItemDto>> GetRankingAsync(string rankingType, CancellationToken ct = default)
        {
            RequestedTypes.Add(rankingType);
            return Task.FromResult(new List<TopAnimeItemDto>());
        }

        public Task<TopAnimeRefreshResultDto> RefreshAsync(string rankingType, CancellationToken ct = default)
        {
            RefreshedTypes.Add(rankingType);
            return Task.FromResult(new TopAnimeRefreshResultDto(TopAnimeRefreshOutcome.Skipped));
        }
    }
}
