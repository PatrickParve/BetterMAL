using AnimeTracker.Api.Data.Repositories;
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

/// <summary>Which years have a Wrapped (add-year-wrapped design.md D3), counted as the recap
/// picker's years are (<see cref="RecapWatchedYears"/>) but by the Wrapped's own year and
/// period, so that a row on or after 20 December, local time, is the next year's. A year's
/// count is therefore what <c>GET /api/wrapped/{year}/story</c> counts, and a year whose
/// period holds no entry is absent.</summary>
public class WrappedYearsService(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    IBroadcastLocalTimeConverter localTimeConverter) : IWrappedYearsService
{
    public async Task<List<WrappedYearDto>> GetYearsAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var logRows = await activityLogRepository.GetEpisodeProgressInRangeAsync(
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, ct);

        return RecapWatchedYears
            .Count(entries, logRows, localTimeConverter, RecapPeriod.WrappedYearOf, RecapPeriod.Wrapped)
            .OrderBy(year => year.Key)
            .Select(year => new WrappedYearDto(year.Key, year.Value))
            .ToList();
    }
}
