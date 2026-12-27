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
/// are the episodes that count on a day in the period (<see cref="WatchedEpisodes"/>), for
/// every anime of the log. <c>WatchLog</c> is the rows' per-anime in-period episode count,
/// <c>WatchedAnimeIds</c> its keys, and <c>Included</c> the entries the period holds under
/// <c>Filter</c>.</summary>
public sealed record RecapPeriodData(
    RecapPeriod Period,
    string Filter,
    List<UserAnimeEntry> WholeList,
    AnimeRankingSnapshot RankingSnapshot,
    List<ActivityLog> LogRows,
    List<CountedEpisode> PeriodEpisodes,
    Dictionary<int, int> WatchLog,
    IReadOnlySet<int> WatchedAnimeIds,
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
        var (start, end) = period.DateRange;
        var periodEpisodes = WatchedEpisodes.From(records, localTimeConverter).Counted
            .Where(e => e.Day >= start && e.Day <= end)
            .ToList();

        // design.md decision 3/5: the period's logged episode progress, reused
        // for both selection and the stat block's per-period episode figure — a
        // half-open UTC instant range so a row on the period's exact last local
        // instant is still included.
        var fromUtc = localTimeConverter.LocalMidnightUtc(start);
        var toUtc = localTimeConverter.LocalMidnightUtc(end.AddDays(1));
        var logRows = records.Where(r => r.Timestamp >= fromUtc && r.Timestamp < toUtc).ToList();
        var watchLog = RecapWatchLog.BuildMap(logRows);
        var watchedAnimeIds = (IReadOnlySet<int>)watchLog.Keys.ToHashSet();

        var included = RecapEntrySelector.Select(wholeList, period, effectiveFilter, watchedAnimeIds);

        return new RecapPeriodData(
            period, effectiveFilter, wholeList, rankingSnapshot, logRows, periodEpisodes, watchLog, watchedAnimeIds,
            included);
    }
}
