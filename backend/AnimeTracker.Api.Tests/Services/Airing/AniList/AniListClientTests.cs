using System.Net;
using System.Text;
using System.Text.Json;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Setup;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Airing.AniList;

// episode-airing-data spec, "AniList request pacing", and first-run-setup,
// "Throttling is shown with its resume time"; design D11 and D12. The client's
// pacer and health share one manual clock, and a wait moves it forward by
// exactly that much, so nothing here sleeps.
public class AniListClientTests
{
    private const string MediaBody =
        """{"data":{"Page":{"media":[{"id":5,"idMal":1,"status":"FINISHED","episodes":12,"nextAiringEpisode":null,"relations":{"edges":[]}}]}}}""";

    private sealed class FakeAniListHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
        public int Requests { get; private set; }

        public void Enqueue(Func<HttpRequestMessage, HttpResponseMessage> respond) => _responses.Enqueue(respond);

        public void Enqueue(HttpStatusCode status, string body = "{}", params (string Name, string Value)[] headers) =>
            Enqueue(_ => Response(status, body, headers));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (_responses.Count == 0)
                throw new InvalidOperationException("No more stubbed responses.");
            return Task.FromResult(_responses.Dequeue()(request));
        }
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
            response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    private sealed class Harness
    {
        public DateTimeOffset Now { get; set; } = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);
        public List<TimeSpan> Waits { get; } = [];
        // What the health reported as each wait began, before the clock moved.
        public List<DateTimeOffset?> ThrottleSeenAtWait { get; } = [];
        public FakeAniListHandler Handler { get; } = new();
        public AniListRequestPacer Pacer { get; }
        public AniListServiceHealth Health { get; }
        public AniListClient Client { get; }

        public Harness(ILogger<AniListClient>? logger = null)
        {
            Health = new AniListServiceHealth(() => Now);
            Pacer = new AniListRequestPacer(() => Now, (wait, _) =>
            {
                Waits.Add(wait);
                ThrottleSeenAtWait.Add(Health.ThrottledUntil);
                Now += wait;
                return Task.CompletedTask;
            });
            Client = new AniListClient(
                new HttpClient(Handler) { BaseAddress = new Uri("https://graphql.anilist.co/") },
                Pacer, Health, logger ?? NullLogger<AniListClient>.Instance);
        }

        public Task<AniListMediaLookup?> LookupAsync(CancellationToken ct = default) => Client.LookupByMalIdAsync(1, ct: ct);

        public string ResetHeaderIn(TimeSpan span) => (Now + span).ToUnixTimeSeconds().ToString();
    }

    [Fact]
    public async Task TheRateLimitHeadersOfEveryResponseFeedThePacer()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody, ("X-RateLimit-Limit", "90"), ("X-RateLimit-Remaining", "89"));

        var lookup = await h.LookupAsync();

        Assert.Equal(5, lookup!.AniListId);
        Assert.Equal(TimeSpan.FromSeconds(60.0 / 90), h.Pacer.Interval);
    }

    [Fact]
    public async Task ARemainingCountOfZeroWithAResetHoldsTheNextRequestUntilThen()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody,
            ("X-RateLimit-Limit", "30"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", h.ResetHeaderIn(TimeSpan.FromSeconds(20))));
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        await h.LookupAsync();
        await h.LookupAsync();

        Assert.Equal([TimeSpan.FromSeconds(20)], h.Waits);
    }

    [Fact]
    public async Task ARemainingCountOfZeroWithNoResetHoldsTheNextRequestAMinute()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody, ("X-RateLimit-Limit", "30"), ("X-RateLimit-Remaining", "0"));
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        await h.LookupAsync();
        await h.LookupAsync();

        Assert.Equal([TimeSpan.FromMinutes(1)], h.Waits);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-3")]
    [InlineData("99999999999999999999")]
    public async Task HeadersThatAreNotNumbersAreIgnored(string junk)
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody,
            ("X-RateLimit-Limit", junk), ("X-RateLimit-Remaining", junk), ("X-RateLimit-Reset", junk));

        await h.LookupAsync();

        Assert.Equal(TimeSpan.FromSeconds(2), h.Pacer.Interval);
        Assert.Empty(h.Waits);
    }

    [Fact]
    public async Task A429WaitsAsLongAsRetryAfterAsksThenRetries()
    {
        var h = new Harness();
        var expectedResume = h.Now + TimeSpan.FromSeconds(30);
        h.Handler.Enqueue(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "30"));
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        var lookup = await h.LookupAsync();

        Assert.Equal(5, lookup!.AniListId);
        Assert.Equal(2, h.Handler.Requests);
        Assert.Equal([TimeSpan.FromSeconds(30)], h.Waits);
        // Published while the wait began, not only afterwards.
        Assert.Equal([expectedResume], h.ThrottleSeenAtWait);
    }

    [Fact]
    public async Task TheThrottleIsClearedByTheNextAnswerThatIsNotOne()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "30"));
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        await h.LookupAsync();

        Assert.Null(h.Health.ThrottledUntil);
        Assert.False(h.Health.IsDown);
        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task A429WithNoRetryAfterWaitsAFullMinute()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.TooManyRequests);
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        await h.LookupAsync();

        Assert.Equal([TimeSpan.FromMinutes(1)], h.Waits);
    }

    [Fact]
    public async Task A429IsRetriedTwiceThenGivenUpOnAsOneFailure()
    {
        var h = new Harness();
        for (var i = 0; i < 3; i++)
            h.Handler.Enqueue(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "10"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal(3, h.Handler.Requests);
        Assert.Equal(1, h.Health.ConsecutiveFailures);
        Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)], h.Waits);
        // AniList is still limiting: the wait stays reported, and the next request honours it.
        Assert.NotNull(h.Health.ThrottledUntil);
    }

    [Fact]
    public async Task AnAnswerWithErrorsAndNoDataIsAFailureNotAnEmptyAnswer()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, """{"errors":[{"message":"Internal server error"}],"data":null}""");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.Contains("Internal server error", ex.Message);
        Assert.Equal(1, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task ErrorsWithNoDataKeyAtAllAreAlsoAFailure()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, """{"errors":[{"status":500}]}""");

        await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.Equal(1, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task AnAnswerWithDataIsNotAFailureEvenIfItAlsoReportsErrors()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK,
            """{"errors":[{"message":"one field failed"}],"data":{"Page":{"media":[{"id":5,"idMal":1,"status":"FINISHED","episodes":12,"relations":{"edges":[]}}]}}}""");

        var lookup = await h.LookupAsync();

        Assert.Equal(5, lookup!.AniListId);
        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task ABodyWithNoDataAndNoErrorsIsStillNoData()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, "{}");

        Assert.Null(await h.LookupAsync());
        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task A404IsNoDataAndCountsAsAnAnswer()
    {
        var h = new Harness();
        h.Health.RecordTemporaryFailure();
        h.Health.RecordTemporaryFailure();
        h.Handler.Enqueue(HttpStatusCode.NotFound, """{"errors":[{"message":"Not Found."}],"data":{"Media":null}}""");

        Assert.Null(await h.LookupAsync());

        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task AServerErrorFailsTheCallAndCountsAgainstTheService()
    {
        var h = new Harness();
        for (var i = 0; i < 3; i++)
            h.Handler.Enqueue(HttpStatusCode.BadGateway);

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.True(h.Health.IsDown);
    }

    [Fact]
    public async Task ARefusedQueryFailsTheCallButIsNoStrikeAgainstTheService()
    {
        // A 400 (a bad query, or "page depth exceeds the maximum") is AniList
        // answering: it would fail the same way on every retry, so it must not
        // pause the queue as an outage does.
        var h = new Harness();
        h.Health.RecordTemporaryFailure();
        h.Handler.Enqueue(HttpStatusCode.BadRequest, """{"errors":[{"message":"Page depth exceeds maximum"}],"data":{"Page":null}}""");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task ANetworkErrorCountsAgainstTheService()
    {
        var h = new Harness();
        h.Handler.Enqueue(_ => throw new HttpRequestException("connection refused"));

        await Assert.ThrowsAsync<HttpRequestException>(() => h.LookupAsync());

        Assert.Equal(1, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task ATimeoutCountsAgainstTheService()
    {
        // HttpClient reports its own timeout as a cancellation while the
        // caller's token is still live.
        var h = new Harness();
        h.Handler.Enqueue(_ => throw new TaskCanceledException("timed out"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.LookupAsync());

        Assert.Equal(1, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task TheCallersOwnCancellationIsNoFailureOfTheService()
    {
        var h = new Harness();
        using var cts = new CancellationTokenSource();
        h.Handler.Enqueue(_ =>
        {
            cts.Cancel();
            throw new TaskCanceledException("cancelled");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.LookupAsync(cts.Token));

        Assert.Equal(0, h.Health.ConsecutiveFailures);
    }

    [Fact]
    public async Task AGoodAnswerAfterFailuresTakesTheServiceBackUp()
    {
        var h = new Harness();
        for (var i = 0; i < 3; i++)
            h.Health.RecordTemporaryFailure();
        Assert.True(h.Health.IsDown);
        h.Handler.Enqueue(HttpStatusCode.OK, MediaBody);

        await h.LookupAsync();

        Assert.False(h.Health.IsDown);
    }

    // --- The batched reads (add-first-run-setup design D10) ---

    private static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().Result;

    private static string MediaPage(params string[] media) =>
        "{\"data\":{\"Page\":{\"media\":[" + string.Join(",", media) + "]}}}";

    private static string MediaJson(int id, int? idMal, string status = "FINISHED", int episodes = 12, string next = "null", string relations = "[]") =>
        "{\"id\":" + id + ",\"idMal\":" + (idMal is null ? "null" : idMal.ToString()) + ",\"status\":\"" + status + "\",\"episodes\":" + episodes
        + ",\"nextAiringEpisode\":" + next + ",\"relations\":{\"edges\":" + relations + "}}";

    [Fact]
    public async Task ALookupBatchSendsItsIdsAtPerPage50AndKeysTheAnswerByMalId()
    {
        var h = new Harness();
        string? sent = null;
        h.Handler.Enqueue(request =>
        {
            sent = Body(request);
            return Response(HttpStatusCode.OK, MediaPage(
                MediaJson(500, 10, "RELEASING", 0, """{"episode":3,"airingAt":1800000000}""", """[{"relationType":"SEQUEL","node":{"idMal":11}}]"""),
                MediaJson(501, 12)));
        });

        var found = await h.Client.LookupBatchByMalIdsAsync([10, 11, 12]);

        Assert.Contains("\"perPage\":50", sent);
        Assert.Contains("\"idMalIn\":[10,11,12]", sent);
        Assert.Equal([10, 12], found.Keys.Order()); // MAL id 11 has no media: simply absent
        var airing = found[10];
        Assert.Equal(500, airing.AniListId);
        Assert.Equal("RELEASING", airing.Status);
        Assert.Null(airing.Episodes); // 0 is read as unknown, as the single lookup does
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000), airing.NextAiringEpisodeAtUtc);
        Assert.Equal(new AniListRelationEdge("SEQUEL", 11), Assert.Single(airing.Relations));
        Assert.Equal(12, found[12].Episodes);
        Assert.Equal(1, h.Handler.Requests); // one request, and no hasNextPage loop
    }

    [Fact]
    public async Task WhereAniListHoldsTwoMediaForOneMalIdTheLowestAniListIdIsKept()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaPage(MediaJson(700, 10), MediaJson(600, 10)));

        var found = await h.Client.LookupBatchByMalIdsAsync([10]);

        Assert.Equal(600, found[10].AniListId);
    }

    [Fact]
    public async Task ALookupBatchOfMoreThan25IdsIsRefusedBeforeAnyRequest()
    {
        var h = new Harness();

        await Assert.ThrowsAsync<ArgumentException>(() => h.Client.LookupBatchByMalIdsAsync(Enumerable.Range(1, 26).ToList()));

        Assert.Equal(0, h.Handler.Requests);
    }

    [Fact]
    public async Task AnEmptyBatchMakesNoRequest()
    {
        var h = new Harness();

        Assert.Empty(await h.Client.LookupBatchByMalIdsAsync([]));
        Assert.Empty(await h.Client.GetMediaBatchAsync([]));
        Assert.Empty(await h.Client.GetAiringSchedulesAsync([], (_, _) => Task.CompletedTask));

        Assert.Equal(0, h.Handler.Requests);
    }

    [Fact]
    public async Task AMediaBatchKeysTheAnswerByAniListIdAndOmitsAnIdAniListNoLongerHas()
    {
        var h = new Harness();
        string? sent = null;
        h.Handler.Enqueue(request =>
        {
            sent = Body(request);
            return Response(HttpStatusCode.OK, MediaPage(MediaJson(500, 10, "RELEASING", 24, """{"episode":9,"airingAt":1800000000}""")));
        });

        var found = await h.Client.GetMediaBatchAsync([500, 501]);

        Assert.Contains("\"idIn\":[500,501]", sent);
        var state = Assert.Single(found).Value;
        Assert.Equal(new AniListMediaState(500, "RELEASING", DateTimeOffset.FromUnixTimeSeconds(1800000000), 24), state);
    }

    [Fact]
    public async Task AMediaBatchOfMoreThan50IdsIsRefused()
    {
        var h = new Harness();

        await Assert.ThrowsAsync<ArgumentException>(() => h.Client.GetMediaBatchAsync(Enumerable.Range(1, 51).ToList()));
    }

    private static string ScheduleRows(params (int MediaId, int Episode)[] rows) =>
        string.Join(",", rows.Select(r =>
            "{\"mediaId\":" + r.MediaId + ",\"episode\":" + r.Episode + ",\"airingAt\":" + (1700000000 + r.Episode * 604800L) + "}"));

    private static string SchedulePage(bool hasNextPage, string rows) =>
        "{\"data\":{\"Page\":{\"pageInfo\":{\"hasNextPage\":" + (hasNextPage ? "true" : "false") + "},\"airingSchedules\":[" + rows + "]}}}";

    [Fact]
    public async Task AScheduleReadHandsOverEachAnimeAsSoonAsItsBlockEnds()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(true, ScheduleRows((1, 1), (1, 2), (2, 1))));
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(false, ScheduleRows((2, 2), (3, 1))));
        var handedOver = new List<(int AniListId, int Rows, int RequestsSoFar)>();

        var incomplete = await h.Client.GetAiringSchedulesAsync([1, 2, 3], (id, rows) =>
        {
            handedOver.Add((id, rows.Count, h.Handler.Requests));
            return Task.CompletedTask;
        });

        Assert.Empty(incomplete);
        // Anime 1 is complete on page 1, the moment anime 2's first row shows it is over; 2 needs page 2.
        Assert.Equal([(1, 2, 1), (2, 2, 2), (3, 1, 2)], handedOver);
    }

    [Fact]
    public async Task AnAnimeWithNoRowsIsHandedOverEmptyWhenTheReadEnds()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(false, ScheduleRows((2, 1))));
        var handedOver = new List<(int AniListId, int Rows)>();

        await h.Client.GetAiringSchedulesAsync([1, 2], (id, rows) =>
        {
            handedOver.Add((id, rows.Count));
            return Task.CompletedTask;
        });

        Assert.Equal([(2, 1), (1, 0)], handedOver);
    }

    [Fact]
    public async Task ARowsAreOrderedByAirInstantWhateverOrderTheyArrivedIn()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(false, ScheduleRows((1, 3), (1, 1), (1, 2))));
        IReadOnlyList<AniListEpisode>? rows = null;

        await h.Client.GetAiringSchedulesAsync([1], (_, r) =>
        {
            rows = r;
            return Task.CompletedTask;
        });

        Assert.Equal([1, 2, 3], rows!.Select(r => r.Episode));
    }

    [Fact]
    public async Task AScheduleReadStopsAfterPage100AndReturnsWhatWasNotHandedOver()
    {
        var h = new Harness();
        // Anime 1 fills all 100 pages and is still going, and anime 2 is never reached.
        for (var page = 1; page <= 100; page++)
            h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(true, ScheduleRows((1, page))));
        var handedOver = new List<int>();

        var incomplete = await h.Client.GetAiringSchedulesAsync([1, 2], (id, _) =>
        {
            handedOver.Add(id);
            return Task.CompletedTask;
        });

        Assert.Equal(100, h.Handler.Requests); // page 101 would be an HTTP 400, so it is never asked for
        Assert.Empty(handedOver);
        Assert.Equal([1, 2], incomplete.Order());
    }

    [Fact]
    public async Task AnAnimeCompleteBeforeTheCapIsHandedOverAndTheCutOffOneIsReturned()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(true, ScheduleRows((1, 1), (2, 1))));
        for (var page = 2; page <= 100; page++)
            h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(true, ScheduleRows((2, page))));
        var handedOver = new List<int>();

        var incomplete = await h.Client.GetAiringSchedulesAsync([1, 2, 3], (id, _) =>
        {
            handedOver.Add(id);
            return Task.CompletedTask;
        });

        Assert.Equal([1], handedOver);
        Assert.Equal([2, 3], incomplete.Order());
    }

    [Fact]
    public async Task ARefusedPageIsNeverReadAsNoData()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(true, ScheduleRows((1, 1))));
        h.Handler.Enqueue(HttpStatusCode.BadRequest, """{"errors":[{"message":"Page depth exceeds maximum"}],"data":{"Page":null}}""");
        var handedOver = new List<int>();

        await Assert.ThrowsAsync<HttpRequestException>(() => h.Client.GetAiringSchedulesAsync([1], (id, _) =>
        {
            handedOver.Add(id);
            return Task.CompletedTask;
        }));

        Assert.Empty(handedOver); // anime 1's rows were cut off; saving them would replace a whole set with a part
    }

    [Fact]
    public async Task ABlockThatComesBackAfterItsAnimeWasHandedOverIsIgnored()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(false, ScheduleRows((1, 1), (2, 1), (1, 2))));
        var handedOver = new List<(int Id, int Rows)>();

        await h.Client.GetAiringSchedulesAsync([1, 2], (id, rows) =>
        {
            handedOver.Add((id, rows.Count));
            return Task.CompletedTask;
        });

        Assert.Equal([(1, 1), (2, 1)], handedOver);
    }

    [Fact]
    public async Task ARowForAnAnimeThatWasNotAskedForIsIgnored()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, SchedulePage(false, ScheduleRows((1, 1), (9, 1))));
        var handedOver = new List<int>();

        await h.Client.GetAiringSchedulesAsync([1], (id, _) =>
        {
            handedOver.Add(id);
            return Task.CompletedTask;
        });

        Assert.Equal([1], handedOver);
    }

    // --- An anime AniList splits (design D2 and D8, and relation-confidence's
    // "A split anime's AniList relations are those of all its parts") ---

    private static string Edge(string type, int id, int? idMal) =>
        "{\"relationType\":\"" + type + "\",\"node\":{\"id\":" + id + ",\"idMal\":" + (idMal is null ? "null" : idMal.ToString()) + "}}";

    private static string Edges(params string[] edges) => "[" + string.Join(",", edges) + "]";

    private static string Next(long airingAt) => "{\"episode\":2,\"airingAt\":" + airingAt + "}";

    private static string WithStudios(string media, params (int Id, string Name)[] studios) =>
        media[..^1] + ",\"studios\":{\"edges\":["
        + string.Join(",", studios.Select(s => "{\"node\":{\"id\":" + s.Id + ",\"name\":\"" + s.Name + "\"}}")) + "]}}";

    // Steel Ball Run's entries for MAL id 61469 as AniList held them on 28 December
    // 2026. Its 4th–6th STAGE, 220622, has no MAL id yet, so it isn't answered.
    private static string[] SteelBallRun() =>
    [
        MediaJson(190327, 61469, episodes: 1, relations: Edges(Edge("SEQUEL", 210482, 61469), Edge("ADAPTATION", 30001, 1706))),
        MediaJson(210482, 61469, episodes: 11, relations: Edges(Edge("PREQUEL", 190327, 61469), Edge("SEQUEL", 220622, null))),
    ];

    [Fact]
    public async Task SteelBallRunsAnswerComesBackAsTwoParts()
    {
        var logger = new CapturingLogger<AniListClient>();
        var h = new Harness(logger);
        h.Handler.Enqueue(HttpStatusCode.OK, MediaPage(SteelBallRun()));

        var found = Assert.Single(await h.Client.LookupBatchByMalIdsAsync([61469])).Value;

        Assert.Equal([new AniListPart(190327, 1), new AniListPart(210482, 11)], found.Parts);
        Assert.Equal(190327, found.AniListId); // the AniList link leads to the first part
        Assert.Null(found.Episodes); // neither part's total is the show's
        // The parts' links to each other are left out; the sequel without a MAL id is
        // reported as such, and nothing is stored for it.
        Assert.Equal([new AniListRelationEdge("ADAPTATION", 1706), new AniListRelationEdge("SEQUEL", null)], found.Relations);
        Assert.Empty(logger.Lines);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ASingleLookupMakesOneRequestAndGivesWhatABatchGives(int entries)
    {
        var answer = MediaPage(SteelBallRun().Take(entries).ToArray());
        var single = new Harness();
        var batched = new Harness();
        string? singleSent = null, batchedSent = null;
        single.Handler.Enqueue(request =>
        {
            singleSent = Body(request);
            return Response(HttpStatusCode.OK, answer);
        });
        batched.Handler.Enqueue(request =>
        {
            batchedSent = Body(request);
            return Response(HttpStatusCode.OK, answer);
        });

        var one = await single.Client.LookupByMalIdAsync(61469, withStudios: true);
        var many = await batched.Client.LookupBatchByMalIdsAsync([61469], withStudios: true);

        Assert.Equal(1, single.Handler.Requests);
        Assert.Equal(batchedSent, singleSent);
        if (entries == 0)
        {
            Assert.Null(one);
            Assert.Empty(many);
        }
        else
        {
            Assert.Equal(entries, one!.Parts.Count);
            Assert.Equivalent(many[61469], one, strict: true);
        }
    }

    [Theory]
    [InlineData(null)] // the first part has finished
    [InlineData(1900000000L)] // the first part's next episode is later than the second's
    public async Task ASplitShowTakesTheRelationsStudiosAndNextEpisodeOfAllItsParts(long? firstNext)
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaPage(
            WithStudios(
                MediaJson(10, 100, "FINISHED", 12, firstNext is { } at ? Next(at) : "null",
                    Edges(Edge("SEQUEL", 20, 100), Edge("SIDE_STORY", 31, 200), Edge("OTHER", 32, 300))),
                (569, "MAPPA")),
            WithStudios(
                MediaJson(20, 100, "RELEASING", 12, Next(1800000000),
                    Edges(Edge("PREQUEL", 10, 100), Edge("SIDE_STORY", 33, 200), Edge("SEQUEL", 40, 400))),
                (569, "MAPPA"), (1, "David Production"))));

        var found = (await h.Client.LookupBatchByMalIdsAsync([100], withStudios: true))[100];

        // Both parts link a side story with MAL id 200: one row is stored for it.
        Assert.Equal(
            [new AniListRelationEdge("SIDE_STORY", 200), new AniListRelationEdge("OTHER", 300), new AniListRelationEdge("SEQUEL", 400)],
            found.Relations);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000), found.NextAiringEpisodeAtUtc);
        Assert.Equal([new AniListStudio(569, "MAPPA"), new AniListStudio(1, "David Production")], found.Studios);
        Assert.Equal("RELEASING", found.Status);
    }

    [Fact]
    public async Task TheAniListIdIsTheFirstPartsAlsoWhereItIsNotTheLowest()
    {
        var h = new Harness();
        h.Handler.Enqueue(HttpStatusCode.OK, MediaPage(
            MediaJson(10, 100, episodes: 11, relations: Edges(Edge("PREQUEL", 30, 100))),
            MediaJson(30, 100, episodes: 1, relations: Edges(Edge("SEQUEL", 10, 100)))));

        var found = (await h.Client.LookupBatchByMalIdsAsync([100]))[100];

        Assert.Equal(30, found.AniListId);
        Assert.Equal([new AniListPart(30, 1), new AniListPart(10, 11)], found.Parts);
    }

    [Fact]
    public async Task AnEntryThatIsNotLinkedIsLeftOutWithAWarning()
    {
        var logger = new CapturingLogger<AniListClient>();
        var h = new Harness(logger);
        h.Handler.Enqueue(HttpStatusCode.OK, MediaPage(MediaJson(700, 10), MediaJson(600, 10)));

        var found = (await h.Client.LookupBatchByMalIdsAsync([10]))[10];

        Assert.Equal([new AniListPart(600, 12)], found.Parts);
        Assert.Equal(12, found.Episodes);
        var warning = Assert.Single(logger.Lines);
        Assert.StartsWith("Warning:", warning);
        Assert.Contains("keeping AniList id 600, ignoring 700", warning);
    }

    [Fact]
    public async Task TheQueriesAskForWhatJoiningNeeds()
    {
        var h = new Harness();
        var sent = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            h.Handler.Enqueue(request =>
            {
                sent.Add(Body(request));
                return Response(HttpStatusCode.OK, MediaPage());
            });
        }

        await h.Client.LookupBatchByMalIdsAsync([10]);
        await h.Client.LookupBatchByMalIdsAsync([10], withStudios: true);
        await h.Client.GetRelationsBatchAsync([10]);

        // Without a related entry's id nothing is linked, and without the episode
        // totals joining stops at the first part.
        Assert.All(sent, body =>
        {
            Assert.Contains("node { id idMal }", body);
            Assert.Contains(" episodes ", body);
        });
    }

    // Answers as AniList pages: no more media than the page asked for holds.
    private static Func<HttpRequestMessage, HttpResponseMessage> Paged(IReadOnlyList<string> media) => request =>
    {
        using var body = JsonDocument.Parse(Body(request));
        var perPage = body.RootElement.GetProperty("variables").GetProperty("perPage").GetInt32();
        return Response(HttpStatusCode.OK, MediaPage(media.Take(perPage).ToArray()));
    };

    [Fact]
    public async Task ARelationsBatchAnswersForEveryIdAlsoWhereOneHasTwoEntries()
    {
        var ids = Enumerable.Range(1, 25).ToList();
        // MAL id 1 has two entries, and the first part's AniList id is the higher one.
        var media = new List<string>
        {
            MediaJson(2000, 1, episodes: 11, relations: Edges(Edge("PREQUEL", 3000, 1))),
            MediaJson(3000, 1, episodes: 1, relations: Edges(Edge("SEQUEL", 2000, 1))),
        };
        media.AddRange(ids.Skip(1).Select(id => MediaJson(100 + id, id)));
        var h = new Harness();
        h.Handler.Enqueue(Paged(media));

        var found = await h.Client.GetRelationsBatchAsync(ids);

        Assert.Equal(ids, found.Keys.Order());
        Assert.Equal(3000, found[1].AniListId);
        Assert.Empty(found[1].Relations);
    }
}
