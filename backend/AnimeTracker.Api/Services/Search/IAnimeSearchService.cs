namespace AnimeTracker.Api.Services.Search;

/// <summary>Anime search: the navbar type-ahead (<see cref="SearchAsync"/>) merges
/// the local metadata cache with a live MAL search and ranks prefix matches by
/// popularity; the full search page (<see cref="SearchPageAsync"/>) is a
/// paginated, sortable view sourced from MAL's own relevance ordering.</summary>
public interface IAnimeSearchService
{
    /// <summary>Type-ahead search, answered in one of two stages (design.md D1).
    /// With <paramref name="includeLive"/> false, this is the cache-only stage:
    /// the same ranking, the same 5-row budget, and the same 2-series cap as the
    /// merged stage, drawn from stored anime and stored series only — no MAL call
    /// in the path. With it true, MAL candidates are merged in as they are
    /// today.
    ///
    /// With <paramref name="includeSeries"/> false no series row is listed, so all
    /// <paramref name="limit"/> rows are anime. The series build a merged-stage
    /// search schedules is unchanged: it never depends on what is listed.
    ///
    /// With <paramref name="includeStudios"/> true, the best-matching stored studio
    /// takes the first row, in both stages and within the same budget, ahead of the
    /// series rows (add-studio-pages design.md D9). It is false unless asked for, so a
    /// caller that doesn't ask gets exactly what it got before.</summary>
    Task<List<AnimeSearchResultDto>> SearchAsync(
        string query, int limit, bool includeLive, bool includeSeries = true, bool includeStudios = false,
        CancellationToken ct = default);

    Task<SearchPageDto> SearchPageAsync(string query, string sortKey, int offset, int limit, CancellationToken ct = default);
}
