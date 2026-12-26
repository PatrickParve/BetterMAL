using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Services.Compare;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AnimeTracker.Api.Tests.Controllers;

// add-list-comparison tasks 1.2 and 2.3: the lookup's answer by the fields the page reads, its
// two refusals (no body, too many ids), and the fetch's three outcomes (200, 404, 502), plus
// (add-compare-stats task 1.2) the fields the page's stats read. Route
// binding and JSON only happen in a real pipeline, so these requests go over HTTP to the
// controller alone, hosted on Kestrel in the process, with a fake service behind it. The cap
// itself is the service's (CompareAnimeServiceLookupTests); here, the controller's answer to it.
public class CompareControllerTests
{
    private static readonly CompareAnimeDto Frieren = new(
        AnimeId: 52991,
        Title: "Sousou no Frieren",
        EnglishTitle: "Frieren: Beyond Journey's End",
        PictureUrl: "https://cdn.myanimelist.net/images/anime/1015/138006l.jpg",
        MediaType: "tv",
        TotalEpisodes: 28,
        MalScore: 9.3,
        AiringStatus: "finished_airing",
        EpisodesAired: 28,
        IsHentai: false,
        Genres: ["Adventure", "Drama", "Fantasy", "Shounen"],
        Studios: ["Madhouse"],
        AiredFrom: new DateOnly(2023, 9, 29),
        AverageEpisodeDurationSeconds: 1440,
        HasDetails: true);

    // ---- POST api/compare/anime ----

