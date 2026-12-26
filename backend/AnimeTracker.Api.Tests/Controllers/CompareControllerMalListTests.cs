using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Tests.Services.Compare;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static AnimeTracker.Api.Tests.Services.Mal.MalPublicListTestKit;

namespace AnimeTracker.Api.Tests.Controllers;

// compare-with-a-mal-user task 3.1: POST api/compare/mal-list, the whole way through inside this
// process. HTTP to the controller on Kestrel, the real service and store over an in-memory database,
// and MyAnimeList's client as the app registers it, over a stand-in for MyAnimeList. Every request
// here also captures every line logged, from Trace up, and fails if one holds the name (design.md D6).
public class CompareControllerMalListTests
{
    private const string Name = "Kaori";
    private const string CouldNotBeReached = "MyAnimeList couldn't be reached. Try again in a moment.";
    private const string CouldNotBeRead = "Kaori's list couldn't be read.";

    // ---- The list ----

    [Fact]
    public async Task AListIsAnsweredInTheShapeThePageReadsAFileInto()
    {
        var page = Page(
            Entry(1, """ "status":"completed","score":10,"num_episodes_watched":26,"is_rewatching":false,"num_times_rewatched":2 """, "Cowboy Bebop"),
            Entry(52991, """ "status":"watching","score":9,"num_episodes_watched":7,"is_rewatching":false,"num_times_rewatched":0 """,
                "Sousou no Frieren", "Frieren: Beyond Journey's End"),
            Entry(30, """ "status":"on_hold","score":0,"num_episodes_watched":4,"is_rewatching":false,"num_times_rewatched":0 """, "Evangelion", english: ""),
            Entry(31, """ "status":"dropped","score":1,"num_episodes_watched":3,"is_rewatching":false,"num_times_rewatched":0 """, "Dropped", english: " "),
            Entry(32, """ "status":"plan_to_watch","score":0 """, "Counts left out"),
            Entry(33, """ "status":"completed","score":8,"num_episodes_watched":5,"is_rewatching":true,"num_times_rewatched":1 """, "A rewatch"),
            Entry(34, """ "status":"watching","score":8,"num_episodes_watched":-1,"is_rewatching":null,"num_times_rewatched":-2 """, "Counts below 0"),
            // The list changed between two pages, and this one came again.
            Entry(1, """ "status":"dropped","score":2,"num_episodes_watched":1,"is_rewatching":false,"num_times_rewatched":0 """, "Cowboy Bebop"));

        var answer = await AskAsync(new StandIn(_ => Answer(HttpStatusCode.OK, page)));

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal("no", answer.AccelBuffering);
        Assert.Equal(
            """{"entries":[""" +
            """{"animeId":1,"title":"Cowboy Bebop","englishTitle":null,"status":"Completed","score":10,"episodesWatched":26,"rewatchCount":2},""" +
            """{"animeId":52991,"title":"Sousou no Frieren","englishTitle":"Frieren: Beyond Journey's End","status":"Watching","score":9,"episodesWatched":7,"rewatchCount":0},""" +
            """{"animeId":30,"title":"Evangelion","englishTitle":null,"status":"OnHold","score":null,"episodesWatched":4,"rewatchCount":0},""" +
            """{"animeId":31,"title":"Dropped","englishTitle":null,"status":"Dropped","score":1,"episodesWatched":3,"rewatchCount":0},""" +
            """{"animeId":32,"title":"Counts left out","englishTitle":null,"status":"PlanToWatch","score":null,"episodesWatched":0,"rewatchCount":0},""" +
            """{"animeId":33,"title":"A rewatch","englishTitle":null,"status":"Rewatching","score":8,"episodesWatched":5,"rewatchCount":1},""" +
            """{"animeId":34,"title":"Counts below 0","englishTitle":null,"status":"Watching","score":8,"episodesWatched":0,"rewatchCount":0}""" +
            "]}",
            answer.Body.Replace("\\u0027", "'"));
        Assert.Empty(answer.Reported);
    }

    [Fact]
    public async Task AnEmptyListIsAnsweredAsOne()
    {
        var db = NewDb();

        var answer = await AskAsync(new StandIn(_ => Answer(HttpStatusCode.OK, Page())), db: db);

        Assert.Equal((HttpStatusCode.OK, """{"entries":[]}"""), (answer.Status, answer.Body));
        Assert.All(CompareTestKit.Tables(db), table => Assert.Empty(table.Value));
    }

