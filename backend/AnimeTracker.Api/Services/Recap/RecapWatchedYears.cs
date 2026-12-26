using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Recap;

/// <summary>How many anime each year holds under What I watched, for the recap's picker and
/// for the years that have a Wrapped. Those differ only in which year a local date belongs to
/// and which period a year is, since a Wrapped's ends on 19 December. A year can hold nothing
/// but logged progress, so the log is read beside the completion dates, and each year is
/// resolved through <see cref="RecapEntrySelector"/>, so its count is what its recap or its
/// Wrapped counts. A year left with none is absent: one whose rows are only lowerings, or are
/// all of anime no longer on my list.</summary>
public static class RecapWatchedYears
{
    public static Dictionary<int, int> Count(
        List<UserAnimeEntry> entries, List<ActivityLog> logRows, IBroadcastLocalTimeConverter localTimeConverter,
        Func<DateOnly, int> yearOf, Func<int, RecapPeriod> periodOf)
    {
        var watchedAnimeIdsByYear = logRows
            .GroupBy(row => yearOf(localTimeConverter.GetLocalDate(row.Timestamp)))
            .ToDictionary(g => g.Key, g => (IReadOnlySet<int>)RecapWatchLog.BuildMap(g.ToList()).Keys.ToHashSet());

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
