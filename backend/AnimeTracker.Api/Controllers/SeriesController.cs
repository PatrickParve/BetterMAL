using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Artwork;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Tmdb;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class SeriesController(
    ISeriesService seriesService,
    IScoreHistoryService scoreHistoryService,
    SeriesListService seriesListService,
    ISeriesBulkBuildTrigger bulkBuildTrigger,
    SeriesBulkBuildProgress bulkBuildProgress,
    IArtworkSelectionService artworkSelectionService,
    IPictureRefreshService pictureRefreshService,
    ITmdbArtworkService tmdbArtwork,
    IAnimeMetadataRepository metadataRepository,
    SeriesRankService seriesRankService) : ControllerBase
{
    /// <summary>The Series page's whole-list read (add-series-browser
    /// design.md D1). Builds nothing, refreshes nothing, and makes no MAL
    /// call — every figure is computed at read time from stored members, so
    /// its cost is bounded by what is stored no matter how incomplete the
    /// store is.</summary>
    [HttpGet("api/series/list")]
    public async Task<IActionResult> GetList(CancellationToken ct) => Ok(await seriesListService.GetSeriesListAsync(ct));

    /// <summary>Series page read, resolved from any member's anime id —
    /// builds or refreshes the series first when it's missing, partial, or
    /// stale (more than 30 days old).</summary>
    [HttpGet("api/series/by-anime/{animeId:int}")]
    public async Task<IActionResult> GetByAnime(int animeId, CancellationToken ct)
    {
        try
        {
            return Ok(await seriesService.GetSeriesAsync(animeId, ct));
        }
        catch (SeriesNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Where one series stands in my series ranking — the Series page's
    /// My average order — and how many series hold a rank (add-my-rank-badges
    /// design.md D4): what the series page's badge fetches again after a change
    /// that can move it, instead of reading the series afresh. A read of stored
    /// members: it builds nothing, makes no MyAnimeList request and writes
    /// nothing. A series with no rank — no my-average, or not listed — answers a
    /// null rank with a 200.</summary>
    [HttpGet("api/series/{seriesId:int}/my-rank")]
    public async Task<IActionResult> GetMyRank(int seriesId, CancellationToken ct) =>
        Ok(await seriesRankService.GetAsync(seriesId, ranking: null, ct));

    /// <summary>A series' MAL score history: its main line's average over
    /// time, with a marker for each entry that came out while it was recorded or
    /// was already on air when it began (add-score-history-graph design.md D7,
    /// redesign-score-history design.md D3, D6). A stored-data read: it makes no
    /// MyAnimeList request, builds nothing and writes nothing.</summary>
    [HttpGet("api/series/{seriesId:int}/score-history")]
    public async Task<IActionResult> GetScoreHistory(int seriesId, CancellationToken ct)
    {
        try
        {
            return Ok(await scoreHistoryService.GetSeriesHistoryAsync(seriesId, ct));
        }
        catch (SeriesIdNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Forces recomputation with the larger (20-fetch) budget and
    /// returns the same projection the read endpoint does.</summary>
    [HttpPost("api/series/by-anime/{animeId:int}/rebuild")]
    public async Task<IActionResult> Rebuild(int animeId, CancellationToken ct)
    {
        try
        {
            return Ok(await seriesService.RebuildSeriesAsync(animeId, ct));
        }
        catch (SeriesNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPut("api/series/{seriesId:int}/title")]
    public async Task<IActionResult> SetTitle(int seriesId, [FromBody] SetSeriesTitleRequest request, CancellationToken ct)
    {
        try
        {
            var title = await artworkSelectionService.SetSeriesTitleAsync(seriesId, request.Title, ct);
            return Ok(new { title });
        }
        catch (SeriesIdNotFoundException)
        {
            return NotFound();
        }
        catch (ArtworkSelectionRejectedException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("api/series/{seriesId:int}/title")]
    public async Task<IActionResult> ResetTitle(int seriesId, CancellationToken ct)
    {
        try
        {
            var title = await artworkSelectionService.ResetSeriesTitleAsync(seriesId, ct);
            return Ok(new { title });
        }
        catch (SeriesIdNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPut("api/series/{seriesId:int}/picture")]
    public async Task<IActionResult> SetPicture(int seriesId, [FromBody] SetSeriesPictureRequest request, CancellationToken ct)
    {
        try
        {
            var pictureUrl = await artworkSelectionService.SetSeriesPictureAsync(seriesId, request.PictureUrl, ct);
            return Ok(new { pictureUrl, selectedPictureUrl = pictureUrl });
        }
        catch (SeriesIdNotFoundException)
        {
            return NotFound();
        }
        catch (ArtworkSelectionRejectedException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("api/series/{seriesId:int}/picture")]
    public async Task<IActionResult> ResetPicture(int seriesId, CancellationToken ct)
    {
        try
        {
            var selectedPictureUrl = await artworkSelectionService.ResetSeriesPictureAsync(seriesId, ct);

            // The series' displayed picture, cleared, falls back to its root
            // member's MAL picture, not the root's own displayed picture
            // (SeriesIdentity.Resolve) — the series row itself carries no
            // picture column, so the root anime (its id is the series id,
            // key-series-by-root-anime-id) is the fallback source, and its own
            // pin (if any) is deliberately bypassed (design.md D7 revision).
            var root = await metadataRepository.GetByIdAsync(seriesId, ct);
            return Ok(new { pictureUrl = root?.MalPictureUrl, selectedPictureUrl });
        }
        catch (SeriesIdNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Bounded pool backfill (design.md D6) — fetches picture sets
    /// for up to <see cref="PictureRefreshService.SeriesPictureFetchBudget"/>
    /// never-fetched, my-list main-line members of the series containing
    /// <paramref name="animeId"/>. Reports how many eligible members remain.</summary>
    [HttpPost("api/series/by-anime/{animeId:int}/pictures/refresh")]
    public async Task<IActionResult> RefreshPictures(int animeId, CancellationToken ct)
    {
        var seriesId = await seriesService.FindSeriesIdAsync(animeId, ct);
        if (seriesId is null)
            return NotFound();

        var remaining = await pictureRefreshService.RefreshSeriesMainLineAsync(
            seriesId.Value, PictureRefreshService.SeriesPictureFetchBudget, ct);
        return Ok(new { remaining });
    }

    /// <summary>Bounded TMDB follow-up fetch (design.md D10, D11) — fetches up
    /// to <see cref="TmdbArtworkService.SeriesFetchBudget"/> of the due TMDB
    /// sets of the series containing <paramref name="animeId"/>, then returns
    /// the series' TMDB pictures with how many sets are still due
    /// (<c>PendingCount</c>), which a later visit's follow-up continues with.
    /// Not limited to my list: a series' picture can be chosen for any series.
    /// The count is read back from the cache rather than taken from the
    /// fetch, so a set whose fetch failed is still counted as due. TMDB
    /// trouble never fails the action, and with no key configured nothing is
    /// fetched and nothing reads as due.</summary>
    [HttpPost("api/series/by-anime/{animeId:int}/tmdb-pictures/refresh")]
    public async Task<IActionResult> RefreshTmdbPictures(int animeId, CancellationToken ct)
    {
        var seriesId = await seriesService.FindSeriesIdAsync(animeId, ct);
        if (seriesId is null)
            return NotFound();

        await tmdbArtwork.RefreshSeriesAsync(seriesId.Value, TmdbArtworkService.SeriesFetchBudget, force: false, ct);
        return Ok(await tmdbArtwork.GetSeriesPicturesAsync(seriesId.Value, ct));
    }

    /// <summary>Kicks off the settings page's manual "build all series from my
    /// list" action: builds a series for every my-list anime that belongs to
    /// no stored series yet, or whose stored series predates the current
    /// classification rules. Runs in the background (through the same fetch
    /// budget and single-flight gate as every other build) — starts once
    /// (background-jobs "A job is started once") and the answer already
    /// reports it as running either way, so the page reads its progress from
    /// the combined status read rather than polling this endpoint.</summary>
    [HttpPost("api/series/build-all")]
    public IActionResult TriggerBulkBuild()
    {
        if (bulkBuildProgress.TryBegin())
            bulkBuildTrigger.Signal();

        return Accepted(JobDto.From(bulkBuildProgress.Snapshot));
    }
}

public class SetSeriesTitleRequest
{
    public required string Title { get; set; }
}

public class SetSeriesPictureRequest
{
    public required string PictureUrl { get; set; }
}