    [Fact]
    public async Task ALongListIsAnsweredWholeAndItsAnimeAreStoredInOneSave()
    {
        string[] pages =
        [
            Page(Range(1, 1000), next: "https://api.myanimelist.net/v2/users/Kaori/animelist?offset=1000&limit=1000"),
            Page(Range(1001, 1000), next: "https://api.myanimelist.net/v2/users/Kaori/animelist?offset=2000&limit=1000"),
            Page(Range(2001, 300)),
        ];
        var db = NewDb();
        var watch = new CompareTestKit.SaveWatch();

        var answer = await AskAsync(new StandIn(i => Answer(HttpStatusCode.OK, pages[i])), db: db, interceptor: watch);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        using var json = JsonDocument.Parse(answer.Body);
        Assert.Equal(Enumerable.Range(1, 2300), json.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("animeId").GetInt32()));
        Assert.Equal(1, watch.Saves);
        Assert.Equal(2300, CompareTestKit.Tables(db)[nameof(AnimeMetadata)].Count);
    }

    // One entry the app can't read, among two that it can: no part of the list is used.
    [Theory]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"reading","score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"Completed","score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"","score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":null,"score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"score":0,"is_rewatching":true}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"watching","score":11}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"watching","score":-1}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"watching","score":7.5}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"},"list_status":{"status":"watching"}} """)]
    [InlineData(""" {"node":{"id":2,"title":"A2"}} """)]
    [InlineData(""" {"list_status":{"status":"watching","score":0}} """)]
    [InlineData(""" {"node":{"id":0,"title":"A2"},"list_status":{"status":"watching","score":0}} """)]
    [InlineData(""" {"node":{"id":2,"title":null},"list_status":{"status":"watching","score":0}} """)]
    [InlineData(" null ")]
    public async Task AnAnswerWithAnEntryTheAppCantReadIsRefusedWholeAndStoresNothing(string entry)
    {
        var db = NewDb();
        var page = Page(Range(1, 1).Append(entry).Concat(Range(3, 1)));

        var answer = await AskAsync(new StandIn(_ => Answer(HttpStatusCode.OK, page)), db: db);

        Assert.Equal((HttpStatusCode.BadGateway, CouldNotBeRead), (answer.Status, answer.Error));
        Assert.Null(answer.AccelBuffering);
        Assert.Single(answer.Reported);
        Assert.All(CompareTestKit.Tables(db), table => Assert.Empty(table.Value));
    }

    // ---- The name ----

    [Theory]
    [InlineData("Kaori", "Kaori")]
    [InlineData("a-b_9", "a-b_9")]
    [InlineData("  Kaori ", "Kaori")]
    [InlineData("\ta-b_9\n", "a-b_9")]
    [InlineData("\u00A0Kaori\u00A0", "Kaori")] // the space a copied name can bring along
    public async Task ANameIsAskedForWithoutTheSpacesAroundIt(string typed, string asked)
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.OK, Page()));

        var answer = await AskAsync(myAnimeList, new { userName = typed });

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal($"/v2/users/{asked}/animelist", Assert.Single(myAnimeList.Requests).RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ANameOf64LettersIsTakenAndQuotedInFull(string around)
    {
        var longest = string.Concat(Enumerable.Repeat("Kaoriko_", 8));
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.NotFound, NoSuchUserAnswer));

        var answer = await AskAsync(myAnimeList, new { userName = around + longest + around });

        Assert.Equal(64, longest.Length);
        Assert.Equal($"/v2/users/{longest}/animelist", Assert.Single(myAnimeList.Requests).RequestUri!.AbsolutePath);
        Assert.Equal((HttpStatusCode.NotFound, $"MyAnimeList has no user called {longest}."), (answer.Status, answer.Error));
    }

    [Theory]
    [InlineData("@me", "@me")]
    [InlineData("..", "..")]
    [InlineData("a b", "a b")]
    [InlineData(" kaori san ", "kaori san")]
    [InlineData("a/b", "a/b")]
    [InlineData("ä", "ä")]
    [InlineData("Kaori?limit=1", "Kaori?limit=1")]
    [InlineData("https://myanimelist.net/profile/Kaori", "https://myanimelist.net/profile/Kaori")]
    [InlineData("KaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKa", "KaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoKaorikoK…")] // 65 letters
    [InlineData("Kaori san Kaori san Kaori san Kaori san Kaori san Kaori san Kao!", "Kaori san Kaori san Kaori san Kaori san Kaori san Kaori san Kao!")] // 64, quoted in full
    public async Task WhatCantBeANameIsRefusedWithoutAskingMyAnimeList(string typed, string quoted)
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.OK, Page()));

        var answer = await AskAsync(myAnimeList, new { userName = typed });

        Assert.Equal((HttpStatusCode.BadRequest, $"\"{quoted}\" isn't a MyAnimeList user name."), (answer.Status, answer.Error));
        Assert.Empty(myAnimeList.Requests);
        Assert.Empty(answer.Reported);
    }

    [Theory]
    [InlineData("""{"userName":""}""")]
    [InlineData("""{"userName":"   "}""")]
    [InlineData("""{"userName":null}""")]
    [InlineData("{}")]
    public async Task NoNameAtAllIsRefusedWithoutAskingMyAnimeList(string body)
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.OK, Page()));

        var answer = await AskAsync(myAnimeList, JsonDocument.Parse(body).RootElement);

        Assert.Equal((HttpStatusCode.BadRequest, "userName is required."), (answer.Status, answer.Error));
        Assert.Empty(myAnimeList.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Kaori")]
    [InlineData("""{"userName":["Kaori"]}""")]
    [InlineData("""{"userName":"Kaori""")]
    public async Task ABodyThatIsNotARequestIsABadRequest(string body)
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.OK, Page()));

        var answer = await AskAsync(myAnimeList, new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Empty(myAnimeList.Requests);
    }

    // ---- What MyAnimeList can answer ----

    [Fact]
    public async Task NoSuchUserIsNotFound()
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.NotFound, NoSuchUserAnswer));

        var answer = await AskAsync(myAnimeList);

        Assert.Equal((HttpStatusCode.NotFound, "MyAnimeList has no user called Kaori."), (answer.Status, answer.Error));
        Assert.Null(answer.AccelBuffering);
        Assert.Empty(answer.Reported); // an answer, not a failure
        Assert.Single(myAnimeList.Requests);
    }

    [Fact]
    public async Task APrivateListIsForbiddenAsSoonAsMyAnimeListSaysSo()
    {
        var myAnimeList = new StandIn(_ => Answer(HttpStatusCode.Forbidden, PrivateAnswer));

        var answer = await AskAsync(myAnimeList);

        Assert.Equal(
            (HttpStatusCode.Forbidden, "Kaori's list is private. If they send you a list file, you can compare that instead."),
            (answer.Status, answer.Error));
        Assert.Null(answer.AccelBuffering);
        Assert.Empty(answer.Reported);
        Assert.Single(myAnimeList.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", CouldNotBeReached, 1)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html></html>", CouldNotBeReached, 1)]
    [InlineData(HttpStatusCode.TooManyRequests, "", CouldNotBeReached, 1)]
    [InlineData(HttpStatusCode.Forbidden, "<html></html>", CouldNotBeReached, 5)] // throttled through every retry
    [InlineData(HttpStatusCode.BadRequest, """{"error":"bad_request"}""", CouldNotBeRead, 1)]
    [InlineData(HttpStatusCode.Unauthorized, "", CouldNotBeRead, 1)]
    [InlineData(HttpStatusCode.OK, "<html></html>", CouldNotBeRead, 1)]
    [InlineData(HttpStatusCode.OK, "{}", CouldNotBeRead, 1)]
    public async Task AFailureIsABadGatewayThatSaysWhetherTryingAgainHelps(HttpStatusCode status, string body, string error, int requests)
    {
        var db = NewDb();
        var myAnimeList = new StandIn(_ => Answer(status, body));

        var answer = await AskAsync(myAnimeList, db: db);

        Assert.Equal((HttpStatusCode.BadGateway, error), (answer.Status, answer.Error));
        Assert.Null(answer.AccelBuffering);
        Assert.Equal(requests, myAnimeList.Requests.Count);
        Assert.Single(answer.Reported, line => line.Contains("reading a user's list from MyAnimeList failed"));
        Assert.All(CompareTestKit.Tables(db), table => Assert.Empty(table.Value));
    }

    [Fact]
    public async Task ARefusedConnectionIsABadGateway()
    {
        var answer = await AskAsync(new SocketsHttpHandler
        {
            ConnectCallback = (_, _) => throw new SocketException((int)SocketError.ConnectionRefused),
        });

        Assert.Equal((HttpStatusCode.BadGateway, CouldNotBeReached), (answer.Status, answer.Error));
        Assert.Single(answer.Reported);
    }

    // ---- The limit, and a request nobody waits for ----

    [Fact]
    public void TheReadGivesUpWellBeforeNginxWould() => Assert.Equal(TimeSpan.FromSeconds(50), CompareMalListService.ReadLimit);

    [Fact]
    public async Task AMyAnimeListThatNeverAnswersIsABadGatewayAtTheLimit()
    {
        var answer = await AskAsync(new NeverAnswers(), readLimit: TimeSpan.FromMilliseconds(200));

        Assert.Equal((HttpStatusCode.BadGateway, CouldNotBeReached), (answer.Status, answer.Error));
        Assert.Single(answer.Reported);
    }

    // The limit is for the whole read, so the wait for the next page's turn and the wait after a
    // throttle count too. Each would be an hour here.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLimitCoversEveryWait(bool throttled)
    {
        var anHour = TimeSpan.FromHours(1);
        var firstOfTwo = Page(Range(1, 1000), next: "https://api.myanimelist.net/v2/users/Kaori/animelist?offset=1000&limit=1000");
        var myAnimeList = new StandIn(_ => throttled ? Answer(HttpStatusCode.Forbidden) : Answer(HttpStatusCode.OK, firstOfTwo));
        var db = NewDb();

        var answer = await AskAsync(myAnimeList, db: db, readLimit: TimeSpan.FromMilliseconds(500),
            backoff: throttled ? anHour : null, pace: throttled ? null : anHour);

        Assert.Equal((HttpStatusCode.BadGateway, CouldNotBeReached), (answer.Status, answer.Error));
        Assert.Single(myAnimeList.Requests);
        Assert.All(CompareTestKit.Tables(db), table => Assert.Empty(table.Value)); // nothing of the page that did come
    }

    [Fact]
    public async Task ARequestThePageCancelledStopsTheReadAndIsNotReportedAsAFailure()
    {
        var myAnimeList = new NeverAnswers();
        await using var host = await Host.StartAsync(myAnimeList, NewDb());
        using var page = new CancellationTokenSource();

        var request = host.Client.PostAsJsonAsync("api/compare/mal-list", new { userName = Name }, page.Token);
        await myAnimeList.Asked;
        page.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        // The host stops once its requests have ended. This one would hold it for the whole 50 seconds.
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(host.Reported);
    }

    [Fact]
    public async Task ARequestCancelledWhileItsAnimeAreStoredIsNotReportedAsAFailureEither()
    {
        using var page = new CancellationTokenSource();
        var watch = new CompareTestKit.SaveWatch(_ =>
        {
            page.Cancel();
            throw new OperationCanceledException(page.Token);
        });
        await using var host = await Host.StartAsync(new StandIn(_ => Answer(HttpStatusCode.OK, Page(Range(1, 3)))), NewDb(), watch);
        using var scope = host.Services.CreateScope();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            scope.ServiceProvider.GetRequiredService<ICompareMalListService>().ReadAsync(Name, page.Token));

        Assert.Equal(1, watch.Saves);
        Assert.Empty(host.Reported);
    }

    // ---- What is kept ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AListWhoseAnimeCantBeStoredIsStillAnswered(bool clash)
    {
        var db = NewDb();
        var watch = new CompareTestKit.SaveWatch(_ => throw (clash ? CompareTestKit.KeyClash() : new InvalidOperationException("The disk is full.")));

        var answer = await AskAsync(new StandIn(_ => Answer(HttpStatusCode.OK, Page(Range(1, 3)))), db: db, interceptor: watch);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        using var json = JsonDocument.Parse(answer.Body);
        Assert.Equal(3, json.RootElement.GetProperty("entries").GetArrayLength());
        Assert.Equal(clash ? 2 : 1, watch.Saves);
        Assert.Single(answer.Reported, line => line.Contains("storing the anime that came with a user's list failed"));
        Assert.All(CompareTestKit.Tables(db), table => Assert.Empty(table.Value));
    }

    [Fact]
    public async Task OnlyAnimeRecordsAreWrittenAndNothingStoredHoldsTheName()
    {
        var name = NewDb();
        using (var db = CompareTestKit.CreateDb(name))
        {
            var full = CompareTestKit.Stored(1);
            full.LastSyncedAt = new DateTimeOffset(2026, 12, 1, 4, 0, 0, TimeSpan.Zero);
            db.AnimeMetadata.AddRange(full, CompareTestKit.ListingRow(CompareTestKit.ListingNode(2)));
            db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Watching, EpisodesWatched = 3, MyScore = 8 });
            db.ActivityLogs.Add(new ActivityLog { AnimeId = 1, ChangeType = ActivityChangeType.EpisodeIncremented, Timestamp = DateTimeOffset.UtcNow });
            db.SeasonAnimeListings.Add(new SeasonAnimeListing { Year = 2023, Season = "fall", AnimeId = 2 });
            db.StudioLinks.Add(new StudioLink { Name = "Madhouse", AniListStudioId = 11 });
            db.DeviceIdentities.Add(new DeviceIdentity { DeviceId = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }
        var before = CompareTestKit.Tables(name);

        // Refused reads first: they leave everything as it was.
        await AskAsync(new StandIn(_ => Answer(HttpStatusCode.Forbidden, PrivateAnswer)), db: name);
        await AskAsync(new StandIn(_ => Answer(HttpStatusCode.NotFound, NoSuchUserAnswer)), db: name);
        await AskAsync(new StandIn(_ => Answer(HttpStatusCode.InternalServerError)), db: name);
        Assert.Equal(before, CompareTestKit.Tables(name));

        var answer = await AskAsync(new StandIn(_ => Answer(HttpStatusCode.OK, Page(Range(1, 3)))), db: name);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var after = CompareTestKit.Tables(name);
        Assert.Equal(6, after.Count(table => table.Value.Count > 0));
        foreach (var (table, rows) in before.Where(table => table.Key != nameof(AnimeMetadata)))
            Assert.Equal(rows, after[table]);
        Assert.NotEqual(before[nameof(AnimeMetadata)], after[nameof(AnimeMetadata)]);
        Assert.Equal(3, after[nameof(AnimeMetadata)].Count);
        Assert.DoesNotContain(after.SelectMany(table => table.Value), row => row.Contains(Name, StringComparison.OrdinalIgnoreCase));
    }

    // ---- MyAnimeList's answers, and the host ----

    private static string NewDb() => Guid.NewGuid().ToString();

    private static string Entry(int id, string listStatus, string title, string? english = null) =>
        $$"""
        {"node":{"id":{{id}},"title":{{JsonSerializer.Serialize(title)}},"alternative_titles":{"synonyms":[],"en":{{JsonSerializer.Serialize(english)}},"ja":""},
         "main_picture":{"medium":"https://cdn.myanimelist.net/{{id}}.jpg","large":"https://cdn.myanimelist.net/{{id}}l.jpg"},"mean":8.1,"media_type":"tv",
         "num_episodes":12,"start_date":"2023-10-01","genres":[{"id":1,"name":"Action"}],"studios":[{"id":11,"name":"Madhouse"}],"average_episode_duration":1440},
         "list_status":{ {{listStatus}} } }
        """;

    private static IEnumerable<string> Range(int firstId, int count) => Enumerable.Range(firstId, count).Select(id =>
        Entry(id, """ "status":"completed","score":7,"num_episodes_watched":12,"is_rewatching":false,"num_times_rewatched":0,"updated_at":"2024-01-01T00:00:00+00:00" """, $"A{id}"));

    private static string Page(params string[] entries) => Page(entries.AsEnumerable());

    private static string Page(IEnumerable<string> entries, string? next = null) =>
        $$"""{"data":[{{string.Join(",", entries)}}],"paging":{ {{(next is null ? "" : $"\"next\":\"{next}\"")}} } }""";

    /// <summary>What came back, and what the app reported on the way: its log lines from Warning
    /// up.</summary>
    private sealed record Asked(HttpStatusCode Status, string? AccelBuffering, string Body, List<string> Reported)
    {
        public string? Error => JsonDocument.Parse(Body).RootElement.GetProperty("error").GetString();
    }

    private static Task<Asked> AskAsync(
        HttpMessageHandler myAnimeList, object? body = null, string? db = null, SaveChangesInterceptor? interceptor = null,
        TimeSpan? readLimit = null, TimeSpan? backoff = null, TimeSpan? pace = null) =>
        AskAsync(myAnimeList, JsonContent.Create(body ?? new { userName = Name }), db, interceptor, readLimit, backoff, pace);

    /// <summary>One request to a host of its own. The host is stopped before its lines are looked
    /// at, so they are all in.</summary>
    private static async Task<Asked> AskAsync(
        HttpMessageHandler myAnimeList, HttpContent body, string? db = null, SaveChangesInterceptor? interceptor = null,
        TimeSpan? readLimit = null, TimeSpan? backoff = null, TimeSpan? pace = null)
    {
        await using var host = await Host.StartAsync(myAnimeList, db ?? NewDb(), interceptor, readLimit, backoff, pace);
        using var response = await host.Client.PostAsync("api/compare/mal-list", body);
        var text = await response.Content.ReadAsStringAsync();
        await host.StopAsync();
        return new Asked(
            response.StatusCode,
            response.Headers.TryGetValues("X-Accel-Buffering", out var values) ? string.Join(",", values) : null,
            text, host.Reported);
    }

    private sealed class ControllerOnly : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(CompareController);
        public IEnumerable<TypeInfo> Types => [typeof(CompareController).GetTypeInfo()];
    }

    private sealed class NoAnimeRequests : ICompareAnimeService
    {
        public Task<CompareAnimeLookupDto> LookupAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CompareAnimeDto?> FetchAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class Host(WebApplication app, CapturingProvider log) : IAsyncDisposable
    {
        // Ten seconds, so a read that never gives up fails its test and doesn't hold it.
        public HttpClient Client { get; } = new() { BaseAddress = new Uri(app.Urls.First().TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        public IServiceProvider Services => app.Services;

        public List<string> Reported =>
            log.Lines.Where(line => line.StartsWith("Warning ") || line.StartsWith("Error ") || line.StartsWith("Critical ")).ToList();

        public static async Task<Host> StartAsync(
            HttpMessageHandler myAnimeList, string db, SaveChangesInterceptor? interceptor = null,
            TimeSpan? readLimit = null, TimeSpan? backoff = null, TimeSpan? pace = null)
        {
            var log = new CapturingProvider();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders().AddProvider(log);
            // The app's own settings are read here too, and hold ASP.NET to Warning. Without them
            // every line comes in.
            builder.Services.PostConfigure<LoggerFilterOptions>(options =>
            {
                options.Rules.Clear();
                options.MinLevel = LogLevel.Trace;
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddScoped(_ => CompareTestKit.CreateDb(db, interceptor));
            builder.Services.AddPublicListClientOver(myAnimeList, backoff, pace);
            builder.Services.AddSingleton<ICompareAnimeService>(new NoAnimeRequests());
            builder.Services.AddScoped<ICompareMalListService>(sp => new CompareMalListService(
                sp.GetRequiredService<IMalPublicListClient>(),
                new CompareAnimeStore(sp.GetRequiredService<AnimeTracker.Api.Data.AnimeTrackerDbContext>(), new FakeAnimeSearchIndex()),
                sp.GetRequiredService<ILogger<CompareMalListService>>(),
                readLimit));
            builder.Services.AddControllers()
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
                .ConfigureApplicationPartManager(manager =>
                {
                    manager.ApplicationParts.Clear();
                    manager.ApplicationParts.Add(new ControllerOnly());
                });

            var app = builder.Build();
            app.MapControllers();
            await app.StartAsync();
            return new Host(app, log);
        }

        /// <summary>Stops, then looks at every line the host ever logged.</summary>
        public async Task StopAsync()
        {
            await app.StopAsync();
            Assert.Contains(log.Lines, line => line.StartsWith("Trace ")); // it does see everything
            Assert.DoesNotContain(log.Lines, line => line.Contains(Name, StringComparison.OrdinalIgnoreCase));
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }
}
