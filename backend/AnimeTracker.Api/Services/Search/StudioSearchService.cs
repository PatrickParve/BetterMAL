namespace AnimeTracker.Api.Services.Search;

/// <summary>One studio in the search page's Studios mode: its name exactly as MyAnimeList
/// credits it (the studio page's key), how many stored anime credit it, and up to three
/// pictures of its most popular ones.</summary>
public record StudioSearchResultDto(string Name, int AnimeCount, IReadOnlyList<string> PictureUrls);

/// <summary>Searches studios by name (spec <c>studio-search</c>,
/// add-my-top-anime-studio-search-and-instant-games design.md D9), for the search page's Studios
/// suggestions and results alike. It reads the in-memory search index alone: it is given no
/// client, so it can ask neither MyAnimeList nor AniList anything.</summary>
public class StudioSearchService(IAnimeSearchIndex searchIndex)
{
    /// <summary>Up to <paramref name="limit"/> studios matching <paramref name="query"/>, best
    /// first. <paramref name="hideHentai"/> only changes which posters a studio brings: no
    /// studio is left out and no count changes.</summary>
    public async Task<List<StudioSearchResultDto>> SearchAsync(
        string query, int limit, bool hideHentai, CancellationToken ct = default)
    {
        var (term, exact) = SearchQuery.Parse(query);
        // A query that normalizes to nothing ("!!!") matches nothing; checked before the index
        // is read, as every search does.
        if (SearchTextMatch.Normalize(term).Length == 0)
            return [];

        return StudioSearchIndex.Matches(await searchIndex.GetStudiosAsync(ct), term, exact)
            .Take(limit)
            .Select(studio => new StudioSearchResultDto(
                studio.Name, studio.AnimeCount, hideHentai ? studio.PostersWithoutRx : studio.Posters))
            .ToList();
    }
}
