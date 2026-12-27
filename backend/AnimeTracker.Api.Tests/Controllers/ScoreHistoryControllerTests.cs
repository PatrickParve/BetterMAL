using System.Text.Json;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Airing;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeriesModel = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Controllers;

// add-score-history-graph task 4.3 and redesign-score-history tasks 1.3 and 2.1:
// GET api/anime/{animeId}/score-history and GET api/series/{seriesId}/score-history,
// which only read stored records, and POST api/anime/{animeId}/score-history/refresh.
// All over the real services, with AniList scripted; the controllers' other
// dependencies belong to other actions.
public class ScoreHistoryControllerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeDetailController AnimeController(AnimeTrackerDbContext db, IScoreHistoryRefreshService? refresh = null) =>
        new(detailService: null!, scoreHistoryService: ScoreHistoryServiceTestKit.Create(db), scoreHistoryRefreshService: refresh!,
            artworkSelectionService: null!, pictureRefreshService: null!, tmdbArtwork: null!, metadataRepository: null!, rankingService: null!);

    private static SeriesController SeriesController(AnimeTrackerDbContext db) =>
        new(seriesService: null!, scoreHistoryService: ScoreHistoryServiceTestKit.Create(db), seriesListService: null!,
            bulkBuildTrigger: null!, bulkBuildProgress: null!, artworkSelectionService: null!, pictureRefreshService: null!,
            tmdbArtwork: null!, metadataRepository: null!, seriesRankService: null!);

    private static async Task SeedAsync(AnimeTrackerDbContext db)
    {
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", AiringStatus = "finished_airing", AiredFrom = new DateOnly(2020, 1, 1) });
        db.Series.Add(new SeriesModel { Id = 1, BuiltAt = T0 });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 1, IsMainLine = true, IsPrimary = true, Order = 0 });
        db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = 1, Score = 8.31, DetectedAt = T0 });
        db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = 1, Score = 8.33, DetectedAt = T0.AddDays(3) });
        await db.SaveChangesAsync();
    }

    // MVC's own defaults, so the names and the nulls are the ones the page reads (frontend/src/api/types.ts).
    private static string Json(IActionResult result) =>
        JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value, JsonSerializerOptions.Web);

    [Fact]
    public async Task TheAnimeRouteAnswersInThePagesShape()
    {
        using var db = CreateDb();
        await SeedAsync(db);
        // An episode from before the first score, then two on one date.
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 2, Title = "Anime 2", AiringStatus = "currently_airing", MediaType = "tv", TotalEpisodes = 28,
        });
        db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = 2, Score = 9.05, DetectedAt = T0 });
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 2, Episode = 4, AirsAtUtc = T0.AddDays(-6), FetchedAt = T0 });
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 2, Episode = 5, AirsAtUtc = T0.AddDays(1), FetchedAt = T0 });
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 2, Episode = 6, AirsAtUtc = T0.AddDays(1).AddMinutes(30), FetchedAt = T0 });
        await db.SaveChangesAsync();

        Assert.Equal(
            """
            {"points":[{"date":"2026-10-30","score":9.05}],"airings":[{"date":"2026-10-31","first":5,"last":6,"score":9.05}],"markers":[],"episodesPending":true}
            """,
            Json(await AnimeController(db).GetScoreHistory(2, CancellationToken.None)));
    }

    [Fact]
    public async Task TheRefreshRouteAnswersTheSameShapeWithTheEpisodesItFetched()
    {
        using var db = AiringRefreshTestKit.CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 2, Title = "Anime 2", AiringStatus = "currently_airing", MediaType = "tv" });
        db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = 2, Score = 9.05, DetectedAt = T0 });
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        aniList.Add(2).Rows = [new(4, T0.AddDays(-6)), new(5, T0.AddDays(1)), new(6, T0.AddDays(1).AddMinutes(30))];

        Assert.Equal(
            """
            {"points":[{"date":"2026-10-30","score":9.05}],"airings":[{"date":"2026-10-31","first":5,"last":6,"score":9.05}],"markers":[],"episodesPending":false}
            """,
            Json(await AnimeController(db, ScoreHistoryRefreshTestKit.Create(db, aniList)).RefreshScoreHistory(2, CancellationToken.None)));
    }

    [Fact]
    public async Task TheSeriesRouteAnswersInThePagesShape()
    {
        using var db = CreateDb();
        await SeedAsync(db);
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 2, Title = "Anime 2", EnglishTitle = "English 2", AiringStatus = "currently_airing", MediaType = "tv", AiredFrom = new DateOnly(2026, 10, 3),
        });
        db.SeriesMembers.Add(new SeriesMember { SeriesId = 1, AnimeId = 2, IsMainLine = true, IsPrimary = true, Order = 1 });
        await db.SaveChangesAsync();

        Assert.Equal(
            """
            {"points":[{"date":"2026-10-30","score":8.31},{"date":"2026-11-02","score":8.33}],"airings":[],"markers":[{"animeId":2,"title":"Anime 2","englishTitle":"English 2","pictureUrl":null,"mediaType":"tv","airedFrom":"2026-10-03","date":"2026-10-30","score":8.31}],"episodesPending":false}
            """,
            Json(await SeriesController(db).GetScoreHistory(1, CancellationToken.None)));
    }

    [Fact]
    public async Task TheAnimeRouteAnswersItsPoints()
    {
        using var db = CreateDb();
        await SeedAsync(db);

        var result = await AnimeController(db).GetScoreHistory(1, CancellationToken.None);

        var history = Assert.IsType<ScoreHistoryDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal([8.31, 8.33], history.Points.Select(p => p.Score));
        Assert.Empty(history.Markers);
    }

    [Fact]
    public async Task TheAnimeRouteAnswersNoPointsForAnUnknownAnimeRatherThanNotFound()
    {
        using var db = CreateDb();

        var result = await AnimeController(db).GetScoreHistory(999, CancellationToken.None);

        Assert.Empty(Assert.IsType<ScoreHistoryDto>(Assert.IsType<OkObjectResult>(result).Value).Points);
    }

    [Fact]
    public async Task TheRefreshRouteAnswersAnEmptyHistoryForAnUnknownAnimeAsTheReadDoes()
    {
        using var db = AiringRefreshTestKit.CreateDb();
        var aniList = new ScriptedAniListClient();

        var result = await AnimeController(db, ScoreHistoryRefreshTestKit.Create(db, aniList)).RefreshScoreHistory(999, CancellationToken.None);

        var history = Assert.IsType<ScoreHistoryDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Empty(history.Points);
        Assert.False(history.EpisodesPending);
        Assert.Empty(aniList.SingleLookups);
    }

    [Fact]
    public async Task TheSeriesRouteAnswersTheMainLinesPoints()
    {
        using var db = CreateDb();
        await SeedAsync(db);

        var result = await SeriesController(db).GetScoreHistory(1, CancellationToken.None);

        var history = Assert.IsType<ScoreHistoryDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal([8.31, 8.33], history.Points.Select(p => p.Score));
    }

    [Fact]
    public async Task TheSeriesRouteIsNotFoundForAnUnknownSeries()
    {
        using var db = CreateDb();

        var result = await SeriesController(db).GetScoreHistory(999, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task NeitherRouteWritesAnythingNotEvenTheEpisodeDatesItSaysAreMissing()
    {
        using var db = CreateDb();
        await SeedAsync(db);
        var before = await db.AnimeScoreRecords.CountAsync();

        var result = await AnimeController(db).GetScoreHistory(1, CancellationToken.None);
        await SeriesController(db).GetScoreHistory(1, CancellationToken.None);

        Assert.True(Assert.IsType<ScoreHistoryDto>(Assert.IsType<OkObjectResult>(result).Value).EpisodesPending);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(before, await db.AnimeScoreRecords.CountAsync());
        Assert.False(await db.AnimeAiringSyncs.AnyAsync());
        Assert.False(await db.EpisodeAirings.AnyAsync());
    }
}
