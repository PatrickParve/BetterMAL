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
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Controllers;

// WrappedController (add-year-wrapped design.md D2/D3, tasks.md 2.6/2.7;
// make-wrapped-a-full-screen-page design.md D2, tasks.md 1.2): GET /api/wrapped/{year} refuses a
// year outside the recap's own range, earliest year to the current one, and a year whose
// Wrapped isn't available yet, before reaching the service, and GET /api/wrapped/years leaves
// such a year out. Every test runs on a clock of its own, so none answers differently on 20
// December. The JSON the client's types follow is pinned here.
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
        DateTimeOffset utcNow, IWrappedService? service = null, IWrappedYearsService? years = null) =>
        new(service ?? new RecordingWrappedService(), years ?? new RecordingYearsService(), AppTime, new SettableClock(utcNow));

    [Fact]
    public async Task Get_AYearBeforeTheRecapsEarliestIsRefusedWithoutReachingTheService()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(Dec24, service);

        var result = await controller.Get(1916, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_AYearPastTheCurrentOneIsRefusedWithoutReachingTheService()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(Dec24, service);

        var result = await controller.Get(2028, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_AYearBeyondTheCalendarIsRefusedRatherThanFailing()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(Dec24, service);

        var result = await controller.Get(99999, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_TheEarliestYearAndTheCurrentOneAreRead()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(Dec24, service);

        var earliest = await controller.Get(1917, CancellationToken.None);
        var current = await controller.Get(2026, CancellationToken.None);

        Assert.IsType<OkObjectResult>(earliest);
        var ok = Assert.IsType<OkObjectResult>(current);
        Assert.Equal(2026, Assert.IsType<WrappedDto>(ok.Value).Year);
        Assert.Equal([1917, 2026], service.Years);
    }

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
    public async Task Get_TheCurrentYearIsRefusedWithoutReachingTheServiceUntilTheTwentieth()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(LastMinuteBeforeTheTwentieth, service);

        var result = await controller.Get(2026, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_TheCurrentYearIsReadFromTheMinuteTheAppsLocalDateTurnsTheTwentieth()
    {
        // 22:00 UTC is 00:00 on the 20th in Helsinki, while UTC still says the 19th.
        var service = new RecordingWrappedService();
        var controller = ControllerAt(LastMinuteBeforeTheTwentieth.AddMinutes(1), service);

        var result = await controller.Get(2026, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(2026, Assert.IsType<WrappedDto>(ok.Value).Year);
        Assert.Equal([2026], service.Years);
    }

    [Theory]
    [InlineData(2026, 1, 1, 12)]
    [InlineData(2026, 12, 17, 12)]
    [InlineData(2026, 12, 19, 21)]
    public async Task Get_AnEarlierYearIsReadOnAnyDate(int year, int month, int day, int hour)
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero), service);

        var result = await controller.Get(2025, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal([2025], service.Years);
    }

    [Fact]
    public async Task Get_TheCurrentYearStaysAvailableAfterNewYear()
    {
        var service = new RecordingWrappedService();
        var controller = ControllerAt(new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero), service);

        var result = await controller.Get(2026, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal([2026], service.Years);
    }

    [Fact]
    public async Task Get_NextYearIsRefusedEvenWhenTheRecapsRangeAlreadyHoldsIt()
    {
        // On 31 December the recap's range runs a day ahead and includes 2027, but its Wrapped
        // has not been lived yet.
        var service = new RecordingWrappedService();
        var controller = ControllerAt(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), service);

        var result = await controller.Get(2027, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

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
        services.AddSingleton<IWrappedService>(new RecordingWrappedService());
        services.AddSingleton<IWrappedYearsService>(new RecordingYearsService());
        services.AddSingleton(AppTime);
        using var provider = services.BuildServiceProvider();

        var controller = ActivatorUtilities.CreateInstance<WrappedController>(provider);

        Assert.NotNull(controller);
    }

    // --- The JSON ---

    [Fact]
    public async Task Get_AnswersWithTheWrappedsJsonFieldNamesSongsIncluded()
    {
        using var db = CreateDb();
        StoredThemes.MarkSynced(db);
        db.AnimeThemes.Add(StoredThemes.Row(1, 10, AnimeThemeKind.Opening, 1, songTitle: "unravel", artists: ["TK from Ling Tosite Sigure"]));
        await SeedAsync(db,
            [
                Finished(Anime(1, "Alpha Show", englishTitle: "Alpha", airedFrom: new DateOnly(2026, 1, 8),
                    genres: ["Romance", "Action"], studios: ["MAPPA"]), 10, new DateOnly(2026, 1, 20)),
                Finished(Anime(2, "Beta Film", mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200,
                    airedFrom: new DateOnly(2026, 4, 1), genres: ["Drama"], studios: ["MAPPA"]), 9, new DateOnly(2026, 4, 10)),
                Entry(Anime(3, "Gamma Rewatch"), 9, WatchStatus.Rewatching, new DateOnly(2019, 1, 1), episodesWatched: 2),
            ],
            [
                Episodes(1, On(2026, 1, 19), 0, 6),
                Episodes(1, On(2026, 1, 20), 6, 12),
                StatusChange(3, On(2026, 6, 1), "Completed -> Rewatching"),
                Episodes(3, On(2026, 6, 2), 0, 2),
            ]);
        var controller = ControllerAt(Dec24, ServiceOver(db));

        var result = await controller.Get(2026, CancellationToken.None);

        var wrapped = Assert.IsType<WrappedDto>(Assert.IsType<OkObjectResult>(result).Value);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(wrapped, ApiJson));
        var root = json.RootElement;
        Assert.Equal(
            ["year", "start", "end", "animeCount", "openingPictures", "hours", "topSeries", "busiestDay", "longestStreak",
             "favouriteGenre", "topStudio", "hotTakes", "topShow", "seasonFavourites", "favouriteMovie", "genreFavourites",
             "rewatchedFavourites", "topFive", "songs"],
            Names(root));
        Assert.Equal(("2025-12-20", "2026-12-19"), (root.GetProperty("start").GetString(), root.GetProperty("end").GetString()));

        string[] anime = ["animeId", "title", "englishTitle", "pictureUrl", "mediaType", "myScore", "myRank"];
        Assert.Equal(anime, Names(root.GetProperty("topShow")));
        Assert.Equal(anime, Names(root.GetProperty("favouriteMovie")));
        Assert.Equal(anime, Names(root.GetProperty("openingPictures")[0]));
        Assert.Equal(anime, Names(root.GetProperty("rewatchedFavourites")[0]));
        Assert.Equal(anime, Names(root.GetProperty("topFive")[0]));
        Assert.Equal(["timeSpentSeconds", "episodes", "films"], Names(root.GetProperty("hours")));
        Assert.Equal(["title", "englishTitle", "pictureUrl", "timeSpentSeconds", "episodes", "animeIds"], Names(root.GetProperty("topSeries")));
        Assert.Equal(["date", "episodes", "anime"], Names(root.GetProperty("busiestDay")));
        Assert.Equal(["animeId", "title", "englishTitle", "pictureUrl", "episodes"], Names(root.GetProperty("busiestDay").GetProperty("anime")[0]));
        Assert.Equal(["days", "start", "end", "episodes", "anime"], Names(root.GetProperty("longestStreak")));
        Assert.Equal(anime, Names(root.GetProperty("longestStreak").GetProperty("anime")[0]));
        Assert.Equal(["year", "season", "anime"], Names(root.GetProperty("seasonFavourites")[0]));
        Assert.Equal(["genre", "anime", "others"], Names(root.GetProperty("genreFavourites")[0]));
        Assert.Contains("posters", Names(root.GetProperty("favouriteGenre")));
        Assert.Contains("posters", Names(root.GetProperty("topStudio")));

        var group = root.GetProperty("songs")[0];
        Assert.Equal(["animeId", "songs"], Names(group));
        var song = group.GetProperty("songs")[0];
        Assert.Equal(["animeId", "themeId", "kind", "label", "songTitle", "artists", "audioUrl"], Names(song));
        Assert.Equal("Opening", song.GetProperty("kind").GetString());
        Assert.Equal("unravel", song.GetProperty("songTitle").GetString());
        Assert.Equal("https://a.animethemes.moe/T10.ogg", song.GetProperty("audioUrl").GetString());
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

    private sealed class RecordingWrappedService : IWrappedService
    {
        public List<int> Years { get; } = [];

        public Task<WrappedDto> GetWrappedAsync(int year, CancellationToken ct = default)
        {
            Years.Add(year);
            return Task.FromResult(new WrappedDto(
                year, new DateOnly(year - 1, 12, 20), new DateOnly(year, 12, 19), 0, [], null, null, null, null, null, null,
                [], null, [], null, [], [], [], []));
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
