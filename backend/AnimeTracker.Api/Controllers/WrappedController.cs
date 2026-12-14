using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Wrapped;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class WrappedController(
    IWrappedService wrappedService,
    IWrappedYearsService yearsService,
    IBroadcastLocalTimeConverter localTimeConverter) : ControllerBase
{
    /// <summary>A year's Wrapped (add-year-wrapped design.md D2): every slide's facts and
    /// songs over 20 December of the year before through 19 December. A year outside the
    /// recap's own range, its earliest year to the current one (<see cref="RecapRange"/>,
    /// one local day ahead), is refused with a 400. The current year is not refused
    /// before 20 December: when a Wrapped is offered is the client's calendar rule
    /// (design.md D3).</summary>
    [HttpGet("api/wrapped/{year:int}")]
    public async Task<IActionResult> Get(int year, CancellationToken ct)
    {
        var range = RecapRange.For(localTimeConverter.GetLocalDate(DateTimeOffset.UtcNow));
        if (!range.ContainsYear(year))
            return BadRequest(new { error = $"{year} is outside the Wrapped's range ({range.EarliestYear} to {range.LatestYear})." });

        var wrapped = await wrappedService.GetWrappedAsync(year, ct);
        return Ok(wrapped);
    }

    /// <summary>Every year that has a Wrapped, oldest first, with its anime count
    /// (design.md D3).</summary>
    [HttpGet("api/wrapped/years")]
    public async Task<IActionResult> GetYears(CancellationToken ct)
    {
        var years = await yearsService.GetYearsAsync(ct);
        return Ok(years);
    }
}
