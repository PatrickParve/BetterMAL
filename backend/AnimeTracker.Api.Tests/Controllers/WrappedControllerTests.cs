using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.AppVersion;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Controllers;

// WrappedController (redesign-wrapped-data design.md D1/D10, tasks.md 5.1/5.2; add-year-wrapped
// design.md D3; make-wrapped-a-full-screen-page design.md D2, tasks.md 1.2): a year's story and
// the fetch of its pictures refuse a year outside the recap's own range, earliest year to the
// current one, and a year whose Wrapped isn't available yet, before reaching the service, and
// GET /api/wrapped/years leaves such a year out. Every test runs on a clock of its own, so none
// answers differently on 20 December. The JSON the client's types follow is pinned here.
public class WrappedControllerTests
{
    // The API's own JSON settings (Program.cs): web defaults, enums by name.
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // After the twentieth, so 2026 is available; Helsinki is on UTC+2 in winter.
    private static readonly DateTimeOffset Dec24 = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static WrappedController ControllerAt(
        DateTimeOffset utcNow, IWrappedYearsService? years = null, IWrappedStoryService? stories = null) =>
        new(stories ?? new RecordingStoryService(), years ?? new RecordingYearsService(), AppTime, new SettableClock(utcNow));

    [Fact]
    public async Task GetYears_ReturnsTheServiceResult()
    {
        var years = new RecordingYearsService();
        var controller = ControllerAt(Dec24, years: years);

        var result = await controller.GetYears(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal([new WrappedYearDto(2025, 3), new WrappedYearDto(2026, 5)], Assert.IsType<List<WrappedYearDto>>(ok.Value));
        Assert.Equal(1, years.CallCount);
    }

    // --- An unfinished year (make-wrapped-a-full-screen-page design.md D2) ---

    // 21:59 UTC on 19 December is 23:59 in Helsinki, the app's local time: one minute left.
    private static readonly DateTimeOffset LastMinuteBeforeTheTwentieth = new(2026, 12, 19, 21, 59, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetYears_LeavesOutAnUnfinishedYear()
    {
        var years = new RecordingYearsService();
        var controller = ControllerAt(LastMinuteBeforeTheTwentieth, years: years);

        var result = await controller.GetYears(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal([new WrappedYearDto(2025, 3)], Assert.IsType<List<WrappedYearDto>>(ok.Value));
        Assert.Equal(1, years.CallCount);
    }

    [Fact]
    public async Task GetYears_ListsTheCurrentYearFromTheMinuteTheAppsLocalDateTurnsTheTwentieth()
    {
        var controller = ControllerAt(LastMinuteBeforeTheTwentieth.AddMinutes(1));

        var result = await controller.GetYears(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal([new WrappedYearDto(2025, 3), new WrappedYearDto(2026, 5)], Assert.IsType<List<WrappedYearDto>>(ok.Value));
    }

    [Fact]
    public async Task GetYears_NeverListsALaterYearEvenIfTheServiceCountedOne()
    {
        var controller = ControllerAt(Dec24, years: new RecordingYearsService(new WrappedYearDto(2025, 3), new WrappedYearDto(2027, 1)));

        var result = await controller.GetYears(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal([new WrappedYearDto(2025, 3)], Assert.IsType<List<WrappedYearDto>>(ok.Value));
    }

    [Fact]
    public void TheContainerBuildsTheControllerWithoutAClockRegistered()
    {
        // The app registers no TimeProvider, so the controller's optional one falls back to
        // the system clock, as UpdateCheckService's does.
        var services = new ServiceCollection();
        services.AddSingleton<IWrappedStoryService>(new RecordingStoryService());
        services.AddSingleton<IWrappedYearsService>(new RecordingYearsService());
        services.AddSingleton(AppTime);
        using var provider = services.BuildServiceProvider();

        var controller = ActivatorUtilities.CreateInstance<WrappedController>(provider);

        Assert.NotNull(controller);
    }

    // --- The story and its pictures (redesign-wrapped-data design.md D1, D10) ---

    [Theory]
    [InlineData(1916)]
    [InlineData(2028)]
    [InlineData(99999)]
    public async Task TheStoryAndItsPicturesAreRefusedOutsideTheRecapsRange(int year)
    {
        var stories = new RecordingStoryService();
        var controller = ControllerAt(Dec24, stories: stories);
        var refusal = $"{year} is outside the Wrapped's range (1917 to 2026).";

        Assert.Equal(refusal, Error(await controller.GetStory(year)));
        Assert.Equal(refusal, Error(await controller.FetchPictures(year)));
        Assert.Empty(stories.Told);
        Assert.Empty(stories.Fetched);
    }

    [Fact]
    public async Task TheEarliestYearsStoryAndTheCurrentOnesAreTold()
    {
        var stories = new RecordingStoryService();
        var controller = ControllerAt(Dec24, stories: stories);

        Assert.IsType<OkObjectResult>(await controller.GetStory(1917));
        Assert.IsType<OkObjectResult>(await controller.GetStory(2026));

        Assert.Equal([1917, 2026], stories.Told.Select(story => story.Year));
    }

    [Fact]
    public async Task TheCurrentYearsStoryAndItsPicturesAreRefusedUntilTheMinuteTheAppsLocalDateTurnsTheTwentieth()
    {
        const string refusal = "The 2026 Wrapped isn't available yet.";
        var stories = new RecordingStoryService();
        var before = ControllerAt(LastMinuteBeforeTheTwentieth, stories: stories);
        // 22:00 UTC is 00:00 on the 20th in Helsinki, while UTC still says the 19th.
        var after = ControllerAt(LastMinuteBeforeTheTwentieth.AddMinutes(1), stories: stories);

        Assert.Equal(refusal, Error(await before.GetStory(2026)));
        Assert.Equal(refusal, Error(await before.FetchPictures(2026)));
        Assert.Empty(stories.Told);
        Assert.Empty(stories.Fetched);

        var story = Assert.IsType<OkObjectResult>(await after.GetStory(2026));
        Assert.Equal(2026, Assert.IsType<WrappedStoryDto>(story.Value).Year);
        Assert.IsType<OkObjectResult>(await after.FetchPictures(2026));
    }

    [Theory]
    [InlineData(2026, 1, 1, 12)]
    [InlineData(2026, 12, 17, 12)]
    [InlineData(2026, 12, 19, 21)]
    public async Task AnEarlierYearsStoryIsToldOnAnyDate(int year, int month, int day, int hour)
    {
        var controller = ControllerAt(new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero));

        Assert.IsType<OkObjectResult>(await controller.GetStory(2025));
    }

    [Fact]
    public async Task AYearsStoryIsStillToldAfterNewYear()
    {
        var controller = ControllerAt(new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero));

        Assert.IsType<OkObjectResult>(await controller.GetStory(2026));
    }

    [Fact]
    public async Task NextYearsStoryIsRefusedEvenWhenTheRecapsRangeAlreadyHoldsIt()
    {
        // On 31 December the recap's range runs a day ahead and includes 2027, but its Wrapped
        // has not been lived yet.
        var stories = new RecordingStoryService();
        var controller = ControllerAt(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), stories: stories);

        Assert.Equal("The 2027 Wrapped isn't available yet.", Error(await controller.GetStory(2027)));
        Assert.Empty(stories.Told);
    }

    [Fact]
    public async Task TheScoreSettingsAreTheAppsOwnUnlessTheRequestSaysOtherwise()
    {
        var stories = new RecordingStoryService();
        var controller = ControllerAt(Dec24, stories: stories);

        await controller.GetStory(2026);
        await controller.GetStory(2025, hideScores: false);
        await controller.GetStory(2024, showCompletedScores: false);
        await controller.FetchPictures(2026);
        await controller.FetchPictures(2025, hideScores: false);
        await controller.FetchPictures(2024, showCompletedScores: false);

        List<(int, WrappedScoreVisibility)> asked =
            [(2026, new(Hidden: true, CompletedShown: true)), (2025, new(false, true)), (2024, new(true, false))];
        Assert.Equal(asked, stories.Told);
        Assert.Equal(asked, stories.Fetched);
    }

    // --- The JSON ---

    [Fact]
    public async Task GetStory_AnEmptyYearSaysNoAnimeAndNothingElse()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Entry(Anime(1), 10, WatchStatus.Completed, new DateOnly(2020, 1, 1))]);
        var controller = ControllerAt(Dec24, stories: StoryServiceOver(db));

