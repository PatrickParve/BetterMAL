using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Studios;

/// <summary>Top studios with my time on each (add-studio-pages design.md D12): the one list the
/// profile's Top studios and a studio page's Top studios overlay both draw, so the two can never
/// list, figure or order a studio differently. Pure: it takes my whole list and my ranking.</summary>
public static class StudioRanking
{
    /// <summary>Every studio of the profile's Top studios, in its Most watched order: its
    /// <c>TasteStatsBuilder.Studios</c> figures and posters, plus the time I spent on its anime
    /// and its place in the Time spent order (null with no time).</summary>
    public static List<StudioRankingRowDto> Rows(List<UserAnimeEntry> entries, AnimeRankingSnapshot rankingSnapshot)
    {
        var studios = TopStudios(entries, rankingSnapshot);
        var seconds = SecondsByStudio(entries);
        var timeRanks = TimeRanks(studios, seconds);

        return studios
            .Select(s => new StudioRankingRowDto(
                s.Name, s.AnimeCount, s.ScoredCount, s.WeightedScore, s.CountRank, s.ScoreRank,
                seconds.GetValueOrDefault(s.Name),
                timeRanks.TryGetValue(s.Name, out var timeRank) ? timeRank : null,
                s.Posters))
            .ToList();
    }

    /// <summary>The profile's Top studios: its builder, its counted set (every entry but Plan to
    /// watch) and the whole list's mean.</summary>
    internal static List<TasteStudioDto> TopStudios(List<UserAnimeEntry> entries, AnimeRankingSnapshot rankingSnapshot) =>
        TasteStatsBuilder.Studios(
            entries.Where(e => e.Status != WatchStatus.PlanToWatch).ToList(),
            RecapRankingBuilder.ScoredMean(entries),
            rankingSnapshot);

    /// <summary>My time on each studio: every entry crediting it, whatever its status, valued as
    /// the profile's Days values an entry, an entry counted once however often its anime names
    /// the studio. A studio page's Time spent figure is the same count for one name.</summary>
    internal static Dictionary<string, long> SecondsByStudio(IEnumerable<UserAnimeEntry> entries)
    {
        var seconds = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Anime.Studios is not { } studios)
                continue;
            var entrySeconds = WatchMath.EntrySeconds(entry);
            foreach (var studio in studios.Distinct(StringComparer.Ordinal))
                seconds[studio] = seconds.GetValueOrDefault(studio) + entrySeconds;
        }
        return seconds;
    }

    /// <summary>The Time spent order (design.md D12): the studios of Top studios that I have spent
    /// time on, most time first, equal times in the Most watched order (which ends on the name),
    /// so the order is the same on every load. A studio with no time has no place in it, as a
    /// studio with nothing scored has none in Highest rated.</summary>
    internal static Dictionary<string, int> TimeRanks(IReadOnlyList<TasteStudioDto> studios, IReadOnlyDictionary<string, long> seconds) =>
        studios
            .Select(s => (s.Name, s.CountRank, Seconds: seconds.GetValueOrDefault(s.Name)))
            .Where(s => s.Seconds > 0)
            .OrderByDescending(s => s.Seconds)
            .ThenBy(s => s.CountRank)
            .Select((s, index) => (s.Name, Rank: index + 1))
            .ToDictionary(s => s.Name, s => s.Rank, StringComparer.Ordinal);
}
