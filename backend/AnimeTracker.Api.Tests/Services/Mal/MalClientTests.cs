using System.Globalization;
using System.Net;
using System.Text;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using Microsoft.AspNetCore.WebUtilities;

namespace AnimeTracker.Api.Tests.Services.Mal;

// MalClient's paging loops (GetFullUserAnimeListAsync, GetFullSeasonAsync) take
// the next page's offset from MAL's own `paging.next` link, rather than
// assuming every page is full (design.md D1). Exercised over a real HttpClient
// and a stub handler scripted by offset, so a request for the wrong page fails
// loudly instead of quietly returning the wrong data. Also covers the
// `my_list_status` PATCH, including that `is_rewatching` is no longer sent or
// modelled (design.md D3).
public class MalClientTests
{
    private static MalClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.myanimelist.net/v2/") });

    private static string? Query(Uri uri, string key) =>
        QueryHelpers.ParseQuery(uri.Query).TryGetValue(key, out var values) ? values.ToString() : null;

    private static List<int> RequestedOffsets(OffsetScriptedHandler stub) =>
        stub.Requests.Select(uri => int.Parse(Query(uri, "offset")!, CultureInfo.InvariantCulture)).ToList();

    private static string AnimeListPage(int startId, int count, string? next = null) =>
        BuildPage(Enumerable.Range(startId, count).Select(id => $$$"""{"node":{"id":{{{id}}},"title":"A{{{id}}}"}}"""), next);

    private static string UserListPage(int startId, int count, string? next = null) =>
        BuildPage(Enumerable.Range(startId, count).Select(id =>
            $$$"""{"node":{"id":{{{id}}},"title":"A{{{id}}}"},"list_status":{"status":"watching"}}"""), next);

    private static string BuildPage(IEnumerable<string> items, string? next)
    {
        var paging = next is null ? "{}" : $$"""{"next":"{{next}}"}""";
        return $$"""{"data":[{{string.Join(",", items)}}],"paging":{{paging}}}""";
    }

    private static async Task<(List<int> Ids, List<int> Offsets, List<int> PageCounts)> RunUserListAsync(
        Dictionary<int, (HttpStatusCode Status, string Json)> script)
    {
        var stub = new OffsetScriptedHandler(script);
        var client = CreateClient(stub);
        var pageCounts = new List<int>();

        var result = await client.GetFullUserAnimeListAsync(onPageRead: pageCounts.Add);

        return (result.Select(e => e.Node.Id).ToList(), RequestedOffsets(stub), pageCounts);
    }

    private static async Task<(List<int>? Ids, List<int> Offsets)> RunSeasonAsync(
        Dictionary<int, (HttpStatusCode Status, string Json)> script)
    {
        var stub = new OffsetScriptedHandler(script);
        var client = CreateClient(stub);

        var result = await client.GetFullSeasonAsync(2024, "spring");

        Assert.All(stub.Requests, uri => Assert.Equal("/v2/anime/season/2024/spring", uri.AbsolutePath));
        return (result?.Select(e => e.Node.Id).ToList(), RequestedOffsets(stub));
    }

    // --- GetFullUserAnimeListAsync ---

