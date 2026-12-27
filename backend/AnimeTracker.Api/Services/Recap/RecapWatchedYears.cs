using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Recap;

/// <summary>How many anime each year holds under What I watched, for the recap's picker and
/// for the years that have a Wrapped. Those differ only in which year a local date belongs to
/// and which period a year is, since a Wrapped's ends on 19 December. A year can hold nothing
/// but logged progress, so the episodes that count (<see cref="WatchedEpisodes"/>) are read
/// beside the completion dates, and each year is resolved through <see
/// cref="RecapEntrySelector"/>, so its count is what its recap or its Wrapped counts. A year
/// left with none is absent: one whose episodes were all taken back, or are all of anime no
/// longer on my list.</summary>
public static class RecapWatchedYears
{
    /// <param name="records">The log's watch records, all of them and oldest first.</param>
    public static Dictionary<int, int> Count(
        List<UserAnimeEntry> entries, List<ActivityLog> records, IBroadcastLocalTimeConverter localTimeConverter,
        Func<DateOnly, int> yearOf, Func<int, RecapPeriod> periodOf)
    {
        // One count from the whole log, split by year only afterwards: a later year can take
        // back an earlier one's episodes.
        var watchedAnimeIdsByYear = WatchedEpisodes.From(records, localTimeConverter).Counted
            .GroupBy(e => yearOf(e.Day))
            .ToDictionary(g => g.Key, g => (IReadOnlySet<int>)g.Select(e => e.AnimeId).ToHashSet());

        return entries
            .Select(e => RecapEntrySelector.AttributionDate(e, RecapTimeFilter.Watched))
            .Where(date => date is not null)
            .Select(date => yearOf(date!.Value))
            .Union(watchedAnimeIdsByYear.Keys)
            .Select(year => (Year: year, Count: RecapEntrySelector.Select(
                entries, periodOf(year), RecapTimeFilter.Watched, watchedAnimeIdsByYear.GetValueOrDefault(year)).Count))
            .Where(y => y.Count > 0)
            .ToDictionary(y => y.Year, y => y.Count);
    }
}
