using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Wrapped;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class WrappedController(
    IWrappedService wrappedService,
    IWrappedStoryService storyService,
    IWrappedYearsService yearsService,
    IBroadcastLocalTimeConverter localTimeConverter,
    TimeProvider? clock = null) : ControllerBase
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // The app's own local date, the one the Wrapped's period follows, not the server's UTC date.
    private DateOnly LocalToday => localTimeConverter.GetLocalDate(_clock.GetUtcNow());

    /// <summary>A year's Wrapped (add-year-wrapped design.md D2): every slide's facts and
    /// songs over 20 December of the year before through 19 December. A year whose Wrapped may
    /// not be opened is refused (<see cref="Refusal"/>).</summary>
    [HttpGet("api/wrapped/{year:int}")]
    public async Task<IActionResult> Get(int year, CancellationToken ct) =>
        Refusal(year) ?? Ok(await wrappedService.GetWrappedAsync(year, ct));

    /// <summary>What a year's Wrapped tells (redesign-wrapped-data design.md D1): its facts,
    /// favourites, pictures and songs over the same period, for the same years. From stored
    /// data alone, so it never waits on another service. <paramref name="hideScores"/> is the
    /// app's own score-visibility setting, and hides when left out, as that does.</summary>
    [HttpGet("api/wrapped/{year:int}/story")]
    public async Task<IActionResult> GetStory(
        int year, [FromQuery] bool hideScores = true, CancellationToken ct = default) =>
        Refusal(year) ?? Ok(await storyService.GetStoryAsync(year, hideScores, ct));

    /// <summary>The follow-up of a story whose <c>PicturesToFetch</c> isn't zero (design.md
    /// D10): fetches the TMDB sets it could use that were never fetched, and answers how many
    /// remain. The story asked for again gives their pictures. Told with the same
    /// <paramref name="hideScores"/> as the story, since that decides its hottest take and so
    /// one of the anime it needs pictures of. TMDB trouble never fails it: what couldn't be
    /// fetched simply remains.</summary>
    [HttpPost("api/wrapped/{year:int}/pictures")]
    public async Task<IActionResult> FetchPictures(
        int year, [FromQuery] bool hideScores = true, CancellationToken ct = default) =>
        Refusal(year) ?? Ok(new { remaining = await storyService.FetchPicturesAsync(year, hideScores, ct) });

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

    /// <summary>The 400 for a year whose Wrapped may not be opened, null for one that may. A
    /// year outside the recap's own range, its earliest year to the current one
    /// (<see cref="RecapRange"/>, one local day ahead), is refused, and so is one whose Wrapped
    /// isn't available yet, which is the current year before 20 December and any later one
    /// (<see cref="RecapPeriod.WrappedAvailable"/>, make-wrapped-a-full-screen-page design.md
    /// D2). It is the server's own date rule, so a device clock that is ahead cannot open an
    /// unfinished year.</summary>
    private IActionResult? Refusal(int year)
    {
        var localToday = LocalToday;
        var range = RecapRange.For(localToday);
        if (!range.ContainsYear(year))
            return BadRequest(new { error = $"{year} is outside the Wrapped's range ({range.EarliestYear} to {range.LatestYear})." });

        return RecapPeriod.WrappedAvailable(year, localToday)
            ? null
            : BadRequest(new { error = $"The {year} Wrapped isn't available yet." });
    }
}
