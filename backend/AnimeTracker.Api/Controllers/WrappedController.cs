using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Wrapped;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class WrappedController(
    IWrappedService wrappedService,
    IWrappedYearsService yearsService,
    IBroadcastLocalTimeConverter localTimeConverter,
    TimeProvider? clock = null) : ControllerBase
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // The app's own local date, the one the Wrapped's period follows, not the server's UTC date.
    private DateOnly LocalToday => localTimeConverter.GetLocalDate(_clock.GetUtcNow());

    /// <summary>A year's Wrapped (add-year-wrapped design.md D2): every slide's facts and
    /// songs over 20 December of the year before through 19 December. A year outside the
    /// recap's own range, its earliest year to the current one (<see cref="RecapRange"/>,
    /// one local day ahead), is refused with a 400, and so is a year whose Wrapped isn't
    /// available yet, which is the current year before 20 December and any later one
    /// (<see cref="RecapPeriod.WrappedAvailable"/>, make-wrapped-a-full-screen-page design.md
    /// D2). The refusal is the server's own date rule, so a device clock that is ahead
    /// cannot open an unfinished year.</summary>
    [HttpGet("api/wrapped/{year:int}")]
    public async Task<IActionResult> Get(int year, CancellationToken ct)
    {
        var localToday = LocalToday;
        var range = RecapRange.For(localToday);
        if (!range.ContainsYear(year))
            return BadRequest(new { error = $"{year} is outside the Wrapped's range ({range.EarliestYear} to {range.LatestYear})." });

        if (!RecapPeriod.WrappedAvailable(year, localToday))
            return BadRequest(new { error = $"The {year} Wrapped isn't available yet." });

        var wrapped = await wrappedService.GetWrappedAsync(year, ct);
        return Ok(wrapped);
    }

    /// <summary>Every year that has a Wrapped and may be opened, oldest first, with its
    /// anime count (design.md D3). A year whose Wrapped isn't available yet is left out
    /// here, in the controller, so <see cref="IWrappedYearsService"/> still counts every
    /// year with entries.</summary>
    [HttpGet("api/wrapped/years")]
    public async Task<IActionResult> GetYears(CancellationToken ct)
    {
        var localToday = LocalToday;
        var years = await yearsService.GetYearsAsync(ct);
        return Ok(years.Where(y => RecapPeriod.WrappedAvailable(y.Year, localToday)).ToList());
    }
}
