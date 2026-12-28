namespace AnimeTracker.Api.Services.Airing.AniList;

/// <summary>One AniList entry for a MyAnimeList id, as far as joining needs it: the
/// episode total AniList states for it (null when it states none) and the AniList ids
/// it names as its prequels and sequels.</summary>
public record AniListPartCandidate(
    int AniListId, int? Episodes, IReadOnlyList<int> PrequelIds, IReadOnlyList<int> SequelIds);

/// <summary>AniList splits some anime that MyAnimeList holds as one into several
/// entries. This says which of the entries for one MyAnimeList id make up the anime,
/// and how their episodes are numbered as one run. It asks nothing of AniList or of
/// the database.</summary>
public static class AniListParts
{
    /// <summary>The parts, first to last. Starting from the lowest AniList id,
    /// prequel and sequel links between these entries are followed both ways, and a
    /// link counts when either side has it. Where a step could go two ways, the lowest
    /// id is taken. An entry that isn't reached this way isn't part of the anime, and
    /// neither is one after a part with no total, since its episodes couldn't be
    /// numbered.</summary>
    public static IReadOnlyList<AniListPartCandidate> Join(IReadOnlyCollection<AniListPartCandidate> entries)
    {
        if (entries.Count == 0)
            return [];

        var byId = entries.ToDictionary(e => e.AniListId);

        // Each link as "After is the sequel of Before", whichever of the two says so.
        var links = entries
            .SelectMany(e => e.SequelIds.Select(after => (Before: e.AniListId, After: after))
                .Concat(e.PrequelIds.Select(before => (Before: before, After: e.AniListId))))
            .Where(l => byId.ContainsKey(l.Before) && byId.ContainsKey(l.After))
            .ToList();

        var chain = new List<int> { byId.Keys.Min() };

        // The lowest of these ids that isn't in the chain yet, or null.
        int? Lowest(IEnumerable<int> ids) => ids.Where(id => !chain.Contains(id)).Select(id => (int?)id).Min();

        // Sequels first: where the links go round in a circle, the start then stays first.
        while (Lowest(links.Where(l => l.Before == chain[^1]).Select(l => l.After)) is { } next)
            chain.Add(next);
        while (Lowest(links.Where(l => l.After == chain[0]).Select(l => l.Before)) is { } previous)
            chain.Insert(0, previous);

        var parts = chain.Select(id => byId[id]).ToList();
        var unknownLength = parts.FindIndex(p => p.Episodes is null);
        return unknownLength < 0 ? parts : parts.Take(unknownLength + 1).ToList();
    }

    /// <summary>The parts' episodes as one run, the parts given first to last. Each
    /// part's are numbered after all episodes of the parts before it, by the totals
    /// AniList states for those. A part whose lowest number is already above that
    /// continues the count itself and keeps its numbers. Nothing after a part with no
    /// total is numbered. Where two parts still claim one number, the earlier part
    /// keeps it, because only one row can be stored for an episode.</summary>
    public static IReadOnlyList<AniListEpisode> Number(
        IReadOnlyList<(int? TotalEpisodes, IReadOnlyList<AniListEpisode> Episodes)> parts)
    {
        var run = new List<AniListEpisode>();
        var before = 0;
        foreach (var (total, episodes) in parts)
        {
            var offset = episodes.Count > 0 && episodes.Min(e => e.Episode) > before ? 0 : before;
            run.AddRange(episodes.Select(e => e with { Episode = e.Episode + offset }));

            if (total is not { } length)
                break;
            before += length;
        }

        return run.DistinctBy(e => e.Episode).ToList();
    }
}
