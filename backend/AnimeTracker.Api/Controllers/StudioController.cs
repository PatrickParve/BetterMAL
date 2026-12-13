using AnimeTracker.Api.Services.Studios;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Controllers;

[ApiController]
public class StudioController(
    StudioLinkResolver resolver, StudioPageService pageService, MalStudioLinkResolver malResolver) : ControllerBase
{
    // MyAnimeList's longest studio name is far shorter. A cap keeps a made-up address from
    // becoming a long database comparison.
    private const int MaxNameLength = 200;

    /// <summary>Where a studio link goes (spec <c>studio-links</c>): a 302 to the studio's
    /// own AniList page when the app can say which studio it is, otherwise to AniList's
    /// search for the name, so the link is never broken. Every studio link in the app is
    /// this one address, whether or not the studio is known yet, so a page is drawn the
    /// same way either way and never waits on AniList. A plain GET navigation, which
    /// <c>CrossSiteRequestGuard</c> leaves alone, and which nginx and the dev server
    /// already pass through under <c>/api/</c>.</summary>
    [HttpGet("api/studios/open")]
    public async Task<IActionResult> Open([FromQuery] string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            return BadRequest(new { error = "A studio name is required." });

        var aniListStudioId = await resolver.ResolveAsync(name, ct);

        // What a link leads to changes as the app learns, so no one is told to keep it.
        Response.Headers.CacheControl = "no-store";

        return Redirect(aniListStudioId is { } id
            ? $"https://anilist.co/studio/{id}"
            : $"https://anilist.co/search/studios?search={Uri.EscapeDataString(name)}");
    }

    /// <summary>Where a studio page's MyAnimeList link goes (spec <c>studio-links</c>,
    /// add-studio-pages design.md D11): a 302 to the studio's own MyAnimeList page,
    /// <c>/anime/producer/&lt;id&gt;</c>, when its id is kept or one read of a stored anime finds
    /// it, otherwise to MyAnimeList's list of studios, so the link is never broken. The same
    /// address whether or not the id is kept, so the page is drawn the same way either way and
    /// only the new tab ever waits.</summary>
    [HttpGet("api/studios/open-mal")]
    public async Task<IActionResult> OpenMal([FromQuery] string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            return BadRequest(new { error = "A studio name is required." });

        var malStudioId = await malResolver.ResolveAsync(name, ct);

        // What a link leads to changes as the app learns, so no one is told to keep it.
        Response.Headers.CacheControl = "no-store";

        return Redirect(malStudioId is { } id
            ? $"https://myanimelist.net/anime/producer/{id}"
            : "https://myanimelist.net/anime/producer");
    }

    /// <summary>A studio page's one read (spec <c>studio-pages</c>, add-studio-pages design.md
    /// D3): every stored anime crediting the name, mine marked, and my figures for the studio.
    /// From Postgres alone: nothing is written, and neither MyAnimeList nor AniList is asked.
    /// The name rides in the query, as <see cref="Open"/>'s does, so a name with a slash or a
    /// plus sign reaches the read as it is.</summary>
    [HttpGet("api/studios/page")]
    public async Task<IActionResult> Page([FromQuery] string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            return BadRequest(new { error = "A studio name is required." });

        return Ok(await pageService.GetAsync(name, ct));
    }

    /// <summary>The studio page's Top studios overlay (spec <c>studio-pages</c>, add-studio-pages
    /// design.md D12): every studio of the profile's Top studios with its places in the Most
    /// watched, Highest rated and Time spent orders and the time I spent on its anime. Read when
    /// the overlay opens, from Postgres alone, like the page's own read.</summary>
    [HttpGet("api/studios/ranking")]
    public async Task<IActionResult> Ranking(CancellationToken ct) =>
        Ok(await pageService.GetRankingAsync(ct));
}
