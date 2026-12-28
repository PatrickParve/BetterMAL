using AnimeTracker.Api.Services.Entries;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class EntriesController(IUserAnimeEntryEditService editService) : ControllerBase
{
    /// <summary>Partial edit of a list entry (episode count, status, score,
    /// rewatch count). Creates the entry if the anime isn't in my list yet.</summary>
    [HttpPatch("api/anime/{animeId:int}/entry")]
    public async Task<IActionResult> UpdateEntry(int animeId, [FromBody] UserAnimeEntryEditRequest request, CancellationToken ct)
    {
        try
        {
            var result = await editService.UpdateEntryAsync(animeId, request, ct);
            return Ok(result);
        }
        catch (AnimeNotFoundException)
        {
            return NotFound();
        }
        catch (EntryEditRejectedException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>What raising the entry's count would make it: Watching, or
    /// Rewatching for a rewatch I had set aside, which only the activity log may
    /// know. The pages ask before they show or ask something that depends on it.
    /// A read of stored data: no outside call, nothing written.</summary>
    [HttpGet("api/anime/{animeId:int}/entry/resume")]
    public async Task<IActionResult> GetResume(int animeId, CancellationToken ct)
    {
        try
        {
            return Ok(await editService.GetResumeAsync(animeId, ct));
        }
        catch (Exception ex) when (ex is AnimeNotFoundException or EntryNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Removes the anime from my list — locally at once, and from
    /// MAL durably in the background.</summary>
    [HttpDelete("api/anime/{animeId:int}/entry")]
    public async Task<IActionResult> DeleteEntry(int animeId, CancellationToken ct)
    {
        try
        {
            await editService.RemoveEntryAsync(animeId, ct);
            return NoContent();
        }
        catch (EntryNotFoundException)
        {
            return NotFound();
        }
    }
}
