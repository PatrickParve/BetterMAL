using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>The one read only the compare page makes of MyAnimeList (add-list-comparison
/// design.md D8), kept apart from <see cref="IMalClient"/> because nothing else asks for it,
/// as <see cref="IMalSetupClient"/> is. It can only ask for the lean listing fields plus
/// genres and episode length (add-compare-stats design.md D5), so the page's fetch can never
/// turn into a full-detail one.</summary>
public interface IMalCompareClient
{
    /// <summary>One anime with exactly the fields a season listing asks for
    /// (<c>DefaultAnimeFields</c>), plus <c>genres</c> and <c>average_episode_duration</c>
    /// for the compare page's stats. Studios and the start date are already among the
    /// listing's fields. Client-id authenticated, so it needs no MyAnimeList login. Returns
    /// null when MyAnimeList answers 404, meaning it has no anime with that id; every other
    /// failure throws, as every other read does.</summary>
    Task<MalAnimeNode?> GetCompareAnimeAsync(int animeId, CancellationToken ct = default);
}
