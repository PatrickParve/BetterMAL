using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>One year that has a Wrapped (<c>GET /api/wrapped/years</c>), with the number
/// of anime its period holds.</summary>
public record WrappedYearDto(int Year, int Count);

public interface IWrappedYearsService
{
    /// <summary>Every year that has a Wrapped, oldest first, with its anime count.</summary>
    Task<List<WrappedYearDto>> GetYearsAsync(CancellationToken ct = default);
}

/// <summary>Which years have a Wrapped (add-year-wrapped design.md D3), built as the
/// recap picker's watched counts are (<see cref="RecapAvailabilityService"/>): the whole
/// list and the whole log, the log's rows bucketed by the Wrapped year their local date
/// falls in, and each candidate year resolved through <see cref="RecapEntrySelector"/>
/// with that year's Wrapped period. So a year's count is what <c>GET
/// /api/wrapped/{year}/story</c> counts, and a year whose period holds no entry is absent.</summary>
public class WrappedYearsService(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    IBroadcastLocalTimeConverter localTimeConverter) : IWrappedYearsService
{
    private static readonly HashSet<int> EmptyAnimeIds = [];

    public async Task<List<WrappedYearDto>> GetYearsAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);

        // A row on or after 20 December, local time, belongs to the next year's Wrapped.
        var allLogRows = await activityLogRepository.GetEpisodeProgressInRangeAsync(
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, ct);
        var watchedAnimeIdsByYear = allLogRows
            .GroupBy(row => RecapPeriod.WrappedYearOf(localTimeConverter.GetLocalDate(row.Timestamp)))
            .Select(g => (Year: g.Key, Ids: (IReadOnlySet<int>)RecapWatchLog.BuildMap(g.ToList()).Keys.ToHashSet()))
            // A year whose rows are only lowerings has nothing logged once they are
            // discarded, so it is no candidate.
            .Where(x => x.Ids.Count > 0)
            .ToDictionary(x => x.Year, x => x.Ids);

        var completionYears = entries
            .Select(e => RecapEntrySelector.AttributionDate(e, RecapTimeFilter.Watched))
            .Where(date => date is not null)
            .Select(date => RecapPeriod.WrappedYearOf(date!.Value));

        return completionYears
            .Union(watchedAnimeIdsByYear.Keys)
            .Order()
            .Select(year => new WrappedYearDto(year, CountOf(entries, year, watchedAnimeIdsByYear)))
            // Logged progress for an anime no longer on my list leaves its year empty.
            .Where(y => y.Count > 0)
            .ToList();
    }

    private static int CountOf(
        List<UserAnimeEntry> entries, int year, Dictionary<int, IReadOnlySet<int>> watchedAnimeIdsByYear) =>
        RecapEntrySelector.Select(
            entries, RecapPeriod.Wrapped(year), RecapTimeFilter.Watched,
            watchedAnimeIdsByYear.GetValueOrDefault(year, EmptyAnimeIds)).Count;
}