    [Fact]
    public async Task UserListAShortPageStartsTheNextRequestAtMalsOffset()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 98, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 50)),
        };

        var (ids, offsets, pageCounts) = await RunUserListAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(Enumerable.Range(1, 98).Concat(Enumerable.Range(101, 50)), ids);
        Assert.Equal(new[] { 98, 148 }, pageCounts);
    }

    [Fact]
    public async Task UserListANextLinkWithoutAnOffsetFallsBackOnePageSize()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next: "https://api.myanimelist.net/v2/users/@me/animelist?limit=100")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 10)),
        };

        var (_, offsets, _) = await RunUserListAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
    }

    [Theory]
    [InlineData("offset=0")]
    [InlineData("offset=abc")]
    public async Task UserListANextLinkOffsetThatDoesNotAdvanceFallsBackAndKeepsGoing(string offsetParam)
    {
        var next = $"https://api.myanimelist.net/v2/users/@me/animelist?{offsetParam}&limit=100";
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next)),
            [100] = (HttpStatusCode.OK, UserListPage(101, 100, next)),
            [200] = (HttpStatusCode.OK, UserListPage(201, 5)),
        };

        var (_, offsets, _) = await RunUserListAsync(script);

        Assert.Equal(new[] { 0, 100, 200 }, offsets);
    }

    [Fact]
    public async Task UserListNoNextLinkMakesExactlyOneRequest()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 30)),
        };

        var (ids, offsets, _) = await RunUserListAsync(script);

        Assert.Equal(new[] { 0 }, offsets);
        Assert.Equal(30, ids.Count);
    }

    [Fact]
    public async Task UserListAnEmptyPageEndsTheReadEvenWithANextLink()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 0, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=200&limit=100")),
        };

        var (ids, offsets, _) = await RunUserListAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(100, ids.Count);
    }

    [Fact]
    public async Task UserListRequestsKeepTheAppsOwnFieldsAndExcludeIsRewatching()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&fields=id&nsfw=1")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 5)),
        };
        var stub = new OffsetScriptedHandler(script);
        var client = CreateClient(stub);

        await client.GetFullUserAnimeListAsync();

        var firstFields = Query(stub.Requests[0], "fields");
        Assert.Equal(firstFields, Query(stub.Requests[1], "fields"));
        Assert.Equal("true", Query(stub.Requests[1], "nsfw"));
        Assert.Contains("list_status{status,score,num_episodes_watched,start_date,finish_date,num_times_rewatched}", firstFields);
        Assert.DoesNotContain("is_rewatching", firstFields);
    }

    // --- GetUserAnimeListPagesAsync / GetUserAnimeCountAsync (first-run setup's reads) ---

    private static async Task<(List<List<int>> Pages, List<int> Offsets)> RunSetupPagesAsync(
        Dictionary<int, (HttpStatusCode Status, string Json)> script)
    {
        var stub = new OffsetScriptedHandler(script);
        var pages = new List<List<int>>();

        await foreach (var page in CreateClient(stub).GetUserAnimeListPagesAsync())
            pages.Add(page.Select(e => e.Node.Id).ToList());

        return (pages, RequestedOffsets(stub));
    }

    [Fact]
    public async Task SetupPagesArriveOneAtATimeAndStartTheNextAtMalsOffset()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 98, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 50)),
        };

        var (pages, offsets) = await RunSetupPagesAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(new[] { 98, 50 }, pages.Select(p => p.Count));
        Assert.Equal(Enumerable.Range(1, 98), pages[0]);
    }

    [Fact]
    public async Task SetupPagesEndOnAnEmptyPageAndWithoutANextLink()
    {
        var emptyThenNext = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, UserListPage(101, 0, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=200&limit=100")),
        };
        var (pages, offsets) = await RunSetupPagesAsync(emptyThenNext);
        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(new[] { 100, 0 }, pages.Select(p => p.Count));

        var single = new Dictionary<int, (HttpStatusCode, string)> { [0] = (HttpStatusCode.OK, UserListPage(1, 30)) };
        var (singlePages, singleOffsets) = await RunSetupPagesAsync(single);
        Assert.Equal(new[] { 0 }, singleOffsets);
        Assert.Single(singlePages);
    }

    [Fact]
    public async Task SetupPagesAskForTheBasicRowFieldsOnTheListEndpointWithNsfw()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)> { [0] = (HttpStatusCode.OK, UserListPage(1, 3)) };
        var stub = new OffsetScriptedHandler(script);

        await foreach (var _ in CreateClient(stub).GetUserAnimeListPagesAsync()) { }

        var request = stub.Requests.Single();
        Assert.Equal("/v2/users/@me/animelist", request.AbsolutePath);
        Assert.Equal("100", Query(request, "limit"));
        Assert.Equal("true", Query(request, "nsfw"));
        Assert.Equal(MalClient.SetupListFields, Query(request, "fields"));
        foreach (var field in new[] { "genres", "synopsis", "average_episode_duration", "source", "broadcast", "studios", "start_date", "end_date" })
            Assert.Contains(field, MalClient.SetupListFields);
        Assert.Contains("list_status{status,score,num_episodes_watched,start_date,finish_date,num_times_rewatched}", MalClient.SetupListFields);
    }

    [Fact]
    public async Task SetupPagesAFailurePartwayThroughThrowsAfterTheEarlierPageWasHandedOver()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, UserListPage(1, 100, next: "https://api.myanimelist.net/v2/users/@me/animelist?offset=100&limit=100")),
            [100] = (HttpStatusCode.InternalServerError, "{}"),
        };
        var handedOver = 0;

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var page in CreateClient(new OffsetScriptedHandler(script)).GetUserAnimeListPagesAsync())
                handedOver += page.Count;
        });

        Assert.Equal(100, handedOver); // page one was already the caller's to store
    }

    [Fact]
    public async Task UserAnimeCountReadsNumItemsFromTheBearerStatisticsCall()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"id":1,"name":"me","anime_statistics":{"num_items_watching":6,"num_items":624}}""");

        var count = await CreateClient(handler).GetUserAnimeCountAsync();

        Assert.Equal(624, count);
        Assert.Equal("/v2/users/@me", handler.Request!.RequestUri!.AbsolutePath);
        Assert.Equal("anime_statistics", Query(handler.Request.RequestUri, "fields"));
        Assert.True(handler.Request.Options.TryGetValue(MalRequestOptions.AuthModeKey, out var mode));
        Assert.Equal(MalAuthMode.Bearer, mode);
    }

    [Theory]
    [InlineData("""{"id":1,"name":"me"}""")]
    [InlineData("""{"anime_statistics":{}}""")]
    public async Task UserAnimeCountIsNullWhenMalGivesNoCount(string json)
    {
        Assert.Null(await CreateClient(new RecordingHandler(HttpStatusCode.OK, json)).GetUserAnimeCountAsync());
    }

    [Fact]
    public async Task UserAnimeCountThrowsOnAFailedRequest()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateClient(new RecordingHandler(HttpStatusCode.InternalServerError, "{}")).GetUserAnimeCountAsync());
    }

    // --- GetFullSeasonAsync ---

    [Fact]
    public async Task SeasonAShortPageStartsTheNextRequestAtMalsOffset()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 98, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, AnimeListPage(101, 50)),
        };

        var (ids, offsets) = await RunSeasonAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(Enumerable.Range(1, 98).Concat(Enumerable.Range(101, 50)), ids);
    }

    [Fact]
    public async Task SeasonANextLinkWithoutAnOffsetFallsBackOnePageSize()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 100, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?limit=100")),
            [100] = (HttpStatusCode.OK, AnimeListPage(101, 10)),
        };

        var (_, offsets) = await RunSeasonAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
    }

    [Theory]
    [InlineData("offset=0")]
    [InlineData("offset=abc")]
    public async Task SeasonANextLinkOffsetThatDoesNotAdvanceFallsBackAndKeepsGoing(string offsetParam)
    {
        var next = $"https://api.myanimelist.net/v2/anime/season/2024/spring?{offsetParam}&limit=100";
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 100, next)),
            [100] = (HttpStatusCode.OK, AnimeListPage(101, 100, next)),
            [200] = (HttpStatusCode.OK, AnimeListPage(201, 5)),
        };

        var (_, offsets) = await RunSeasonAsync(script);

        Assert.Equal(new[] { 0, 100, 200 }, offsets);
    }

    [Fact]
    public async Task SeasonNoNextLinkMakesExactlyOneRequest()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 30)),
        };

        var (ids, offsets) = await RunSeasonAsync(script);

        Assert.Equal(new[] { 0 }, offsets);
        Assert.Equal(30, ids!.Count);
    }

    [Fact]
    public async Task SeasonAnEmptyPageEndsTheReadEvenWithANextLink()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 100, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?offset=100&limit=100")),
            [100] = (HttpStatusCode.OK, AnimeListPage(101, 0, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?offset=200&limit=100")),
        };

        var (ids, offsets) = await RunSeasonAsync(script);

        Assert.Equal(new[] { 0, 100 }, offsets);
        Assert.Equal(100, ids!.Count);
    }

    [Fact]
    public async Task SeasonRequestsKeepTheAppsOwnFieldsAndNsfw()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 100, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?offset=100&fields=id&nsfw=1")),
            [100] = (HttpStatusCode.OK, AnimeListPage(101, 5)),
        };
        var stub = new OffsetScriptedHandler(script);
        var client = CreateClient(stub);

        await client.GetFullSeasonAsync(2024, "spring");

        Assert.Equal(Query(stub.Requests[0], "fields"), Query(stub.Requests[1], "fields"));
        Assert.Equal("true", Query(stub.Requests[1], "nsfw"));
    }

    [Fact]
    public async Task SeasonFirstPage404ReturnsNullAfterOneRequest()
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.NotFound, ""),
        };

        var (ids, offsets) = await RunSeasonAsync(script);

        Assert.Null(ids);
        Assert.Equal(new[] { 0 }, offsets);
    }

    // Season pruning depends on this: a partial list must never reach
    // FetchAndCacheAsync, since it can't distinguish a genuinely short season
    // from one MAL stopped paging through. A failure on any page after the
    // first — a later page is never 404-tolerant, only page 0 is — must throw
    // rather than return whatever pages succeeded before it.
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task SeasonAFailurePartwayThroughPagingThrows(HttpStatusCode statusAtOffset100)
    {
        var script = new Dictionary<int, (HttpStatusCode, string)>
        {
            [0] = (HttpStatusCode.OK, AnimeListPage(1, 100, next: "https://api.myanimelist.net/v2/anime/season/2024/spring?offset=100&limit=100")),
            [100] = (statusAtOffset100, ""),
        };
        var stub = new OffsetScriptedHandler(script);
        var client = CreateClient(stub);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetFullSeasonAsync(2024, "spring"));

        Assert.Equal(new[] { 0, 100 }, RequestedOffsets(stub));
    }

    // --- GetCompareAnimeAsync (the compare page's fetch, add-list-comparison design.md D8 and
    // add-compare-stats design.md D5) ---

    [Fact]
    public async Task CompareAnimeAsksForTheSeasonListingsFieldsPlusGenresAndEpisodeLengthWithTheClientId()
    {
        var seasonStub = new OffsetScriptedHandler(new Dictionary<int, (HttpStatusCode, string)> { [0] = (HttpStatusCode.OK, AnimeListPage(1, 1)) });
        await CreateClient(seasonStub).GetFullSeasonAsync(2024, "spring");
        var seasonFields = Query(seasonStub.Requests.Single(), "fields")!;

        var stub = new RecordingHandler(HttpStatusCode.OK,
            """{"id":52991,"title":"Sousou no Frieren","alternative_titles":{"en":"Frieren: Beyond Journey's End"},"mean":9.3,"media_type":"tv","num_episodes":28,"rating":"pg_13","start_date":"2023-09-29","studios":[{"id":11,"name":"Madhouse"}],"genres":[{"id":2,"name":"Adventure"},{"id":8,"name":"Drama"}],"average_episode_duration":1470}""");
        var node = await CreateClient(stub).GetCompareAnimeAsync(52991);

        var request = stub.Request!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v2/anime/52991", request.RequestUri!.AbsolutePath);
        var fields = Query(request.RequestUri, "fields")!;

        // The season listing's fields and exactly the two the stats read, each asked once.
        var asked = fields.Split(',');
        Assert.Equal(asked.Length, asked.Distinct().Count());
        Assert.Equal(
            seasonFields.Split(',').Append("genres").Append("average_episode_duration").Order(),
            asked.Order());
        foreach (var fullDetailOnly in new[] { "synopsis", "background", "related_anime", "pictures", "source" })
            Assert.DoesNotContain(fullDetailOnly, fields);
        Assert.True(request.Options.TryGetValue(MalRequestOptions.AuthModeKey, out var mode));
        Assert.Equal(MalAuthMode.ClientId, mode);

        Assert.NotNull(node);
        Assert.Equal(52991, node.Id);
        Assert.Equal("Frieren: Beyond Journey's End", node.AlternativeTitles?.En);
        Assert.Equal(9.3, node.Mean);
        Assert.Equal(28, node.NumEpisodes);
        Assert.Equal("pg_13", node.Rating);
        Assert.Equal("2023-09-29", node.StartDate);
        Assert.Equal(["Madhouse"], node.Studios!.Select(studio => studio.Name));
        Assert.Equal(["Adventure", "Drama"], node.Genres!.Select(genre => genre.Name));
        Assert.Equal(1470, node.AverageEpisodeDuration);
    }

    [Fact]
    public async Task CompareAnimeIsNullWhenMyAnimeListHasNoSuchAnime()
    {
        var stub = new RecordingHandler(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found"}""");

        Assert.Null(await CreateClient(stub).GetCompareAnimeAsync(99999999));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task CompareAnimeThrowsOnAnyOtherFailure(HttpStatusCode status)
    {
        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateClient(new RecordingHandler(status, "{}")).GetCompareAnimeAsync(52991));

        Assert.Equal(status, thrown.StatusCode);
    }

    // --- GetAnimeStudiosAsync (a studio's MyAnimeList link, add-studio-pages design.md D11) ---

    [Fact]
    public async Task AnimeStudiosAsksForTheStudiosAloneWithTheClientId()
    {
        var stub = new RecordingHandler(HttpStatusCode.OK,
            """{"id":40748,"title":"Jujutsu Kaisen","studios":[{"id":569,"name":"MAPPA"},{"id":200,"name":"Tezuka Productions"}]}""");

        var node = await CreateClient(stub).GetAnimeStudiosAsync(40748);

        var request = stub.Request!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v2/anime/40748", request.RequestUri!.AbsolutePath);
        Assert.Equal("studios", Query(request.RequestUri, "fields"));
        Assert.True(request.Options.TryGetValue(MalRequestOptions.AuthModeKey, out var mode));
        Assert.Equal(MalAuthMode.ClientId, mode);

        Assert.NotNull(node);
        Assert.Equal([(569, "MAPPA"), (200, "Tezuka Productions")], node.Studios!.Select(studio => (studio.Id, studio.Name)));
    }

    [Fact]
    public async Task AnimeStudiosIsNullWhenMyAnimeListHasNoSuchAnime()
    {
        var stub = new RecordingHandler(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found"}""");

        Assert.Null(await CreateClient(stub).GetAnimeStudiosAsync(99999999));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AnimeStudiosThrowsOnAnyOtherFailure(HttpStatusCode status)
    {
        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateClient(new RecordingHandler(status, "{}")).GetAnimeStudiosAsync(40748));

        Assert.Equal(status, thrown.StatusCode);
    }

    // --- UpdateMyListStatusAsync ---

    [Fact]
    public async Task UpdateMyListStatusSendsExactFormFieldsAndDeserializesTheResponse()
    {
        var stub = new RecordingHandler(HttpStatusCode.OK,
            """{"status":"watching","score":8,"num_episodes_watched":3,"is_rewatching":false,"num_times_rewatched":1,"updated_at":"2026-09-14T00:00:00+00:00"}""");
        var client = CreateClient(stub);
        var update = new MalListStatusUpdate
        {
            Status = "watching",
            NumWatchedEpisodes = 3,
            Score = 8,
            NumTimesRewatched = 1,
            StartDate = new DateOnly(2026, 1, 1),
            FinishDate = new DateOnly(2026, 2, 1),
        };

        var result = await client.UpdateMyListStatusAsync(42, update);

        Assert.Equal(HttpMethod.Patch, stub.Request!.Method);
        Assert.Equal("/v2/anime/42/my_list_status", stub.Request.RequestUri!.AbsolutePath);

        var form = QueryHelpers.ParseQuery(stub.RequestBody);
        var expectedKeys = new[] { "status", "num_watched_episodes", "score", "num_times_rewatched", "start_date", "finish_date" };
        Assert.Equal(expectedKeys.OrderBy(k => k), form.Keys.OrderBy(k => k));

        Assert.Equal("watching", result.Status);
        Assert.Equal(8, result.Score);
        Assert.Equal(3, result.NumEpisodesWatched);
    }

    private sealed class OffsetScriptedHandler(Dictionary<int, (HttpStatusCode Status, string Json)> responses) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);

            var offsetText = Query(uri, "offset") ?? "0";
            var offset = int.Parse(offsetText, CultureInfo.InvariantCulture);
            if (!responses.TryGetValue(offset, out var response))
                throw new InvalidOperationException($"No scripted response for offset {offset}.");

            return Task.FromResult(new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Json, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class RecordingHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string RequestBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
