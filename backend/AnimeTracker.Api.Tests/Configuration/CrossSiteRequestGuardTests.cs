using System.Reflection;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Services.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Tests.Configuration;

// design.md D7: drives CrossSiteRequestGuard.Invoke directly against a
// DefaultHttpContext, in the shape of HostFilteringTests next to it.
// Asserting nextInvoked (not just the status code) is the point — it's what
// encodes "the controller never ran" (design.md D6/D7).
public class CrossSiteRequestGuardTests
{
    [Fact]
    public async Task AMutationWithTheHeaderReachesTheNextDelegate()
    {
        var nextInvoked = false;
        var context = CreateContext("POST", "/api/sync/held/accept", CrossSiteRequestGuard.HeaderValue);

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.True(nextInvoked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-betterMAL")]
    public async Task AMutationWithoutTheHeaderIsRefusedBeforeTheNextDelegateRuns(string? headerValue)
    {
        var nextInvoked = false;
        var context = CreateContext("POST", "/api/sync/held/accept", headerValue);

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(nextInvoked);
    }

    [Fact]
    public async Task AGetUnderApiReachesTheNextDelegateWithNoHeader()
    {
        var nextInvoked = false;
        var context = CreateContext("GET", "/api/sync/held", headerValue: null);

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.True(nextInvoked);
    }

    [Fact]
    public async Task AnUppercasePathIsStillMatched()
    {
        var nextInvoked = false;
        var context = CreateContext("POST", "/API/SYNC/HELD/ACCEPT", headerValue: null);

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(nextInvoked);
    }

    [Theory]
    [InlineData("POST", "/callback")]
    [InlineData("POST", "/apifoo/notapi")]
    [InlineData("DELETE", "/apifoo/notapi")]
    public async Task ANonApiPathPassesThroughRegardlessOfMethod(string method, string path)
    {
        var nextInvoked = false;
        var context = CreateContext(method, path, headerValue: null);

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.True(nextInvoked);
    }

    // design.md D11: the GET exemption rests on no GET under /api pushing a
    // change to MyAnimeList, deleting a list entry, or discarding unsent
    // local edits (spec requirement, task 3.7). Reflecting over the live
    // route table, rather than restating it, is what catches a new or
    // renamed GET before it silently joins the exemption.
    [Fact]
    public void TheGetRoutesUnderApiMatchTheReviewedList()
    {
        var actual = DiscoverGetRoutesUnderApi();

        var added = actual.Except(ExpectedGetRoutesUnderApi).OrderBy(r => r, StringComparer.Ordinal).ToList();
        var removed = ExpectedGetRoutesUnderApi.Except(actual).OrderBy(r => r, StringComparer.Ordinal).ToList();

        Assert.True(added.Count == 0 && removed.Count == 0,
            "The GET routes under /api changed. This list exists so a new or renamed read endpoint is " +
            "reviewed for destructive effects (pushing a change to MyAnimeList, deleting a list entry, or " +
            "discarding unsent local edits) before it joins the CSRF guard's GET exemption — see " +
            "design.md D10/D11. Update ExpectedGetRoutesUnderApi once the review is done.\n" +
            $"Added: [{string.Join(", ", added)}]\n" +
            $"Removed: [{string.Join(", ", removed)}]");
    }

    private static List<string> DiscoverGetRoutesUnderApi()
    {
        var routes = new List<string>();

        foreach (var controllerType in typeof(MyListController).Assembly.GetTypes())
        {
            if (!typeof(ControllerBase).IsAssignableFrom(controllerType) || controllerType.IsAbstract)
                continue;

            var controllerRoute = controllerType.GetCustomAttribute<RouteAttribute>()?.Template;

            foreach (var method in controllerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var getAttribute = method.GetCustomAttribute<HttpGetAttribute>();
                if (getAttribute is null)
                    continue;

                var template = string.IsNullOrEmpty(getAttribute.Template) ? controllerRoute : getAttribute.Template;
                if (template is not null && template.StartsWith("api/", StringComparison.Ordinal))
                    routes.Add(template);
            }
        }

        return routes;
    }

    // Reviewed at 0cd2d77 (task 3.7): every route below is a plain read
    // except the ones marked "writes", which fill a cache or reconcile state
    // as a documented side effect (design D10 — permitted by the spec).
    // None of them, marked or not, pushes a change to MyAnimeList, deletes a
    // list entry, or discards an unsent local edit.
    private static readonly string[] ExpectedGetRoutesUnderApi =
    [
        "api/airing",
        "api/anime/{animeId:int}",
        "api/anime/{animeId:int}/entry/resume", // read-only: whether raising an entry's count makes it Watching or Rewatching, from the stored entry and log, no outside call, nothing written (UserAnimeEntryEditService.GetResumeAsync)
        "api/anime/{animeId:int}/my-rank",   // read-only: where the anime stands in the ranking built from stored entries, no outside call, nothing written (AnimeRankingService.GetSnapshotAsync)
        "api/anime/{animeId:int}/score-history", // read-only: stored records, no outside call, nothing written (ScoreHistoryService)
        "api/anime/search",                  // writes: may enqueue a background series build (AnimeSearchService.ScheduleSeriesBuildForTopMatch)
        "api/anime/search/page",             // writes: may enqueue a background series build (AnimeSearchService.ScheduleSeriesBuildForTopMatch)
        "api/app-status",
        "api/dashboard",
        "api/games/guess-the-anime",         // read-only: the game in progress, compared, and two posters from stored data, nothing written (GuessTheAnimeService.GetStateAsync)
        "api/games/guess-the-anime/pool",    // read-only: a count of stored anime, nothing written (GuessTheAnimeService.GetPoolAsync)
        "api/games/guess-the-theme",         // read-only: the game in progress, with no unrevealed song, and two posters from stored data, nothing written (GuessTheThemeService.GetStateAsync)
        "api/games/guess-the-theme/pool",    // read-only: a count of stored anime with a usable song, nothing written (GuessTheThemeService.GetPoolAsync)
        "api/games/guess-the-theme/runs/{id:int}/clip", // read-only: relays the start of a song's audio, nothing written here, no MyAnimeList change, no list entry touched (GuessTheThemeService.GetClipSourceAsync, AnimeThemesMediaRelay)
        "api/games/guess-the-theme/video", // read-only: relays a revealed song's video, nothing written here, no MyAnimeList change, no list entry touched (GuessTheThemeService.GetVideoSourceAsync, AnimeThemesMediaHold)
        "api/games/higher-or-lower",         // read-only: the game in progress and two posters from stored data, nothing written (HigherOrLowerService.GetStateAsync)
        "api/games/higher-or-lower/pool",    // read-only: a count of stored anime, nothing written (HigherOrLowerService.GetPoolAsync)
        "api/games/timeline",                // read-only: the game in progress with no start date, and two posters from stored data, nothing written, a broken game left for the next Start (TimelineService.GetStateAsync)
        "api/games/timeline/pool",           // read-only: a count of stored anime and their different start months, nothing written (TimelineService.GetPoolAsync)
        "api/health",
        "api/mal-auth/start",
        "api/mal-auth/status",
        "api/my-list",
        "api/my-list/backup",
        "api/profile",
        "api/profile/activity",
        "api/profile/rewatched",
        "api/profile/rewatched-series",
        "api/profile/taste",                 // read-only: genre and studio figures from stored data, no outside call, nothing written (ProfileService.GetTasteSectionAsync)
        "api/profile/time-spent-series",
        "api/profile/top-anime",
        "api/profile/top-series",            // writes: enqueues a background series build (ProfileService/GetTopSeriesSectionAsync)
        "api/profile/watching-days",         // read-only: each year's watching days from the stored list and log, no outside call, nothing written (ProfileWatchingDaysService.GetWatchingDaysAsync)
        "api/rankings",
        "api/recap",
        "api/recap/availability",
        "api/season/bounds",
        "api/season/{year:int}/{season}",
        "api/series/by-anime/{animeId:int}", // writes: builds/refreshes the series from MAL when missing, partial, or stale (SeriesService.GetSeriesAsync)
        "api/series/list",
        "api/series/{seriesId:int}/my-rank", // read-only: where the series stands in the My average order, computed from stored members, no build, no outside call, nothing written (SeriesRankService)
        "api/series/{seriesId:int}/score-history", // read-only: stored records, no outside call, nothing written (ScoreHistoryService)
        "api/setup/status",                  // read-only: counts and the coordinator's in-memory state, no outside call (SetupStatusService)
        "api/studios/open",                  // writes: a studio nothing has taught the app yet costs one AniList read and a derived StudioLinks row; no MyAnimeList change, no list entry touched, no unsent edit lost (StudioLinkResolver)
        "api/studios/open-mal",              // writes: a studio whose MyAnimeList id isn't kept costs one MyAnimeList read of one stored anime's studios, which rewrites that anime's studio names and ids; no MyAnimeList change, no list entry touched, no unsent edit lost (MalStudioLinkResolver)
        "api/studios/page",                  // read-only: a studio's stored anime and my figures for it, no outside call, nothing written (StudioPageService)
        "api/studios/ranking",               // read-only: every studio of Top studios with its three places and my time on it, no outside call, nothing written (StudioPageService)
        "api/studios/search",                // read-only: stored studio names and their best-known anime's pictures, no outside call, nothing written (StudioSearchService)
        "api/sync/held",                  // writes: clears held changes MAL already agrees with (HeldChangeService.GetHeldAsync, design D8a)
        "api/sync/reconcile/pending",
        "api/themes/search",                 // read-only: songs from the stored catalogue, no outside call, no background work, nothing written (ThemeSearchService)
        "api/this-or-that",                  // read-only: the offered scores and their counts from stored data, nothing written (ThisOrThatService.GetScoresAsync)
        "api/this-or-that/{score:int}",      // read-only: a ranking in progress replayed against the list as it stands, nothing written; a list change is folded in by the next write (ThisOrThatService.GetScoreAsync)
        "api/top-anime",                      // cache-only read; the refresh that used to run inline is now the separate POST api/top-anime/refresh
        "api/top-anime/mine",                 // read-only: my ranking from stored data, no outside call, nothing written (MyTopAnimeService)
        "api/transfer/export",
        "api/transfer/import/status",
        "api/updates/history",
        "api/updates/recent",
        "api/wrapped/years",                 // read-only: each year that has a Wrapped, counted from the stored list and log, no outside call, nothing written (WrappedYearsService)
        "api/wrapped/{year:int}/story",      // read-only: what a year's Wrapped tells, from the stored list, log, seasons, series, TMDB pictures and songs catalogue, no outside call, nothing written (WrappedStoryService.GetStoryAsync)
        "api/year/{year:int}",
    ];

    private static DefaultHttpContext CreateContext(string method, string path, string? headerValue)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (headerValue is not null)
            context.Request.Headers[CrossSiteRequestGuard.HeaderName] = headerValue;
        return context;
    }
}
