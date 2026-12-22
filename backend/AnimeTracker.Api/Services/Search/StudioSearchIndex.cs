using AnimeTracker.Api.Data.Repositories;

namespace AnimeTracker.Api.Services.Search;

/// <summary>One stored studio name, as every studio search matches it (add-studio-pages
/// design.md D9): the name exactly as MyAnimeList credits it, the name normalized once
/// (<see cref="SearchTextMatch.Normalize"/>), and how many stored anime credit it.
/// <see cref="Posters"/> are the pictures of its most popular anime, up to three, and
/// <see cref="PostersWithoutRx"/> the same with anime rated Rx passed over, for Hide NSFW
/// (add-my-top-anime-studio-search-and-instant-games design.md D8). The number of anime counts
/// them all either way.</summary>
public sealed record StudioSearchRow(
    string Name, string NormalizedName, int AnimeCount,
    IReadOnlyList<string> Posters, IReadOnlyList<string> PostersWithoutRx);

/// <summary>Searching studios by name: the table of stored studio names, built from the search
/// index's rows, and the studios a query matches in their one order. The type-ahead's studio
/// suggestion is the first of them.</summary>
public static class StudioSearchIndex
{
    private const string HentaiRating = "rx";

    // How many posters a studio's card in the search results shows.
    private const int PosterCount = 3;

    private sealed class Entry
    {
        public int Count;
        public readonly List<string> Posters = new(PosterCount);
        public readonly List<string> PostersWithoutRx = new(PosterCount);
    }

    /// <summary>Every studio name the rows credit, each once, with how many of the rows credit
    /// it and the pictures of the most popular of them. An anime crediting a name twice counts
    /// once. A blank name, or one that normalizes to nothing, can never match a query, so it is
    /// left out.</summary>
    public static List<StudioSearchRow> Tally(IEnumerable<AnimeTitleProjection> rows)
    {
        var studios = new Dictionary<string, Entry>(StringComparer.Ordinal);
        // Most popular first, so a studio's posters are the first pictures it meets. An unranked
        // anime comes last, and the id settles the rest, so the choice is the same every time.
        var bestKnownFirst = rows
            .Where(row => row.Studios is { Count: > 0 })
            .OrderBy(row => SearchTextMatch.PopularityKey(row.PopularityRank))
            .ThenBy(row => row.Id);
        foreach (var row in bestKnownFirst)
        {
            foreach (var name in row.Studios!.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal))
            {
                if (!studios.TryGetValue(name, out var entry))
                    studios[name] = entry = new Entry();
                entry.Count++;

                if (string.IsNullOrWhiteSpace(row.PictureUrl))
                    continue;
                if (entry.Posters.Count < PosterCount)
                    entry.Posters.Add(row.PictureUrl);
                if (entry.PostersWithoutRx.Count < PosterCount && row.Rating != HentaiRating)
                    entry.PostersWithoutRx.Add(row.PictureUrl);
            }
        }

        return studios
            .Select(pair => new StudioSearchRow(
                pair.Key, SearchTextMatch.Normalize(pair.Key), pair.Value.Count, pair.Value.Posters, pair.Value.PostersWithoutRx))
            .Where(row => row.NormalizedName.Length > 0)
            .ToList();
    }

    /// <summary>The one studio a query suggests among anime, or null: the first of
    /// <see cref="Matches"/>, so the suggestion and the Studios results can't disagree.</summary>
    public static StudioSearchRow? Best(IReadOnlyList<StudioSearchRow> studios, string term, bool exact) =>
        Matches(studios, term, exact).FirstOrDefault();

    /// <summary>Every studio a query matches, by the rules anime titles are matched by
    /// (starts-with ahead of contains; a quoted query only by equality), all under the app's
    /// normalization; then the one more stored anime credit; then the name, ignoring case and
    /// then exactly, so the order is the same every time (spec <c>studio-search</c>, "Studio
    /// matches come in one order").</summary>
    public static List<StudioSearchRow> Matches(IReadOnlyList<StudioSearchRow> studios, string term, bool exact)
    {
        var normalizedTerm = SearchTextMatch.Normalize(term);
        if (normalizedTerm.Length == 0)
            return [];

        var matches = new List<(int Band, StudioSearchRow Studio)>();
        foreach (var studio in studios)
        {
            if (BandOf(studio.NormalizedName, normalizedTerm, exact) is { } band)
                matches.Add((band, studio));
        }

        matches.Sort((a, b) => a.Band != b.Band ? a.Band.CompareTo(b.Band) : Ranks(a.Studio, b.Studio));
        return matches.ConvertAll(match => match.Studio);
    }

    // 0 for a starts-with (or, quoted, an equal) name, 1 for one that only contains the term.
    private static int? BandOf(string normalizedName, string normalizedTerm, bool exact)
    {
        if (exact)
            return SearchTextMatch.EqualsPrenormalized(normalizedName, normalizedTerm) ? 0 : null;
        if (SearchTextMatch.StartsWithPrenormalized(normalizedName, normalizedTerm))
            return 0;
        if (SearchTextMatch.ContainsPrenormalized(normalizedName, normalizedTerm))
            return 1;
        return null;
    }

    // Within one band: more stored anime first, then the name ignoring case, then exactly.
    private static int Ranks(StudioSearchRow a, StudioSearchRow b)
    {
        if (a.AnimeCount != b.AnimeCount)
            return a.AnimeCount > b.AnimeCount ? -1 : 1;
        var ignoringCase = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return ignoringCase != 0 ? ignoringCase : string.CompareOrdinal(a.Name, b.Name);
    }
}
