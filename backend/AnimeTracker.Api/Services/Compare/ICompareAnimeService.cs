namespace AnimeTracker.Api.Services.Compare;

/// <summary>What the compare page asks the server (add-list-comparison design.md D1): which of
/// a list file's anime the app has stored, and, one at a time, a fetch of one it has never
/// stored or has stored without the details its stats read (add-compare-stats design.md D5).
/// Nothing else from the file reaches the server: no status, score, title or header.</summary>
public interface ICompareAnimeService
{
    /// <summary>The stored anime among <paramref name="animeIds"/> and the ids with no stored
    /// record (design.md D9). Duplicate ids are answered once. Reads only: one untracked query
    /// over the anime and the batch aired-episodes read. Throws
    /// <see cref="CompareLookupTooLargeException"/> when more than
    /// <see cref="CompareAnimeService.MaxLookupIds"/> distinct ids are asked about.</summary>
    Task<CompareAnimeLookupDto> LookupAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default);

    /// <summary>The anime's stored record, fetched from MyAnimeList first when the app has none,
    /// or has one without its details (add-compare-stats design.md D5). An anime with a
    /// full-detail fetch or stored genres makes no MyAnimeList call. The fetch shares the
    /// detail page's single-flight and asks for the season listing's fields plus genres and
    /// episode length. A never-stored anime is stored as a season listing stores it, with its
    /// genres, studios and episode length added. A stored one gains only those, and its
    /// premiere date where it has none. Neither gets a listing, relations or a series build,
    /// and neither ever counts as fully fetched. Returns null when MyAnimeList has no such
    /// anime, and throws <see cref="CompareAnimeFetchFailedException"/> for any other failure;
    /// neither stores anything.</summary>
    Task<CompareAnimeDto?> FetchAsync(int animeId, CancellationToken ct = default);
}
