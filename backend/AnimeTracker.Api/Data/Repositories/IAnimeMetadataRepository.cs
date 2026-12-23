using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Data.Repositories;

/// <summary>Read-only access to cached anime metadata. Backs every page read —
/// never call the MAL client on a render path.</summary>
public interface IAnimeMetadataRepository
{
    Task<AnimeMetadata?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<List<AnimeMetadata>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Lightweight title/picture projection for the type-ahead search's
    /// local-cache stage — avoids loading full metadata rows just to match titles.
    /// It carries each anime's studios and rating too, from which studios are
    /// searched and their posters chosen (add-studio-pages design.md D9,
    /// add-my-top-anime-studio-search-and-instant-games design.md D8).</summary>
    Task<List<AnimeTitleProjection>> GetSearchIndexAsync(CancellationToken ct = default);

    /// <summary>Same rows as <see cref="GetSearchIndexAsync"/>, widened with the
    /// fields a search results card renders (design.md D7), for the results
    /// page's fallback when the live MAL search fails.</summary>
    Task<List<AnimeSearchFallbackProjection>> GetSearchFallbackIndexAsync(CancellationToken ct = default);

    /// <summary>Every picture MyAnimeList publishes of each of the given anime, in its order.
    /// An anime they were never fetched for is absent. For a year's Wrapped
    /// (redesign-wrapped-data design.md D3): the list's own read leaves them out, since no
    /// page that shows the whole list uses them.</summary>
    async Task<Dictionary<int, List<string>>> GetPictureUrlsAsync(
        IReadOnlyCollection<int> animeIds, CancellationToken ct = default) =>
        (await GetAllAsync(ct))
            .Where(a => animeIds.Contains(a.Id) && a.PictureUrls is not null)
            .ToDictionary(a => a.Id, a => a.PictureUrls!);
}

/// <summary><see cref="Studios"/> is the stored list as it is (null when never given). It is a
/// list, so two projections of one row compare equal only as the same instance; compare its
/// contents, not the records.</summary>
public record AnimeTitleProjection(
    int Id, string Title, string? EnglishTitle, string? PictureUrl, int? PopularityRank, List<string>? Studios = null,
    string? Rating = null);

public record AnimeSearchFallbackProjection(
    int Id, string Title, string? EnglishTitle, string? PictureUrl, int? PopularityRank,
    string? MediaType, int? TotalEpisodes, double? MalScore);
