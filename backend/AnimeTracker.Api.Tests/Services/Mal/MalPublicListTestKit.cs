using System.Collections.Concurrent;
using System.Net;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Auth;
using AnimeTracker.Api.Services.Setup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnimeTracker.Api.Tests.Services.Mal;

/// <summary>What the tests of another user's list stand on (compare-with-a-mal-user): the client as
/// the app registers it, with the real pacing handler, over a stand-in for MyAnimeList; and a log
/// that keeps every line.</summary>
internal static class MalPublicListTestKit
{
    public const string PrivateAnswer = """{"message":"","error":"not_permitted"}""";
    public const string NoSuchUserAnswer = """{"message":"","error":"not_found"}""";

    /// <summary>The app's own registration, waiting a millisecond after a throttle and not at all
    /// between requests unless told otherwise.</summary>
    public static IHttpClientBuilder AddPublicListClientOver(
        this IServiceCollection services, HttpMessageHandler myAnimeList, TimeSpan? backoff = null, TimeSpan? pace = null)
    {
        services.Configure<MalOptions>(options => options.ClientId = "client-id");
        services.AddSingleton<IMalTokenProvider>(new NoLogin());
        services.AddSingleton(new MalRequestPacer(pace ?? TimeSpan.Zero));
        services.AddSingleton<MalServiceHealth>();
        services.AddTransient(sp => new MalAuthPacingHandler(
            sp.GetRequiredService<IOptions<MalOptions>>(), sp.GetRequiredService<IMalTokenProvider>(),
            sp.GetRequiredService<MalRequestPacer>(), sp.GetRequiredService<MalServiceHealth>(),
            sp.GetRequiredService<ILogger<MalAuthPacingHandler>>(), initialBackoff: backoff ?? TimeSpan.FromMilliseconds(1)));

        return services.AddMalPublicListClient().ConfigurePrimaryHttpMessageHandler(() => myAnimeList);
    }

    public static HttpResponseMessage Answer(HttpStatusCode status, string body = "") => new(status) { Content = new StringContent(body) };

    /// <summary>MyAnimeList answering at once, by the number of the request, the first being
    /// 0.</summary>
    internal sealed class StandIn(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public ConcurrentQueue<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return Task.FromResult(answer(Requests.Count - 1));
        }
    }

    /// <summary>MyAnimeList never answering: a request ends when whoever made it gives up.</summary>
    internal sealed class NeverAnswers : HttpMessageHandler
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Asked => _asked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    // A public list is read without a login, so asking for one fails the test.
    private sealed class NoLogin : IMalTokenProvider
    {
        public Task<string?> GetValidAccessTokenAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MalRefreshResult> RefreshAfterRejectionAsync(string rejectedAccessToken, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MalRefreshResult?> RefreshIfExpiringWithinAsync(TimeSpan window, CancellationToken ct = default) => throw new NotImplementedException();
    }

    /// <summary>Everything a log could write, at every level: the category, the text, each value in
    /// it, the exception, and each scope with its own values.</summary>
    internal sealed class CapturingProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public IReadOnlyCollection<string> Lines => _lines;
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public bool IsEnabled(LogLevel logLevel) => true;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                lines.Enqueue($"{category} scope: {state} {Values(state)}");
                return null;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {Values(state)} {exception}");

            private static string Values(object? state) =>
                state is IEnumerable<KeyValuePair<string, object?>> values ? string.Join(" ", values.Select(v => $"{v.Key}={v.Value}")) : "";
        }
    }
}
