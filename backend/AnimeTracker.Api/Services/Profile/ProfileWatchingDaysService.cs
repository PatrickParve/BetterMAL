using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Profile;

/// <summary>The profile's watching days, one local calendar year at a time, across my
/// whole list (design.md D3/D4). Each year is built by
/// <see cref="TasteStatsBuilder.WatchingDays"/>, the recap's own builder, so a profile
/// year equals the yearly recap of that year under the watched filter.
/// <para>A service of its own, not a <see cref="ProfileService"/> read: days follow the
/// app's local time zone, and <see cref="ProfileService"/> has no local time
/// converter.</para></summary>
public class ProfileWatchingDaysService(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    ITopAnimeSelectionRepository topAnimeSelectionRepository,
    IBroadcastLocalTimeConverter localTimeConverter) : IProfileWatchingDaysService
{
    public async Task<ProfileWatchingDaysDto> GetWatchingDaysAsync(CancellationToken ct = default)
    {
        // Every entry counts, whatever its status, Plan to watch included (design.md D2).
        // An anime that has left the list has no entry, so the builder skips its episodes,
        // as a recap does.
        var wholeList = await entryRepository.GetAllForListViewAsync(ct);
        var storedOrder = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(wholeList, storedOrder);

        // The whole log in one read and one count from all of it, split by year only
        // afterwards: a later year can take back an earlier one's episodes.
        var records = await activityLogRepository.GetWatchRecordsAsync(ct);
        var counted = WatchedEpisodes.From(records, localTimeConverter).Counted;

        // A year left with nothing builds nothing and is not offered.
        var years = new List<ProfileWatchingYearDto>();
        var namedAnimeIds = new HashSet<int>();
        foreach (var episodesOfYear in counted.GroupBy(e => e.Day.Year).OrderBy(g => g.Key))
        {
            var watchingDays = TasteStatsBuilder.WatchingDays(episodesOfYear, wholeList, rankingSnapshot);
            if (watchingDays is null)
                continue;

            years.Add(new ProfileWatchingYearDto(episodesOfYear.Key, watchingDays));
            namedAnimeIds.UnionWith(watchingDays.Days.SelectMany(day => day.Anime).Select(anime => anime.AnimeId));
        }

        // Each anime a day names, once, for the overlay to title and picture its rows.
        var items = wholeList
            .Where(e => namedAnimeIds.Contains(e.AnimeId))
            .OrderBy(e => e.AnimeId)
            .Select(e => new WatchingDayItemDto(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl))
            .ToList();

        return new ProfileWatchingDaysDto(years, items);
    }
}
