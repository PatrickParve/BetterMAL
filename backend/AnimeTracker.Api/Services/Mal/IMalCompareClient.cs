using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>The one read only the compare page makes of MyAnimeList (add-list-comparison
/// design.md D8), kept apart from <see cref="IMalClient"/> because nothing else asks for it,
/// as <see cref="IMalSetupClient"/> is. It can only ask for the lean listing fields, so the
/// page's fetch can never turn into a full-detail one.</summary>
public interface IMalCompareClient
{
    /// <summary>One anime with exactly the fields a season listing asks for
    /// (<c>DefaultAnimeFields</c>), client-id authenticated, so it needs no MyAnimeList login.
    /// Returns null when MyAnimeList answers 404, meaning it has no anime with that id; every
    /// other failure throws, as every other read does.</summary>
    Task<MalAnimeNode?> GetLeanAnimeAsync(int animeId, CancellationToken ct = default);
}
