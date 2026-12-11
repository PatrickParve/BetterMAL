using AnimeTracker.Api.Data;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "The app checks GitHub about once a day" (add-update-notice design
// D4): the hourly tick runs the real check in a scope of its own, over a real DI
// container, so the scopes and the DbContext each one owns are the production ones.
// Only GitHub is faked. Nothing from first-run setup, MyAnimeList or AniList is
// registered, so resolving any of it would fail.
public class UpdateCheckBackgroundServiceTests
{
    private static ServiceProvider BuildProvider(FakeReleaseClient client, bool checkResolves = true)
    {
        // One name for the whole provider: the options are built once per scope, so a
        // name made inside the lambda would give every tick a database of its own.
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnimeTrackerDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddSingleton<IGitHubReleaseClient>(client);
        services.AddSingleton(UpdateCheckTestKit.Running("1.2.0"));

        if (checkResolves)
            services.AddScoped<UpdateCheckService>();
        else
            services.AddScoped<UpdateCheckService>(_ => throw new InvalidOperationException("the check couldn't be made"));

        return services.BuildServiceProvider();
    }

    private static UpdateCheckBackgroundService CreateService(
        ServiceProvider provider, CapturingLogger<UpdateCheckBackgroundService>? logger = null) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), logger ?? new CapturingLogger<UpdateCheckBackgroundService>());

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition() && !timeout.IsCancellationRequested)
            await Task.Delay(10, CancellationToken.None);
    }

    [Fact]
    public async Task ADueCheckCallsGitHubOnce_AndOneThatIsNotDueDoesntCallIt()
    {
        var client = new FakeReleaseClient().Answer("v1.3.0");
        using var provider = BuildProvider(client);
        var service = CreateService(provider);

        await service.RunIterationAsync(CancellationToken.None); // no record: due
        Assert.Equal(1, client.Calls);

        await service.RunIterationAsync(CancellationToken.None); // just checked: not due
        Assert.Equal(1, client.Calls);

        using var scope = provider.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>().UpdateCheckStates.SingleAsync();
        Assert.Equal("1.3.0", stored.LatestVersion);
    }

    [Fact]
    public async Task AFailedCheckIsTriedAgainOnTheNextTick()
    {
        var client = new FakeReleaseClient()
            .Throw(new GitHubReleaseException("GitHub answered with HTTP 503."))
            .Answer("v1.3.0");
        using var provider = BuildProvider(client);
        var service = CreateService(provider);

        await service.RunIterationAsync(CancellationToken.None);
        await service.RunIterationAsync(CancellationToken.None);

        Assert.Equal(2, client.Calls);
    }

    [Fact]
    public async Task ItNeedsNothingFromSetupMyAnimeListOrAniList()
    {
        // The provider registers none of them, and the iteration still runs: it
        // doesn't wait for first-run setup.
        var client = new FakeReleaseClient().Answer("v1.3.0");
        using var provider = BuildProvider(client);

        await CreateService(provider).RunIterationAsync(CancellationToken.None);

        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task TheFirstIterationRunsAtOnceOnStart()
    {
        var client = new FakeReleaseClient().Answer("v1.3.0");
        using var provider = BuildProvider(client);
        var service = CreateService(provider);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitForAsync(() => client.Calls > 0);

            Assert.Equal(1, client.Calls);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    // --- The loop ---

    [Fact]
    public async Task AnExceptionFromInsideTheIterationIsLoggedAndTheLoopCarriesOn()
    {
        var logger = new CapturingLogger<UpdateCheckBackgroundService>();
        using var provider = BuildProvider(new FakeReleaseClient(), checkResolves: false);
        var service = CreateService(provider, logger);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitForAsync(() => logger.Lines.Any(l => l.StartsWith("Error", StringComparison.Ordinal)));

            Assert.Contains(logger.Lines, l => l.StartsWith("Error", StringComparison.Ordinal) && l.Contains("Update check", StringComparison.Ordinal));

            // Give an exiting loop time to finish; a live one sits in its hourly delay.
            await Task.WhenAny(service.ExecuteTask!, Task.Delay(500, CancellationToken.None));
            Assert.False(service.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StoppingEndsTheLoop()
    {
        var client = new FakeReleaseClient().Answer("v1.3.0");
        using var provider = BuildProvider(client);
        var service = CreateService(provider);

        await service.StartAsync(CancellationToken.None);
        await WaitForAsync(() => client.Calls > 0);
        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(service.ExecuteTask!.IsCompleted);
    }
}
