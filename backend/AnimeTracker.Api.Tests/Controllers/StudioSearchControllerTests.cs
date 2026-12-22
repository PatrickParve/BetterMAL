using System.Net;
using System.Reflection;
using System.Text.Json;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AnimeTracker.Api.Tests.Controllers;

// GET api/studios/search (add-my-top-anime-studio-search-and-instant-games task 3.2). Query binding only
// happens in a real pipeline, so these go over HTTP to the controller alone, on Kestrel in the process.
public class StudioSearchControllerTests
{
    // 210 studios of one anime each, more than the most the route gives.
    private static readonly List<AnimeTitleProjection> Many =
        [.. Enumerable.Range(1, 210).Select(i => new AnimeTitleProjection(i, $"Anime {i}", null, $"{i}.jpg", i, [$"Studio {i:000}"]))];

    [Theory]
    [InlineData("", 5)]
    [InlineData("&limit=1", 1)]
    [InlineData("&limit=10", 10)]
    [InlineData("&limit=200", 200)]
    [InlineData("&limit=201", 200)]
    [InlineData("&limit=5000", 200)]
    [InlineData("&limit=0", 1)]
    [InlineData("&limit=-4", 1)]
    public async Task TheLimitIsFiveUnlessGivenAndHeldToOneThroughTwoHundred(string limit, int expected)
    {
        await using var host = await TestHost.StartAsync(Many);

        using var body = await GetJsonAsync(host, $"api/studios/search?q=studio{limit}");

        Assert.Equal(expected, body.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task ALimitThatIsNoNumberIsRefused()
    {
        await using var host = await TestHost.StartAsync(Many);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("api/studios/search?q=studio&limit=lots")).StatusCode);
    }

    [Theory]
    [InlineData("api/studios/search")]
    [InlineData("api/studios/search?q=")]
    [InlineData("api/studios/search?q=%20%20")]
    [InlineData("api/studios/search?q=!!!")]
    [InlineData("api/studios/search?q=%22%22")]
    public async Task ABlankQueryAnswersAnEmptyList(string url)
    {
        await using var host = await TestHost.StartAsync(Many);

        using var body = await GetJsonAsync(host, url);

        Assert.Equal(JsonValueKind.Array, body.RootElement.ValueKind);
        Assert.Equal(0, body.RootElement.GetArrayLength());
    }

    [Theory]
    [InlineData("q=%22mappa%22", "MAPPA")] // the quotes reach the search
    [InlineData("q=a%2Fb+%2B", "A/B+")] // a slash and a plus sign too
    [InlineData("q=diomed%C3%A9a", "Diomedéa")]
    public async Task TheQueryReachesTheSearchWhole(string query, string expected)
    {
        await using var host = await TestHost.StartAsync(
            [new(1, "One", null, null, 1, ["MAPPA", "MAPPA Films"]), new(2, "Two", null, null, 2, ["A/B+", "Diomedéa"])]);

        using var body = await GetJsonAsync(host, $"api/studios/search?{query}");

        Assert.Equal(expected, Assert.Single(body.RootElement.EnumerateArray()).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("", "rx.jpg", "plain.jpg")]
    [InlineData("&hideHentai=false", "rx.jpg", "plain.jpg")]
    [InlineData("&hideHentai=true", "plain.jpg")]
    public async Task AResultIsANameACountAndItsPictures(string setting, params string[] pictures)
    {
        await using var host = await TestHost.StartAsync(
            [new(1, "One", null, "rx.jpg", 1, ["MAPPA"], "rx"), new(2, "Two", null, "plain.jpg", 2, ["MAPPA"], "r")]);

        using var body = await GetJsonAsync(host, $"api/studios/search?q=mappa{setting}");

        var studio = Assert.Single(body.RootElement.EnumerateArray());
        Assert.Equal(["name", "animeCount", "pictureUrls"], studio.EnumerateObject().Select(p => p.Name));
        Assert.Equal("MAPPA", studio.GetProperty("name").GetString());
        Assert.Equal(2, studio.GetProperty("animeCount").GetInt32());
        Assert.Equal(pictures, studio.GetProperty("pictureUrls").EnumerateArray().Select(p => p.GetString()));
    }

    private static async Task<JsonDocument> GetJsonAsync(TestHost host, string url)
    {
        var response = await host.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Only the one controller, so no other route or dependency is involved.</summary>
    private sealed class ControllerOnly : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(StudioSearchController);
        public IEnumerable<TypeInfo> Types => [typeof(StudioSearchController).GetTypeInfo()];
    }

    private sealed class TestHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client => client;

        public static async Task<TestHost> StartAsync(List<AnimeTitleProjection> rows)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<IAnimeSearchIndex>(new FakeAnimeSearchIndex(rows));
            builder.Services.AddScoped<StudioSearchService>();
            builder.Services.AddControllers().ConfigureApplicationPartManager(manager =>
            {
                manager.ApplicationParts.Clear();
                manager.ApplicationParts.Add(new ControllerOnly());
            });

            var app = builder.Build();
            app.MapControllers();
            await app.StartAsync();
            return new TestHost(app, new HttpClient { BaseAddress = new Uri(app.Urls.First().TrimEnd('/') + "/") });
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
