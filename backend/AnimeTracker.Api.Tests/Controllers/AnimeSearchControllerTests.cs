using System.Net;
using System.Reflection;
using System.Text.Json;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Services.Search;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AnimeTracker.Api.Tests.Controllers;

// add-guess-the-anime task 1.4: the type-ahead route's two optional parameters.
// Query binding only happens in a real pipeline, so these go over HTTP to the
// controller alone, on Kestrel in the process, with a fake service behind it.
public class AnimeSearchControllerTests
{
    [Fact]
    public async Task WithNeitherParameterTheSearchIsWhatItWas()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.GetAsync("api/anime/search?q=gundam");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("gundam", 5, true, true, false), fake.Call);
    }

    [Fact]
    public async Task TheLocalStageStillSkipsTheLiveSearch()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        await host.Client.GetAsync("api/anime/search?q=gundam&stage=local");

        Assert.Equal(("gundam", 5, false, true, false), fake.Call);
    }

    [Fact]
    public async Task SeriesFalseLeavesSeriesOut()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        await host.Client.GetAsync("api/anime/search?q=demon&series=false");

        Assert.Equal(("demon", 5, true, false, false), fake.Call);
    }

    [Fact]
    public async Task SeriesTrueIsTheDefault()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        await host.Client.GetAsync("api/anime/search?q=demon&series=true");

        Assert.Equal(("demon", 5, true, true, false), fake.Call);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    [InlineData(500, 60)]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    public async Task TheLimitIsClampedToSixty(int asked, int used)
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        await host.Client.GetAsync($"api/anime/search?q=demon&series=false&limit={asked}");

        Assert.Equal(used, fake.Call?.Limit);
    }

    // --- add-studio-pages task 3.3 (design.md D9): studios=true, asked for by the two bars only ---

    [Fact]
    public async Task WithoutStudiosNoStudioRowIsAskedForOrSent()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        var rows = await RowsAsync(host, "api/anime/search?q=mappa");

        Assert.False(fake.Call?.IncludeStudios);
        Assert.DoesNotContain(rows, row => row.GetProperty("kind").GetString() == "studio");
        // An anime row reads exactly as before: no studio fields on it.
        var anime = Assert.Single(rows);
        Assert.False(anime.TryGetProperty("name", out _));
        Assert.False(anime.TryGetProperty("animeCount", out _));
    }

    [Theory]
    [InlineData("api/anime/search?q=mappa&studios=true", true)]
    [InlineData("api/anime/search?q=mappa&studios=true&stage=local", false)]
    public async Task StudiosTrueSendsTheStudioRowFirstWithItsNameAndCount(string url, bool includeLive)
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        var rows = await RowsAsync(host, url);

        Assert.Equal(("mappa", 5, includeLive, true, true), fake.Call);
        var studio = rows[0];
        Assert.Equal("studio", studio.GetProperty("kind").GetString());
        Assert.Equal("MAPPA", studio.GetProperty("name").GetString());
        Assert.Equal(45, studio.GetProperty("animeCount").GetInt32());
        Assert.Equal("anime", rows[1].GetProperty("kind").GetString());
        Assert.False(rows[1].TryGetProperty("name", out _));
    }

    [Fact]
    public async Task StudiosFalseIsTheDefault()
    {
        var fake = new FakeSearch();
        await using var host = await TestHost.StartAsync(fake);

        await host.Client.GetAsync("api/anime/search?q=mappa&studios=false");

        Assert.Equal(("mappa", 5, true, true, false), fake.Call);
    }

    private static async Task<List<JsonElement>> RowsAsync(TestHost host, string url)
    {
        var response = await host.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateArray().Select(row => row.Clone()).ToList();
    }

    private sealed class FakeSearch : IAnimeSearchService
    {
        public (string Query, int Limit, bool IncludeLive, bool IncludeSeries, bool IncludeStudios)? Call { get; private set; }

        // A studio row when one is asked for, and one anime row either way, so the wire
        // shape of both kinds is read through the real pipeline.
        public Task<List<AnimeSearchResultDto>> SearchAsync(
            string query, int limit, bool includeLive, bool includeSeries = true, bool includeStudios = false,
            CancellationToken ct = default)
        {
            Call = (query, limit, includeLive, includeSeries, includeStudios);
            List<AnimeSearchResultDto> rows = includeStudios ? [AnimeSearchResultDto.ForStudio("MAPPA", 45)] : [];
            rows.Add(AnimeSearchResultDto.ForAnime(40748, "Jujutsu Kaisen", null, null));
            return Task.FromResult(rows);
        }

        public Task<SearchPageDto> SearchPageAsync(
            string query, string sortKey, int offset, int limit, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    /// <summary>Only the one controller, so no other route or dependency is
    /// involved.</summary>
    private sealed class ControllerOnly(params Type[] types) : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => "AnimeSearchController";
        public IEnumerable<TypeInfo> Types => types.Select(t => t.GetTypeInfo());
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private TestHost(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<TestHost> StartAsync(IAnimeSearchService service)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(service);
            builder.Services.AddControllers()
                .ConfigureApplicationPartManager(manager =>
                {
                    manager.ApplicationParts.Clear();
                    manager.ApplicationParts.Add(new ControllerOnly(typeof(AnimeSearchController)));
                });

            var app = builder.Build();
            app.MapControllers();
            await app.StartAsync();

            var client = new HttpClient { BaseAddress = new Uri(app.Urls.First().TrimEnd('/') + "/") };
            return new TestHost(app, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
