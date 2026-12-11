using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

/// <summary>Timeline (add-timeline-game design.md D8). The game runs on the server, so
/// the order on screen is sent at the check and the real order comes back; no start
/// date is in any response before then. Every route reads or writes stored data only
/// and makes no MyAnimeList or AniList request; the two GET routes write nothing.
/// Failures map as the design lists them: 400 for settings or an order that can't be
/// right, 404 for a game no longer in progress, and 409 for settings that can't give a
/// game.</summary>
[ApiController]
public class TimelineController(ITimelineService service) : ControllerBase
{
    /// <summary>The game in progress with its cards in the order dealt, the release
    /// years to offer, and two posters for the Games tile. One read serves both pages.
    /// <c>hideHentai</c> shapes the years and posters, not a game already started.</summary>
    [HttpGet("api/games/timeline")]
    public async Task<IActionResult> GetState([FromQuery] bool hideHentai = false, CancellationToken ct = default) =>
        Ok(await service.GetStateAsync(hideHentai, ct));

    /// <summary>How many anime some settings leave and whether they can give a game,
    /// for the setup screen's count. <c>types</c> repeats once per type, as in the
    /// other games' pool reads; none means every type. <c>list</c> is <c>All</c>,
    /// <c>OnlyMyList</c> or <c>NotOnMyList</c>.</summary>
    [HttpGet("api/games/timeline/pool")]
    public async Task<IActionResult> GetPool(
        [FromQuery] int? yearFrom,
        [FromQuery] int? yearTo,
        [FromQuery] string[]? types,
        [FromQuery] GameListScope list = GameListScope.All,
        [FromQuery] bool hideHentai = false,
        CancellationToken ct = default)
    {
        var settings = new GameSettings(yearFrom, yearTo, types?.ToList(), list, hideHentai);
        try
        {
            return Ok(await service.GetPoolAsync(settings, ct));
        }
        catch (GameSettingsException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Deals five anime and starts a game, replacing any game in progress.
    /// 400 for settings that can't describe a game; 409 when they can't give five
    /// anime under every rule.</summary>
    [HttpPost("api/games/timeline/runs")]
    public async Task<IActionResult> Start([FromBody] GameSettings settings, CancellationToken ct = default)
    {
        try
        {
            return Ok(await service.StartAsync(settings, ct));
        }
        catch (GameSettingsException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (TimelineNotPlayableException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    /// <summary>Checks the order on screen, <c>{ order }</c> earliest first, and ends
    /// the game, answering with the real order, the dates and how many were in the
    /// right place. 404 for a game no longer in progress, including one another check
    /// ended first; 400 for an order that isn't the game's five, which leaves the game
    /// as it was.</summary>
    [HttpPost("api/games/timeline/runs/{id:int}/check")]
    public async Task<IActionResult> Check(int id, [FromBody] TimelineCheckRequest request, CancellationToken ct = default)
    {
        try
        {
            return Ok(await service.CheckAsync(id, request.Order ?? [], ct));
        }
        catch (TimelineRunNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (TimelineOrderMismatchException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Ends the game without checking it and reveals nothing: 204. 404 for a
    /// game no longer in progress.</summary>
    [HttpPost("api/games/timeline/runs/{id:int}/end")]
    public async Task<IActionResult> End(int id, CancellationToken ct = default)
    {
        try
        {
            await service.EndAsync(id, ct);
            return NoContent();
        }
        catch (TimelineRunNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }
}
