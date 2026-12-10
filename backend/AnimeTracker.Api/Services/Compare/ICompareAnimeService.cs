namespace AnimeTracker.Api.Services.Compare;

/// <summary>What the compare page asks the server (add-list-comparison design.md D1): which of
/// a list file's anime the app has stored, and, one at a time, a lean fetch of one it has never
/// stored. Nothing else from the file reaches the server: no status, score, title or header.</summary>
public interface ICompareAnimeService
{
    /// <summary>The stored anime among <paramref name="animeIds"/> and the ids with no stored
    /// record (design.md D9). Duplicate ids are answered once. Reads only: one untracked query
    /// over the anime and the batch aired-episodes read. Throws
    /// <see cref="CompareLookupTooLargeException"/> when more than
    /// <see cref="CompareAnimeService.MaxLookupIds"/> distinct ids are asked about.</summary>
    Task<CompareAnimeLookupDto> LookupAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default);

    /// <summary>The anime's stored record, fetching it lean from MyAnimeList first when the app
    /// has none (design.md D8). An anime with any stored record makes no MyAnimeList call. The
    /// fetch shares the detail page's single-flight and stores the row a season listing would:
    /// no listing, no relations, no series build, and never counted as fully fetched. Returns
    /// null when MyAnimeList has no such anime, and throws
    /// <see cref="CompareAnimeFetchFailedException"/> for any other failure; neither stores
    /// anything.</summary>
    Task<CompareAnimeDto?> FetchAsync(int animeId, CancellationToken ct = default);
}
