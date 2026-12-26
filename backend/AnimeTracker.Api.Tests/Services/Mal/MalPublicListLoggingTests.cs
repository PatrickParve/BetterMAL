using System.Net;
using System.Net.Sockets;
using AnimeTracker.Api.Services.Mal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static AnimeTracker.Api.Tests.Services.Mal.MalPublicListTestKit;

namespace AnimeTracker.Api.Tests.Services.Mal;

// compare-with-a-mal-user design.md D6: another user's name reaches no log. This runs over the
// registration the app itself runs with (AddMalPublicListClient) and the real pacing handler, with
// every category captured from Trace up. Two things keep the name out: the client's requests aren't
// logged by the client factory, and the handler's throttle warning calls the request by a label.
public class MalPublicListLoggingTests
{
    private const string Name = "Kaori_1987";
    private const string OnePage = """
        {"data":[{"node":{"id":1,"title":"A1"},"list_status":{"status":"completed","score":8,"num_episodes_watched":12,
        "is_rewatching":false,"num_times_rewatched":0}}],"paging":{}}
        """;

    [Fact]
    public async Task ASuccessLogsNoName()
    {
        var run = await RunAsync(() => Answer(HttpStatusCode.OK, OnePage));

        Assert.Single(Assert.IsType<MalPublicListResult.Listed>(run.Result).Entries);
        AssertNameless(run);
        // And it went out as the app's own: its client id, no login, the user's address.
        var request = Assert.Single(run.Requests);
        Assert.Equal($"/v2/users/{Name}/animelist", request.RequestUri!.AbsolutePath);
        Assert.Equal("api.myanimelist.net", request.RequestUri.Host);
        Assert.Equal(["client-id"], request.Headers.GetValues("X-MAL-Client-ID"));
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task AThrottledReadIsLoggedWithoutTheName()
    {
        var run = await RunAsync(
            () => Answer(HttpStatusCode.Forbidden, "<html></html>"),
            () => Answer(HttpStatusCode.Forbidden, "<html></html>"),
            () => Answer(HttpStatusCode.OK, OnePage));

        Assert.IsType<MalPublicListResult.Listed>(run.Result);
        AssertNameless(run);
        Assert.Equal(2, run.Lines.Count(line => line.Contains("MAL API returned 403 (throttled) for GET a user's list;")));
    }

    [Fact]
    public async Task AThrottleThatOutlastsEveryRetryLogsNoName()
    {
        var run = await RunAsync(Enumerable.Repeat<Respond>(() => Answer(HttpStatusCode.Forbidden, ""), 5).ToArray());

        Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<HttpRequestException>(run.Thrown).StatusCode);
        AssertNameless(run);
        Assert.Equal(4, run.Lines.Count(line => line.Contains("a user's list")));
    }

    [Fact]
    public async Task APrivateListLogsNoName()
    {
        var run = await RunAsync(() => Answer(HttpStatusCode.Forbidden, PrivateAnswer));

        Assert.IsType<MalPublicListResult.Private>(run.Result);
        AssertNameless(run);
    }

    [Fact]
    public async Task NoSuchUserLogsNoName()
    {
        var run = await RunAsync(() => Answer(HttpStatusCode.NotFound, NoSuchUserAnswer));

        Assert.IsType<MalPublicListResult.NoSuchUser>(run.Result);
        AssertNameless(run);
    }

    [Fact]
    public async Task AServerErrorLogsNoName()
    {
        var run = await RunAsync(() => Answer(HttpStatusCode.InternalServerError, "<html></html>"));

        Assert.Equal(HttpStatusCode.InternalServerError, Assert.IsType<HttpRequestException>(run.Thrown).StatusCode);
        AssertNameless(run);
    }

    [Fact]
    public async Task ARefusedConnectionLogsNoName()
    {
        // The real socket handler, refused where it would connect: nothing leaves this machine.
        var run = await RunAsync(new SocketsHttpHandler
        {
            ConnectCallback = (_, _) => throw new SocketException((int)SocketError.ConnectionRefused),
        });

        var refused = Assert.IsType<HttpRequestException>(run.Thrown);
        Assert.Equal(HttpRequestError.ConnectionError, refused.HttpRequestError);
        AssertNameless(run);
    }

    [Fact]
    public async Task ATimeoutLogsNoName()
    {
        var run = await RunAsync(new NeverAnswers(), timeout: TimeSpan.FromMilliseconds(100));

        Assert.IsType<TaskCanceledException>(run.Thrown);
        AssertNameless(run);
    }

    // What the others lean on: with this same capture, a client registered as the app's other four
    // are does write the address of every request.
    [Fact]
    public async Task TheCaptureSeesWhatAnOrdinaryClientLogs()
    {
        var log = new CapturingProvider();
        await using var provider = Services(log, new StandIn(_ => Answer(HttpStatusCode.OK, """{"id":1,"title":"A1"}""")), timeout: null);

        await provider.GetRequiredService<IMalCompareClient>().GetCompareAnimeAsync(1);

        Assert.Contains(log.Lines, line => line.Contains("https://api.myanimelist.net/v2/anime/1"));
    }

    private delegate HttpResponseMessage Respond();

    private sealed record Run(
        MalPublicListResult? Result, Exception? Thrown, IReadOnlyCollection<string> Lines, IReadOnlyList<HttpRequestMessage> Requests);

    // Neither a line nor the exception a caller might log.
    private static void AssertNameless(Run run)
    {
        Assert.DoesNotContain(run.Lines, line => line.Contains(Name, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Name, run.Thrown?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<Run> RunAsync(params Respond[] script)
    {
        var myAnimeList = new StandIn(i => script[i]());
        var run = await RunAsync(myAnimeList);
        Assert.Equal(script.Length, myAnimeList.Requests.Count);
        return run with { Requests = [.. myAnimeList.Requests] };
    }

    private static async Task<Run> RunAsync(HttpMessageHandler myAnimeList, TimeSpan? timeout = null)
    {
        var log = new CapturingProvider();
        await using var provider = Services(log, myAnimeList, timeout);

        MalPublicListResult? result = null;
        var thrown = await Record.ExceptionAsync(async () =>
            result = await provider.GetRequiredService<IMalPublicListClient>().GetPublicListAsync(Name));

        return new Run(result, thrown, log.Lines, []);
    }

    private static ServiceProvider Services(CapturingProvider log, HttpMessageHandler myAnimeList, TimeSpan? timeout)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(log));
        services.AddPublicListClientOver(myAnimeList).ConfigureHttpClient(client => client.Timeout = timeout ?? client.Timeout);
        services.AddHttpClient<IMalCompareClient, MalClient>(client => client.BaseAddress = new Uri("https://api.myanimelist.net/v2/"))
            .AddHttpMessageHandler<MalAuthPacingHandler>()
            .ConfigurePrimaryHttpMessageHandler(() => myAnimeList);
        return services.BuildServiceProvider();
    }
}