        using var json = Json(await controller.GetStory(2009));

        string[] facts = ["year", "start", "end", "animeCount", "picturesToFetch"];
        Assert.Equal(
            """2009, "2008-12-20", "2009-12-19", 0, 0""",
            string.Join(", ", facts.Select(name => json.RootElement.GetProperty(name).GetRawText())));
        Assert.All(
            json.RootElement.EnumerateObject().Where(part => !facts.Contains(part.Name)),
            part => Assert.Contains(part.Value.GetRawText(), new[] { "null", "[]" }));
    }

    [Fact]
    public async Task GetStory_AnswersWithTheStorysJsonFieldNames()
    {
        using var db = CreateDb();
        await SeedAYearAsync(db);
        db.AnimeIdMappings.Add(new AnimeIdMapping { AnimeId = 2, TmdbTvId = 100, TmdbSeasonNumber = 1, TmdbMovieIds = [], ImdbIds = [] });
        db.TmdbTvImageSets.Add(TvSet(100, Fresh, Backdrop("/wide.jpg", null)));
        db.AnimeThemes.Add(StoredThemes.Row(2, 21, AnimeThemeKind.Opening, 1));
        StoredThemes.MarkSynced(db);
        await db.SaveChangesAsync();
        var controller = ControllerAt(Dec24, stories: StoryServiceOver(db));

        using var json = Json(await controller.GetStory(2026));

        var root = json.RootElement;
        Assert.Equal(
            ["year", "start", "end", "animeCount", "anime", "byTime", "hours", "months", "topSeries", "watchingDays", "busiestDay",
             "streak", "genre", "studio", "take", "seasons", "genreFavourites", "rewatched", "movie", "topShow", "topFive",
             "picturesToFetch"],
            Names(root));
        Assert.Equal(["animeId", "seconds"], Names(root.GetProperty("byTime")[0]));
        Assert.Equal(["seconds", "episodes", "films"], Names(root.GetProperty("hours")));
        var months = root.GetProperty("months");
        Assert.Equal(["months", "biggestIndex", "biggestEpisodes", "first", "last"], Names(months));
        Assert.Equal(["year", "month", "animeIds"], Names(months.GetProperty("months")[0]));
        Assert.Equal(["animeId", "date"], Names(months.GetProperty("first")));
        Assert.Equal(["animeId", "date"], Names(months.GetProperty("last")));
        Assert.Equal(["title", "englishTitle", "seconds", "episodes", "count", "animeIds", "namesakeId"], Names(root.GetProperty("topSeries")));
        var watchingDays = root.GetProperty("watchingDays");
        Assert.Equal(["count", "episodes", "perDay", "isoWeekday", "weekdayEpisodes", "days"], Names(watchingDays));
        Assert.Equal(["date", "episodes"], Names(watchingDays.GetProperty("days")[0]));
        var busiestDay = root.GetProperty("busiestDay");
        Assert.Equal(["date", "episodes", "minutes", "count", "anime"], Names(busiestDay));
        Assert.Equal(["animeId", "episodes", "minutes"], Names(busiestDay.GetProperty("anime")[0]));
        var streak = root.GetProperty("streak");
        Assert.Equal(["start", "end", "episodes", "days", "animeIds", "binge"], Names(streak));
        Assert.Equal(["date", "episodes"], Names(streak.GetProperty("days")[0]));
        Assert.Equal(["date", "animeId", "episodes"], Names(streak.GetProperty("binge")));
        Assert.Equal(["name", "count", "animeIds", "frontIds"], Names(root.GetProperty("genre")));
        Assert.Equal(["name", "count", "animeIds"], Names(root.GetProperty("studio")));
        Assert.Equal(["animeId", "myScore", "malScore"], Names(root.GetProperty("take")));
        Assert.Equal(["season", "animeId"], Names(root.GetProperty("seasons")[0]));
        Assert.Equal(["genres", "animeId"], Names(root.GetProperty("genreFavourites")[0]));
        Assert.Equal(["count", "anime"], Names(root.GetProperty("rewatched")));
        Assert.Equal(["animeId", "times"], Names(root.GetProperty("rewatched").GetProperty("anime")[0]));
        Assert.Equal(["animeId"], Names(root.GetProperty("movie")));
        Assert.Equal(["animeId", "won"], Names(root.GetProperty("topShow")));
        Assert.Equal(["movie", "genres", "season", "take", "series", "times"], Names(root.GetProperty("topShow").GetProperty("won")));
        Assert.Equal([1, 2, 3, 4, 5], root.GetProperty("topFive").EnumerateArray().Select(id => id.GetInt32()));

        var anime = root.GetProperty("anime").EnumerateArray().Single(a => a.GetProperty("animeId").GetInt32() == 2);
        Assert.Equal(
            ["animeId", "title", "englishTitle", "pictureUrl", "myScore", "rank", "isAnswer", "otherPictures", "show", "landscapes", "songs"],
            Names(anime));
        Assert.Equal(["url", "width"], Names(anime.GetProperty("landscapes")[0]));
        var song = anime.GetProperty("songs")[0];
        Assert.Equal(["themeId", "kind", "label", "songTitle", "artists", "audioUrl"], Names(song));
        Assert.Equal(("Opening", "spring"), (song.GetProperty("kind").GetString(), root.GetProperty("seasons")[1].GetProperty("season").GetString()));
    }

    [Fact]
    public async Task FetchPictures_AnswersHowManyRemain()
    {
        using var json = Json(await ControllerAt(Dec24).FetchPictures(2026));

        Assert.Equal("""{"remaining":40}""", json.RootElement.GetRawText());
    }

    [Fact]
    public async Task GetYears_AnswersAnArrayOfYearAndCount()
    {
        var controller = ControllerAt(Dec24);

        var result = await controller.GetYears(CancellationToken.None);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value, ApiJson));
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Equal(["year", "count"], Names(json.RootElement[0]));
    }

    private static List<string> Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];

    private static JsonDocument Json(IActionResult answer) =>
        JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(answer).Value, ApiJson));

    private static string? Error(IActionResult refusal) =>
        JsonSerializer.SerializeToElement(Assert.IsType<BadRequestObjectResult>(refusal).Value, ApiJson).GetProperty("error").GetString();

    // Each year it was asked for, with which scores may be shown.
    private sealed class RecordingStoryService : IWrappedStoryService
    {
        public List<(int Year, WrappedScoreVisibility Scores)> Told { get; } = [];
        public List<(int Year, WrappedScoreVisibility Scores)> Fetched { get; } = [];

        public Task<WrappedStoryDto> GetStoryAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default)
        {
            Told.Add((year, scores));
            return Task.FromResult(new WrappedStoryDto(
                year, new DateOnly(year - 1, 12, 20), new DateOnly(year, 12, 19), 0, [], [], null, null, null, null, null, null, null,
                null, null, [], [], null, null, null, [], 0));
        }

        public Task<int> FetchPicturesAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default)
        {
            Fetched.Add((year, scores));
            return Task.FromResult(40);
        }
    }

    private sealed class RecordingYearsService(params WrappedYearDto[] years) : IWrappedYearsService
    {
        private readonly List<WrappedYearDto> _years = years.Length > 0 ? [.. years] : [new(2025, 3), new(2026, 5)];

        public int CallCount { get; private set; }

        public Task<List<WrappedYearDto>> GetYearsAsync(CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(_years);
        }
    }
}
