using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Recap;

/// <summary>What a period holds, read once (add-year-wrapped design.md D1).
/// <c>Filter</c> is the filter actually applied: always "aired" for a season,
/// whatever the caller asked. <c>WholeList</c> is every entry of my list, on the lean
/// list read. <c>RankingSnapshot</c> is my whole-list ranking, not one scoped to the
/// period. <c>LogRows</c> are the period's raw records, oldest first, of the kinds
/// <see cref="IActivityLogRepository.GetWatchRecordsAsync"/> returns. <c>PeriodEpisodes</c>
/// are the episodes that count for a date in the period (<see cref="WatchedEpisodes"/>), for
/// every anime of the log, and <c>WatchedAnimeIds</c> their anime.
/// <c>RewatchFinishedIds</c> are the anime whose log has a rewatch finished in the period
/// (<see cref="WatchedEpisodes.FinishedRewatches"/>). <c>PeriodFigures</c> is
/// how many episodes the period holds of each anime under What I watched (<see
/// cref="RecapPeriodReader.PeriodFigures"/>), and <c>Included</c> the entries the period
/// holds under <c>Filter</c>.</summary>
public sealed record RecapPeriodData(
    RecapPeriod Period,
    string Filter,
    List<UserAnimeEntry> WholeList,
    AnimeRankingSnapshot RankingSnapshot,
    List<ActivityLog> LogRows,
    List<CountedEpisode> PeriodEpisodes,
    Dictionary<int, int> PeriodFigures,
    IReadOnlySet<int> WatchedAnimeIds,
    IReadOnlySet<int> RewatchFinishedIds,
    List<UserAnimeEntry> Included);

/// <summary>The one place a period's anime are read and selected (add-year-wrapped
/// design.md D1), so the recap and the year's Wrapped can never disagree about which
/// anime a period holds. <see cref="RecapService"/> builds the recap from what it
/// returns, and <c>WrappedStoryService</c> tells the Wrapped from it.</summary>
public class RecapPeriodReader(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    ITopAnimeSelectionRepository topAnimeSelectionRepository,
    IBroadcastLocalTimeConverter localTimeConverter)
{
    public async Task<RecapPeriodData> ReadAsync(RecapPeriod period, string filter, CancellationToken ct = default)
    {
        var wholeList = await entryRepository.GetAllForListViewAsync(ct);

        // MyRank is the anime's overall rank in the whole app-wide ranking
        // (anime-ranking capability), not scoped to this period, so the
        // snapshot is built from the whole list rather than `included`.
        var storedOrder = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(wholeList, storedOrder);

        // A season recap has no toggle — it always selects on what aired
        // that season, whatever filter (if any) the caller sent.
        var effectiveFilter = period.Mode == RecapMode.Season ? RecapTimeFilter.Aired : filter;

        // The whole log in one read. What counts is worked out from all of it,
        // because a later day can take back an earlier one's episodes, and the
        // period is cut out afterwards.
        var records = await activityLogRepository.GetWatchRecordsAsync(ct);
        var watched = WatchedEpisodes.From(records, localTimeConverter);
        var (start, end) = period.DateRange;
        var periodEpisodes = watched.Counted
            .Where(e => e.Day >= start && e.Day <= end)
            .ToList();

        // The period's records, as a half-open UTC instant range so a row on the
        // period's exact last local instant is still included.
        var fromUtc = localTimeConverter.LocalMidnightUtc(start);
        var toUtc = localTimeConverter.LocalMidnightUtc(end.AddDays(1));
        var logRows = records.Where(r => r.Timestamp >= fromUtc && r.Timestamp < toUtc).ToList();

        // design.md decision 3: an anime with an episode that counts in the period
        // belongs to it, whatever its completion date.
        var watchedAnimeIds = (IReadOnlySet<int>)periodEpisodes.Select(e => e.AnimeId).ToHashSet();
        var rewatchFinishedIds = watched.FinishedRewatches
            .Where(r => r.Day >= start && r.Day <= end)
            .Select(r => r.AnimeId)
            .ToHashSet();
        var periodFigures = PeriodFigures(wholeList, periodEpisodes, watched, period);

        var included = RecapEntrySelector.Select(wholeList, period, effectiveFilter, watchedAnimeIds);

        return new RecapPeriodData(
            period, effectiveFilter, wholeList, rankingSnapshot, logRows, periodEpisodes, periodFigures, watchedAnimeIds,
            rewatchFinishedIds, included);
    }

    /// <summary>How many episodes a period holds of each anime under What I watched
    /// (episode-counting): its episodes that count for a date in it, and, where its completion
    /// date falls in it and the log doesn't hold the watch that ended then, that watch whole
    /// (<see cref="WatchMath.FinishDateEpisodes"/>). The two parts add up, and each
    /// watch is in one of them alone, so a range of years holds what its years hold. An anime
    /// with neither is absent.</summary>
    internal static Dictionary<int, int> PeriodFigures(
        List<UserAnimeEntry> wholeList, List<CountedEpisode> periodEpisodes, WatchedEpisodes watched, RecapPeriod period)
    {
        var (start, end) = period.DateRange;
        var figures = periodEpisodes.CountBy(e => e.AnimeId).ToDictionary();

        foreach (var entry in wholeList)
        {
            if (RecapEntrySelector.AttributionDate(entry, RecapTimeFilter.Watched) is { } finished
                && finished >= start && finished <= end
                && !watched.HoldsWatchEnding(entry.AnimeId, finished))
            {
                figures[entry.AnimeId] = figures.GetValueOrDefault(entry.AnimeId)
                    + WatchMath.FinishDateEpisodes(entry, watched.RewatchesInLog(entry.AnimeId));
            }
        }

        return figures;
    }
}
