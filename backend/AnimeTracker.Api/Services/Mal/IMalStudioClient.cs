using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>The one read a studio's MyAnimeList link makes when the app has kept no id for the
/// studio (add-studio-pages design.md D11). Kept apart from <see cref="IMalClient"/>, as
/// <see cref="IMalCompareClient"/> is, so nothing else can ask for it and <see cref="IMalClient"/>'s
/// many test fakes stay as they are. It can only ask for an anime's studios.</summary>
public interface IMalStudioClient
{
    /// <summary>One anime with its <c>studios</c> field alone, each studio with its id and name.
    /// Client-id authenticated, so it needs no MyAnimeList login. Returns null when MyAnimeList
    /// answers 404, meaning it has no anime with that id; every other failure throws, as every
    /// other read does.</summary>
    Task<MalAnimeNode?> GetAnimeStudiosAsync(int animeId, CancellationToken ct = default);
}
