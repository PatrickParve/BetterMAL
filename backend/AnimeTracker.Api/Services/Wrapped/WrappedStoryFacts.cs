using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>The facts of a year's story (redesign-wrapped-data design.md D4, D5): the time
/// spent, the months, the top series, the watching days, the busiest day, the longest streak
/// and the recap's hot takes. Pure: worked out from one read of the period, my stored series
/// and when the activity log began.
/// <para>The year's top show is still in them. The picks know which anime that is, and take
/// it out of every part in one last step (D11). Where another anime then stands in for it,
/// the ones that may are listed here, the anime the part names first:
/// <c>FirstFinished</c> and <c>LastFinished</c> are those finished on the first and on the
/// last day, <c>Namesakes</c> the top series' anime, and <c>Binges</c> every binge of the
/// streak.</para></summary>
public sealed record WrappedStoryFacts(
    List<WrappedStoryTimeDto> ByTime,
    WrappedStoryHoursDto? Hours,
    WrappedStoryMonthsDto? Months,
    List<WrappedStoryFinishDto> FirstFinished,
    List<WrappedStoryFinishDto> LastFinished,
    WrappedStorySeriesDto? TopSeries,
    List<int> Namesakes,
    WrappedStoryWatchingDaysDto? WatchingDays,
    WrappedStoryBusiestDayDto? BusiestDay,
    WrappedStoryStreakDto? Streak,
    List<WrappedStoryBingeDto> Binges,
    List<RecapHotTakeDto> HotTakes)
{
    /// <summary>One anime is binged from this many episodes a day on.</summary>
    public const int BingeMinimumEpisodes = 2;

    /// <param name="data">The period, read under What I watched.</param>
    /// <param name="seriesIndex">My stored series.</param>
    /// <param name="localTimeConverter">The app's own time zone, which days follow.</param>
    /// <param name="logStart">When the activity log began, null while it is empty.</param>
    public static WrappedStoryFacts Build(
        RecapPeriodData data, SeriesRankingIndex seriesIndex, IBroadcastLocalTimeConverter localTimeConverter,
        DateTimeOffset? logStart)
    {
        var included = data.Included;
        var includedById = included.ToDictionary(e => e.AnimeId);
        var periodTime = included.ToDictionary(e => e.AnimeId, e => WrappedPeriodFigures.PeriodTimeOf(e, data));
        var stats = RecapStatsBuilder.Build(included, data.WholeList, [], data.PeriodFigures, data.Filter);
        var watchingDays = TasteStatsBuilder.WatchingDays(data.PeriodEpisodes, included, data.RankingSnapshot);

        var finished = InFinishOrder(data, localTimeConverter)
            .Select(e => new WrappedStoryFinishDto(e.AnimeId, e.CompletedAt!.Value))
            .ToList();
        var firstFinished = finished.TakeWhile(f => f.Date == finished[0].Date).ToList();
        // The only one finished is the first, and leaves no last.
        var lastFinished = finished.Count > 1
            ? finished.AsEnumerable().Reverse().TakeWhile(f => f.Date == finished[^1].Date).ToList()
            : [];

        var series = WrappedPeriodFigures.TopSeries(included, periodTime, seriesIndex);
        var namesakes = series is null ? [] : InNamesakeOrder(series, includedById);

        var streakDays = StreakDays(watchingDays);
        var binges = BingesOf(streakDays);

        return new WrappedStoryFacts(
            WrappedPeriodFigures.InRankOrder(included, data.RankingSnapshot)
                .Select(e => new WrappedStoryTimeDto(e.AnimeId, periodTime[e.AnimeId].Seconds))
                .OrderByDescending(t => t.Seconds)
                .ToList(),
            stats.TimeSpentSeconds > 0
                ? new WrappedStoryHoursDto(stats.TimeSpentSeconds, stats.EpisodesWatched, stats.MoviesWatched)
                : null,
            finished.Count > 0
                ? MonthsOf(
                    data, finished, firstFinished[0], lastFinished.FirstOrDefault(), periodTime,
                    logStart is { } began ? localTimeConverter.GetLocalDate(began) : null)
                : null,
            firstFinished,
            lastFinished,
            series is null
                ? null
                : new WrappedStorySeriesDto(
                    series.Title, series.EnglishTitle, series.Seconds, series.Episodes,
                    series.AnimeIds.Count, series.AnimeIds, namesakes[0]),
            namesakes,
            watchingDays is null
                ? null
                : new WrappedStoryWatchingDaysDto(
                    watchingDays.DaysWatched, watchingDays.Days.Sum(d => d.Episodes), watchingDays.EpisodesPerDay,
                    watchingDays.BusiestWeekday.IsoWeekday, watchingDays.BusiestWeekday.Episodes, ToStoryDays(watchingDays.Days)),
            watchingDays is null ? null : MostTimeDay(watchingDays.Days, includedById, data),
            streakDays.Count == 0
                ? null
                : new WrappedStoryStreakDto(
                    streakDays[0].Date, streakDays[^1].Date, streakDays.Sum(d => d.Episodes), ToStoryDays(streakDays),
                    AnimeByEpisodes(streakDays, includedById, data), binges.FirstOrDefault()),
            binges,
            stats.HotTakes);
    }

    // --- What I finished ---

    /// <summary>The anime of my list finished in the period (wrapped-story "Finished in the
    /// period"): the completion date inside it, whatever the status is now, except dropped and
    /// plan to watch. So one I am watching again stays finished in the period I first finished it
    /// in, also while the rewatch is on hold, whether or not the period holds an episode of
    /// it.</summary>
    internal static IEnumerable<UserAnimeEntry> FinishedIn(RecapPeriodData data)
    {
        var (start, end) = data.Period.DateRange;
        return data.WholeList.Where(e =>
            e.Status != WatchStatus.Dropped
            && RecapEntrySelector.AttributionDate(e, RecapTimeFilter.Watched) is { } completed
            && completed >= start && completed <= end);
    }

    // By day, and within one day by when the last episode of each was logged that day, those
    // with none logged first, then in my ranking's order.
    private static List<UserAnimeEntry> InFinishOrder(RecapPeriodData data, IBroadcastLocalTimeConverter localTimeConverter)
    {
        // The rows come oldest first, so the last of a day is the one that stays.
        var lastEpisodeAt = new Dictionary<(int AnimeId, DateOnly Day), DateTimeOffset>();
        foreach (var row in data.LogRows.Where(row => row.ChangeType == ActivityChangeType.EpisodeIncremented))
            lastEpisodeAt[(row.AnimeId, localTimeConverter.GetLocalDate(row.Timestamp))] = row.Timestamp;

        return WrappedPeriodFigures.InRankOrder(FinishedIn(data), data.RankingSnapshot)
            .OrderBy(e => e.CompletedAt)
            .ThenBy(e => lastEpisodeAt.GetValueOrDefault((e.AnimeId, e.CompletedAt!.Value), DateTimeOffset.MinValue))
            .ToList();
    }

    private static WrappedStoryMonthsDto MonthsOf(
        RecapPeriodData data, List<WrappedStoryFinishDto> finished, WrappedStoryFinishDto first, WrappedStoryFinishDto? last,
        Dictionary<int, (long Seconds, int Episodes)> periodTime, DateOnly? logStart)
    {
        var (start, end) = data.Period.DateRange;
        var finishedInMonth = finished.ToLookup(f => (f.Date.Year, f.Date.Month), f => f.AnimeId);
        var months = new List<WrappedStoryMonthDto>();
        for (var month = new DateOnly(start.Year, start.Month, 1); month <= end; month = month.AddMonths(1))
            months.Add(new WrappedStoryMonthDto(month.Year, month.Month, finishedInMonth[(month.Year, month.Month)].ToList()));

        // An anime can be finished in the period and have no time in it: the log can hold its
        // watch from before the period.
        var biggest = Enumerable.Range(0, months.Count)
            .OrderByDescending(i => months[i].AnimeIds.Count)
            .ThenByDescending(i => months[i].AnimeIds.Sum(id => periodTime.GetValueOrDefault(id).Seconds))
            .ThenBy(i => i)
            .First();
        return new WrappedStoryMonthsDto(
            months, biggest, EpisodesIn(months[biggest], data, logStart), first, last);
    }

    // A month's episodes, on a day or not, and only when the log covers all of the month that
    // lies in the period: a count of half a month would read as the whole one's.
    private static int? EpisodesIn(WrappedStoryMonthDto month, RecapPeriodData data, DateOnly? logStart)
    {
        var (periodStart, _) = data.Period.DateRange;
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        if (logStart is null || logStart > (monthStart > periodStart ? monthStart : periodStart))
            return null;

        // An anime that has left my list still has its episodes in the log.
        var includedIds = data.Included.Select(e => e.AnimeId).ToHashSet();
        var episodes = data.PeriodEpisodes.Count(e =>
            e.Day.Year == month.Year && e.Day.Month == month.Month && includedIds.Contains(e.AnimeId));
        return episodes > 0 ? episodes : null;
    }

    // --- The top series ---

    // The anime the series is named after first, then most time first, as they come. A series
    // goes by its first anime's title or by one I chose for it, which can be any of its
    // anime's titles or English titles, or a shortened one that is none of theirs.
    private static List<int> InNamesakeOrder(WrappedSeriesTime series, Dictionary<int, UserAnimeEntry> includedById)
    {
        static IEnumerable<string> Names(string title, string? englishTitle) =>
            string.IsNullOrEmpty(englishTitle) ? [title] : [title, englishTitle];

        var seriesNames = Names(series.Title, series.EnglishTitle).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return series.AnimeIds
            .OrderByDescending(id => Names(includedById[id].Anime.Title, includedById[id].Anime.EnglishTitle).Any(seriesNames.Contains))
            .ToList();
    }

    // --- Days ---

    private static List<WrappedStoryDayDto> ToStoryDays(List<RecapWatchingDayDto> days) =>
        days.Select(d => new WrappedStoryDayDto(d.Date, d.Episodes)).ToList();

    // By time and not by episodes, which would make a day of half-minute shorts the busiest
    // (design.md D5). The recap's and the profile's biggest day stay the one with the most
    // episodes.
    private static WrappedStoryBusiestDayDto MostTimeDay(
        List<RecapWatchingDayDto> days, Dictionary<int, UserAnimeEntry> includedById, RecapPeriodData data)
    {
        long SecondsOf(RecapDayAnimeDto anime) =>
            (long)anime.Episodes * WatchMath.EpisodeSeconds(includedById[anime.AnimeId].Anime);

        var day = days.OrderByDescending(d => d.Anime.Sum(SecondsOf)).ThenBy(d => d.Date).First();
        var partOf = day.Anime.ToDictionary(a => a.AnimeId);
        var parts = WrappedPeriodFigures.InRankOrder(day.Anime.Select(a => includedById[a.AnimeId]), data.RankingSnapshot)
            .Select(e => partOf[e.AnimeId])
            .OrderByDescending(SecondsOf)
            .ToList();

        var (total, minutes) = WholeMinutes(parts.Select(SecondsOf).ToList());
        return new WrappedStoryBusiestDayDto(
            day.Date, day.Episodes, total, parts.Count,
            parts.Select((a, i) => new WrappedStoryDayAnimeDto(a.AnimeId, a.Episodes, minutes[i])).ToList());
    }

    // The total in whole minutes, half a minute rounding up, and parts that add up to it:
    // each has its own whole minutes, and the ones still missing go to the parts with the
    // most seconds left over, the earlier between equals.
    private static (int Total, List<int> Parts) WholeMinutes(List<long> seconds)
    {
        var total = (int)((seconds.Sum() + 30) / 60);
        var parts = seconds.Select(s => (int)(s / 60)).ToList();
        var missing = total - parts.Sum();
        foreach (var i in Enumerable.Range(0, parts.Count).OrderByDescending(i => seconds[i] % 60).Take(missing).ToList())
            parts[i]++;
        return (total, parts);
    }

    // --- The longest streak ---

    // The longest streak's days, or none when it is too short to tell.
    private static List<RecapWatchingDayDto> StreakDays(RecapWatchingDaysDto? watchingDays) =>
        watchingDays is { LongestStreak: { Days: >= WrappedPeriodFigures.LongestStreakMinimumDays } streak }
            ? watchingDays.Days.Where(d => d.Date >= streak.Start && d.Date <= streak.End).ToList()
            : [];

    private static List<int> AnimeByEpisodes(
        List<RecapWatchingDayDto> days, Dictionary<int, UserAnimeEntry> includedById, RecapPeriodData data)
    {
        var episodesOf = days
            .SelectMany(d => d.Anime)
            .GroupBy(a => a.AnimeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Episodes));
        return WrappedPeriodFigures.InRankOrder(episodesOf.Keys.Select(id => includedById[id]), data.RankingSnapshot)
            .OrderByDescending(e => episodesOf[e.AnimeId])
            .Select(e => e.AnimeId)
            .ToList();
    }

    // Over these days alone, so it isn't the period's biggest binge, which can lie outside
    // the streak. A day's anime with as many episodes already stand in my ranking's order.
    private static List<WrappedStoryBingeDto> BingesOf(List<RecapWatchingDayDto> streakDays) =>
        streakDays
            .SelectMany(d => d.Anime.Select(a => new WrappedStoryBingeDto(d.Date, a.AnimeId, a.Episodes)))
            .Where(b => b.Episodes >= BingeMinimumEpisodes)
            .OrderByDescending(b => b.Episodes)
            .ThenBy(b => b.Date)
            .ToList();
}
