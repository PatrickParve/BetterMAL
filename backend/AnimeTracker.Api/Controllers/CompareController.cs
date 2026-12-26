using AnimeTracker.Api.Services.Compare;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

public record CompareLookupRequest(IReadOnlyList<int>? AnimeIds);

/// <summary>A class and not a record: at Trace level ASP.NET logs an action's arguments as their
/// <c>ToString()</c>, and a record's holds its values (compare-with-a-mal-user design.md
/// D6).</summary>
public class CompareMalListRequest
{
    public string? UserName { get; set; }
}

/// <summary>The compare page's three requests. The page reads a list file itself, and all it
/// sends here of one is anime ids (add-list-comparison design.md D1, D8, D9). A MyAnimeList user's
/// list is read here by user name, since a page can't ask MyAnimeList itself
/// (compare-with-a-mal-user design.md D1).</summary>
[ApiController]
public class CompareController(ICompareAnimeService compareService, ICompareMalListService malListService) : ControllerBase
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

    /// <summary>A MyAnimeList user's public list, read whole. POST because the name goes in the
    /// body: in an address it would land in nginx's log. 400 when it can't be a user name, 404
    /// when MyAnimeList has no such user, 403 when the list is private, 502 when MyAnimeList
    /// failed, took too long or gave something unusable, each with the sentence the page
    /// shows.</summary>
    [HttpPost("api/compare/mal-list")]
    public async Task<IActionResult> MalList([FromBody] CompareMalListRequest? request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request?.UserName))
            return BadRequest(new { error = "userName is required." });

        var result = await malListService.ReadAsync(request.UserName, ct);
        if (result is CompareMalListResult.Refused refused)
        {
            return StatusCode(refused.Why switch
            {
                CompareMalListRefusal.NotAName => StatusCodes.Status400BadRequest,
                CompareMalListRefusal.NoSuchUser => StatusCodes.Status404NotFound,
                CompareMalListRefusal.Private => StatusCodes.Status403Forbidden,
                _ => StatusCodes.Status502BadGateway,
            }, new { error = refused.Error });
        }

        // Keeps nginx from spooling a long list to a temporary file on its way through.
        Response.Headers["X-Accel-Buffering"] = "no";
        return Ok(((CompareMalListResult.Listed)result).List);
    }
}
