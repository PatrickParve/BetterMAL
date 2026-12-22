using AnimeTracker.Api.Services.Search;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

/// <summary>The search page's Studios mode (spec <c>studio-search</c>). One read-only route over
/// the stored studio names, apart from <see cref="StudioController"/> so that a search is never
/// handed the clients a studio's outside links need.</summary>
[ApiController]
public class StudioSearchController(StudioSearchService searchService) : ControllerBase
{
    private const int DefaultLimit = 5;

    // As the OP/ED search: a broad query ("studio" matches 186, "a" 518) shows the first 200.
    private const int MaxLimit = 200;

    /// <summary>Studios matching <paramref name="q"/>, best first. The type-ahead asks for the
    /// default 5 and the results page for 200.</summary>
    [HttpGet("api/studios/search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q, [FromQuery] int limit = DefaultLimit, [FromQuery] bool hideHentai = false,
        CancellationToken ct = default) =>
        Ok(await searchService.SearchAsync(q ?? "", Math.Clamp(limit, 1, MaxLimit), hideHentai, ct));
}
