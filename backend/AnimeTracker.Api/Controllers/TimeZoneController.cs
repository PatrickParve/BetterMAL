using AnimeTracker.Api.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

public record FirstTimeZoneRequest(string? Zone);

public record TimeZoneRequest(string? Zone, bool AllDays = false);

/// <summary>Saves the app's time zone (spec `app-time-zone`). Both routes answer with the time
/// zone as it then stands, the block both status reads carry
/// (add-time-zone-setting-and-fix-dates design D6), and with <c>400</c> for a name the system
/// doesn't know.</summary>
[ApiController]
public class TimeZoneController(AppTimeZone appTimeZone) : ControllerBase
{
    /// <summary>Saves the browser's zone while none is saved, and changes nothing once one is, so
    /// opening a page never replaces it (design D7). A request of its own because it is the one
    /// <c>SetupRequestGate</c> lets through.</summary>
    [HttpPost("api/time-zone/first")]
    public async Task<IActionResult> SaveFirst([FromBody] FirstTimeZoneRequest? request) =>
        Answer(await appTimeZone.SaveFirstAsync(request?.Zone), request?.Zone);

    /// <summary>Sets the zone from Settings, from now on, or for past days too with
    /// <c>allDays</c> (design D4).</summary>
    [HttpPut("api/time-zone")]
    public async Task<IActionResult> Set([FromBody] TimeZoneRequest? request) =>
        Answer(await appTimeZone.SetAsync(request?.Zone, request?.AllDays ?? false), request?.Zone);

    private IActionResult Answer(bool known, string? zone) =>
        known ? Ok(appTimeZone.Read()) : BadRequest(new { error = $"Unknown time zone '{zone}'." });
}
