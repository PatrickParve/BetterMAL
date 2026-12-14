using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using Microsoft.AspNetCore.Mvc;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Controllers;

// WrappedController (add-year-wrapped design.md D2/D3, tasks.md 2.6/2.7): GET
// /api/wrapped/{year} refuses a year outside the recap's own range, earliest year to the
// current one, before reaching the service; inside it, the current year is read whatever the
// date, since when a Wrapped is offered is the client's rule. The JSON the client's types
// follow is pinned here.
public class WrappedControllerTests
{
    // The API's own JSON settings (Program.cs): web defaults, enums by name.
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static int CurrentYear => AppTime.GetLocalDate(DateTimeOffset.UtcNow).Year;

    [Fact]
    public async Task Get_AYearBeforeTheRecapsEarliestIsRefusedWithoutReachingTheService()
    {
        var service = new RecordingWrappedService();
        var controller = new WrappedController(service, new RecordingYearsService(), AppTime);

        var result = await controller.Get(1916, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_AYearPastTheCurrentOneIsRefusedWithoutReachingTheService()
    {
        var service = new RecordingWrappedService();
        var controller = new WrappedController(service, new RecordingYearsService(), AppTime);

        var result = await controller.Get(DateTime.UtcNow.Year + 2, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_AYearBeyondTheCalendarIsRefusedRatherThanFailing()
    {
        var service = new RecordingWrappedService();
        var controller = new WrappedController(service, new RecordingYearsService(), AppTime);

        var result = await controller.Get(99999, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Years);
    }

    [Fact]
    public async Task Get_TheEarliestYearAndTheCurrentOneAreRead()
    {
        var service = new RecordingWrappedService();
        var controller = new WrappedController(service, new RecordingYearsService(), AppTime);

        var earliest = await controller.Get(1917, CancellationToken.None);
        var current = await controller.Get(CurrentYear, CancellationToken.None);

        Assert.IsType<OkObjectResult>(earliest);
        var ok = Assert.IsType<OkObjectResult>(current);
        Assert.Equal(CurrentYear, Assert.IsType<WrappedDto>(ok.Value).Year);
        Assert.Equal([1917, CurrentYear], service.Years);
    }

    [Fact]
    public async Task GetYears_ReturnsTheServiceResult()
    {
        var years = new RecordingYearsService();
        var controller = new WrappedController(new RecordingWrappedService(), years, AppTime);

        var result = await controller.GetYears(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal([new WrappedYearDto(2025, 3), new WrappedYearDto(2026, 5)], Assert.IsType<List<WrappedYearDto>>(ok.Value));
        Assert.Equal(1, years.CallCount);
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
        var controller = new WrappedController(ServiceOver(db), new RecordingYearsService(), AppTime);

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
        var controller = new WrappedController(new RecordingWrappedService(), new RecordingYearsService(), AppTime);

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

    private sealed class RecordingYearsService : IWrappedYearsService
    {
        public int CallCount { get; private set; }

        public Task<List<WrappedYearDto>> GetYearsAsync(CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new List<WrappedYearDto> { new(2025, 3), new(2026, 5) });
        }
    }
}