    [Fact]
    public async Task TheLookupAnswersTheStoredAnimeByTheFieldsThePageReadsAndTheMissingIds()
    {
        var fake = new FakeService { Lookup = new CompareAnimeLookupDto([Frieren], [7]) };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsJsonAsync("api/compare/anime", new { animeIds = new[] { 52991, 7, 52991 } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([52991, 7, 52991], fake.LookedUp); // passed through; the service answers each once
        using var json = await Json(response);
        var item = json.RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(52991, item.GetProperty("animeId").GetInt32());
        Assert.Equal("Sousou no Frieren", item.GetProperty("title").GetString());
        Assert.Equal("Frieren: Beyond Journey's End", item.GetProperty("englishTitle").GetString());
        Assert.Equal("https://cdn.myanimelist.net/images/anime/1015/138006l.jpg", item.GetProperty("pictureUrl").GetString());
        Assert.Equal("tv", item.GetProperty("mediaType").GetString());
        Assert.Equal(28, item.GetProperty("totalEpisodes").GetInt32());
        Assert.Equal(9.3, item.GetProperty("malScore").GetDouble());
        Assert.Equal("finished_airing", item.GetProperty("airingStatus").GetString());
        Assert.Equal(28, item.GetProperty("episodesAired").GetInt32());
        Assert.False(item.GetProperty("isHentai").GetBoolean());
        Assert.Equal(["Adventure", "Drama", "Fantasy", "Shounen"], item.GetProperty("genres").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["Madhouse"], item.GetProperty("studios").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("2023-09-29", item.GetProperty("airedFrom").GetString()); // an ISO day, as My list's airedFrom
        Assert.Equal(1440, item.GetProperty("averageEpisodeDurationSeconds").GetInt32());
        Assert.True(item.GetProperty("hasDetails").GetBoolean());
        Assert.Equal([7], json.RootElement.GetProperty("missingIds").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Fact]
    public async Task UnknownValuesAreWrittenAsNull()
    {
        var bare = new CompareAnimeDto(5, "Bare", null, null, null, null, null, null, null, true, [], [], null, null, false);
        var fake = new FakeService { Lookup = new CompareAnimeLookupDto([bare], []) };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsJsonAsync("api/compare/anime", new { animeIds = new[] { 5 } });

        using var json = await Json(response);
        var item = json.RootElement.GetProperty("items")[0];
        foreach (var field in new[] { "englishTitle", "pictureUrl", "mediaType", "totalEpisodes", "malScore", "airingStatus", "episodesAired", "airedFrom", "averageEpisodeDurationSeconds" })
            Assert.Equal(JsonValueKind.Null, item.GetProperty(field).ValueKind);
        Assert.True(item.GetProperty("isHentai").GetBoolean());

        // No genres or studios stored is an empty list, never null.
        foreach (var field in new[] { "genres", "studios" })
        {
            Assert.Equal(JsonValueKind.Array, item.GetProperty(field).ValueKind);
            Assert.Equal(0, item.GetProperty(field).GetArrayLength());
        }
        Assert.False(item.GetProperty("hasDetails").GetBoolean());
    }

    [Fact]
    public async Task TooManyIdsAreABadRequest()
    {
        var fake = new FakeService { LookupFailure = new CompareLookupTooLargeException(CompareAnimeService.MaxLookupIds) };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsJsonAsync("api/compare/anime", new { animeIds = Enumerable.Range(1, 20_001).ToArray() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("At most 20000 anime can be looked up at once.", await ErrorAsync(response));
        Assert.Equal(20_001, fake.LookedUp!.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"animeIds":null}""")]
    public async Task ALookupWithNoIdsIsABadRequestAndNeverReachesTheService(string body)
    {
        var fake = new FakeService();
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsync(
            "api/compare/anime", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(fake.LookedUp);
    }

    [Fact]
    public async Task ALookupWhoseIdsAreNotWholeNumbersIsABadRequest()
    {
        var fake = new FakeService();
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsync(
            "api/compare/anime", new StringContent("""{"animeIds":["abc"]}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(fake.LookedUp);
    }

    // ---- POST api/compare/anime/{id}/fetch ----

    [Fact]
    public async Task AFetchedAnimeIsAnsweredWithWhatItsCardShows()
    {
        var fake = new FakeService { Fetched = Frieren };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsync("api/compare/anime/52991/fetch", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(52991, fake.FetchedId);
        using var json = await Json(response);
        Assert.Equal(52991, json.RootElement.GetProperty("animeId").GetInt32());
        Assert.Equal("Frieren: Beyond Journey's End", json.RootElement.GetProperty("englishTitle").GetString());
        Assert.Equal("https://cdn.myanimelist.net/images/anime/1015/138006l.jpg", json.RootElement.GetProperty("pictureUrl").GetString());
        Assert.Equal(9.3, json.RootElement.GetProperty("malScore").GetDouble());
        Assert.False(json.RootElement.GetProperty("isHentai").GetBoolean());
        Assert.Equal(4, json.RootElement.GetProperty("genres").GetArrayLength()); // the stats take a fetched anime's details
        Assert.True(json.RootElement.GetProperty("hasDetails").GetBoolean());
    }

    [Fact]
    public async Task AnAnimeMyAnimeListDoesNotHaveIsNotFound()
    {
        var fake = new FakeService { Fetched = null };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsync("api/compare/anime/99999999/fetch", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(99999999, fake.FetchedId);
        Assert.Equal("MyAnimeList has no such anime.", await ErrorAsync(response));
    }

    [Fact]
    public async Task AnyOtherFailureIsABadGatewayWithItsReason()
    {
        var fake = new FakeService
        {
            FetchFailure = new CompareAnimeFetchFailedException("MyAnimeList couldn't be reached.", new HttpRequestException("No such host is known.")),
        };
        await using var host = await TestHost.StartAsync(fake);

        var response = await host.Client.PostAsync("api/compare/anime/52991/fetch", content: null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("MyAnimeList couldn't be reached.", await ErrorAsync(response));
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private static async Task<string?> ErrorAsync(HttpResponseMessage response)
    {
        using var json = await Json(response);
        return json.RootElement.GetProperty("error").GetString();
    }

    private sealed class FakeService : ICompareAnimeService
    {
        public CompareAnimeLookupDto Lookup { get; init; } = new([], []);
        public Exception? LookupFailure { get; init; }
        public List<int>? LookedUp { get; private set; }

        public CompareAnimeDto? Fetched { get; init; }
        public Exception? FetchFailure { get; init; }
        public int? FetchedId { get; private set; }

        public Task<CompareAnimeLookupDto> LookupAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default)
        {
            LookedUp = [.. animeIds];
            return LookupFailure is null ? Task.FromResult(Lookup) : Task.FromException<CompareAnimeLookupDto>(LookupFailure);
        }

        public Task<CompareAnimeDto?> FetchAsync(int animeId, CancellationToken ct = default)
        {
            FetchedId = animeId;
            return FetchFailure is null ? Task.FromResult(Fetched) : Task.FromException<CompareAnimeDto?>(FetchFailure);
        }
    }

    // The read of a user's list has its own tests (CompareControllerMalListTests).
    private sealed class NoUsersList : ICompareMalListService
    {
        public Task<CompareMalListResult> ReadAsync(string userName, CancellationToken ct = default) => throw new NotImplementedException();
    }

    /// <summary>Only the one controller, so no other route or dependency is
    /// involved.</summary>
    private sealed class ControllerOnly(params Type[] types) : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => "CompareController";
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

        public static async Task<TestHost> StartAsync(ICompareAnimeService service)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(service);
            builder.Services.AddSingleton<ICompareMalListService>(new NoUsersList());
            builder.Services.AddControllers()
                .ConfigureApplicationPartManager(manager =>
                {
                    manager.ApplicationParts.Clear();
                    manager.ApplicationParts.Add(new ControllerOnly(typeof(CompareController)));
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
