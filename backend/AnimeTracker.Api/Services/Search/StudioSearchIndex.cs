using AnimeTracker.Api.Data.Repositories;

namespace AnimeTracker.Api.Services.Search;

/// <summary>One stored studio name, as the type-ahead's studio suggestion matches it
/// (add-studio-pages design.md D9): the name exactly as MyAnimeList credits it, the name
/// normalized once (<see cref="SearchTextMatch.Normalize"/>), and how many stored anime credit
/// it.</summary>
public sealed record StudioSearchRow(string Name, string NormalizedName, int AnimeCount);

/// <summary>The type-ahead's studio suggestion: the table of stored studio names, built from
/// the search index's rows, and the one studio a query suggests.</summary>
public static class StudioSearchIndex
{
    /// <summary>Every studio name the rows credit, each once, with how many of the rows credit
    /// it. An anime crediting a name twice counts once. A blank name, or one that normalizes to
    /// nothing, can never match a query, so it is left out.</summary>
    public static List<StudioSearchRow> Tally(IEnumerable<AnimeTitleProjection> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Studios is not { } studios)
                continue;
            foreach (var name in studios.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal))
                counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        return counts
            .Select(pair => new StudioSearchRow(pair.Key, SearchTextMatch.Normalize(pair.Key), pair.Value))
            .Where(row => row.NormalizedName.Length > 0)
            .ToList();
    }

    /// <summary>The one studio a query suggests, or null: matched by the rules anime titles
    /// are matched by (starts-with ahead of contains; a quoted query only by equality), all
    /// under the app's normalization; then the one more stored anime credit; then the name,
    /// ignoring case and then exactly, so the choice is the same every time.</summary>
    public static StudioSearchRow? Best(IReadOnlyList<StudioSearchRow> studios, string term, bool exact)
    {
        var normalizedTerm = SearchTextMatch.Normalize(term);
        if (normalizedTerm.Length == 0)
            return null;

        StudioSearchRow? best = null;
        var bestBand = int.MaxValue;
        foreach (var studio in studios)
        {
            var band = BandOf(studio.NormalizedName, normalizedTerm, exact);
            if (band is not { } value)
                continue;
            if (best is null || value < bestBand || (value == bestBand && Ranks(studio, best) < 0))
            {
                best = studio;
                bestBand = value;
            }
        }
        return best;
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
