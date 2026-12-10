using AnimeTracker.Api.Services.Compare;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

public record CompareLookupRequest(IReadOnlyList<int>? AnimeIds);

/// <summary>The compare page's two requests (add-list-comparison design.md D1, D8, D9). The
/// page reads the list file itself; all it sends here is anime ids.</summary>
[ApiController]
public class CompareController(ICompareAnimeService compareService) : ControllerBase
{
    /// <summary>Which of a file's anime are stored, and what a card shows for each. POST
    /// although it only reads, because a file's ids can run past what a URL holds; it has no
    /// side effect and can be repeated freely. 400 for a missing body or too many ids.</summary>
    [HttpPost("api/compare/anime")]
    public async Task<IActionResult> Lookup([FromBody] CompareLookupRequest? request, CancellationToken ct)
    {
        if (request?.AnimeIds is null)
            return BadRequest(new { error = "animeIds is required." });

        try
        {
            return Ok(await compareService.LookupAsync(request.AnimeIds, ct));
        }
        catch (CompareLookupTooLargeException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>One anime the app has never stored, fetched lean from MyAnimeList and stored;
    /// an anime already stored is answered with no MyAnimeList call. 404 when MyAnimeList has
    /// no such anime, 502 with the reason for any other failure; neither stores anything.</summary>
    [HttpPost("api/compare/anime/{id:int}/fetch")]
    public async Task<IActionResult> Fetch(int id, CancellationToken ct)
    {
        try
        {
            var anime = await compareService.FetchAsync(id, ct);
            return anime is null
                ? NotFound(new { error = "MyAnimeList has no such anime." })
                : Ok(anime);
        }
        catch (CompareAnimeFetchFailedException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }
}
