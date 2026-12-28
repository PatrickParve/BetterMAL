using System.Globalization;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Season;

namespace AnimeTracker.Api.Services.Dashboard;

public class MainDashboardService(
    IUserAnimeEntryRepository entryRepository,
    IEpisodeScheduleService scheduleService,
    IAiringWatchStatusService airingWatchStatusService,
    IBroadcastLocalTimeConverter broadcastConverter) : IMainDashboardService
{
    public async Task<MainDashboardDto> GetDashboardAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var now = DateTimeOffset.UtcNow;

        // design.md D7: resolved once in bulk for the whole list, rather than
        // per card inside the DTO loop below — SettleAsync's completion
        // direction, the caught-up filter below, the carousel's own
        // episodesAired field, and the current-season section further down
        // all read this same dictionary rather than re-querying.
        var airedSoFarByAnimeId = await scheduleService.EpisodesAiredAsOfAsync(entries.Select(e => e.Anime).ToList(), now, ct);

        // design.md D6: must run before the Watching/Rewatching selection
        // below — a still-Completed entry read first would never reach
        // Currently watching however often the page is opened, and a
        // Watching entry that just reached its total (the AniList-fallback
        // case) needs to complete before the caught-up filter sees it.
        await airingWatchStatusService.SettleAsync(entries, airedSoFarByAnimeId, ct);

        // "Airing today" is a local-calendar concept; ResolveForDate expects a
        // local reference date, so derive today in the broadcast-local zone
        // rather than from UTC (which is off by a day near local midnight).
        var today = broadcastConverter.GetLocalDate(now);
        var currentSeasonQuarter = SeasonCalendar.GetSeasonFor(today);

        var currentlyWatching = new List<CurrentlyWatchingItemDto>();
        // main-dashboard: Rewatching entries are runs in progress just like
        // Watching ones (design.md D5), so they share this section and its
        // ordering rather than being grouped separately. design.md D7: an
        // entry that has watched everything aired so far has nothing to
        // watch right now — no airing-status condition belongs here, since a
        // stale status would only reintroduce the lag EverythingHasAired
        // exists to route around. `>=` so an entry ahead of the app's aired
        // figure isn't shown as caught up; `a > 0` so an unresolved aired
        // count never hides an entry. An entry that has watched its full run
        // never reaches this filter — SettleAsync (or the edit path) already
        // moved it to Completed above.
        var caughtUp = entries.Where(e => e.Status is WatchStatus.Watching or WatchStatus.Rewatching
            && !(airedSoFarByAnimeId.TryGetValue(e.AnimeId, out var a) && a > 0 && e.EpisodesWatched >= a));

        // Materialised so the same ordered set backs both the bulk countdown
        // read below and the DTO loop — one read for every card's next
        // episode instead of one per card (episode-airing-data), the same
        // shape as AiringScheduleService.GetWeekAsync's single range query.
        var orderedCurrentlyWatching = OrderCurrentlyWatching(caughtUp).ToList();

        // Season membership is derived from AiredFrom rather than the cached
        // SeasonAnimeListing rows: those only exist for seasons the user has
        // browsed, which would make this section's contents depend on
        // unrelated navigation history instead of each anime's own data.
        // Picked here, ahead of the next-instant read, so that one read
        // answers both the countdowns and the break rule below.
        var currentSeasonCandidates = entries
            .Where(e => e.Anime.AiringStatus == "currently_airing"
                || (e.Anime.AiredFrom is { } from
                    && from <= today
                    && SeasonCalendar.GetSeasonFor(from) == currentSeasonQuarter))
            .ToList();

        var nextAiringInstantByAnimeId = await scheduleService.NextAiringInstantAsync(
            orderedCurrentlyWatching.Concat(currentSeasonCandidates).Select(e => e.Anime).DistinctBy(a => a.Id).ToList(), now, ct);
        foreach (var e in orderedCurrentlyWatching)
        {
            currentlyWatching.Add(new CurrentlyWatchingItemDto(
                e.AnimeId,
                e.Anime.Title,
                e.Anime.EnglishTitle,
                e.Anime.PictureUrl,
                e.EpisodesWatched,
                e.Anime.TotalEpisodes,
                airedSoFarByAnimeId.TryGetValue(e.AnimeId, out var aired) ? aired : null,
                e.Anime.AiringStatus == "currently_airing",
                NextEpisodeEta.From(nextAiringInstantByAnimeId.TryGetValue(e.AnimeId, out var nextInstant) ? nextInstant : null, now),
                e.Status,
                e.Anime.AiringStatus,
                e.MyScore,
                e.CompletedAt));
        }

        // Resolved once in bulk for the whole list against today's local
        // date (episode-airing-data), rather than per entry: it reads only
        // stored AniList rows, so a finished show or a show on hiatus today
        // still never leaks in, and an anime absent from the result means
        // nothing airs — the same shape AiringScheduleService.GetWeekAsync
        // uses for its week-wide range query.
        var airingTodayByAnimeId = await scheduleService.ResolveOnLocalDateAsync(entries.Select(e => e.Anime).ToList(), today, ct);
        var airingTodayRows = new List<AiringDaySlotGrouper.Row>();
        foreach (var e in entries)
        {
            if (!airingTodayByAnimeId.TryGetValue(e.AnimeId, out var episodes))
                continue;

            foreach (var episode in episodes)
                airingTodayRows.Add(new AiringDaySlotGrouper.Row(
                    e.AnimeId,
                    e.Anime.Title,
                    e.Anime.EnglishTitle,
                    e.Anime.PictureUrl,
                    episode.AirsAtUtc,
                    episode.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                    episode.EpisodeNumber));
        }

        // Rows are handed over in air order, as the Airing page's range
        // query hands them over, so the same grouping rule gives the same
        // slots in the same order for the same day.
        var airingTodayDtos = AiringDaySlotGrouper.Group(airingTodayRows.OrderBy(r => r.AirsAtUtc).ToList())
            .Select(slot => new AiringTodayItemDto(
                slot.AnimeId, slot.Title, slot.EnglishTitle, slot.PictureUrl, slot.LocalTime, slot.EpisodeNumber, slot.EpisodeNumberEnd))
            .ToList();

        var currentSeason = new List<CurrentSeasonItemDto>();
        foreach (var e in currentSeasonCandidates
                     .Where(e => !IsOnBreak(e.Anime, nextAiringInstantByAnimeId, now))
                     .OrderBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase))
        {
            currentSeason.Add(new CurrentSeasonItemDto(
                e.AnimeId,
                e.Anime.Title,
                e.Anime.EnglishTitle,
                e.Anime.PictureUrl,
                e.EpisodesWatched,
                e.Anime.TotalEpisodes,
                e.Anime.MalScore,
                e.Anime.PopularityRank,
                airedSoFarByAnimeId.TryGetValue(e.AnimeId, out var seasonAired) ? seasonAired : null,
                e.Anime.AiringStatus == "finished_airing"));
        }

        return new MainDashboardDto(currentlyWatching, airingTodayDtos, currentSeason);
    }

    // main-dashboard "Followed shows airing" (design.md D5): how far away a
    // show's next stored episode may be before the show counts as on a break.
    private static readonly TimeSpan FollowedBreakThreshold = TimeSpan.FromDays(20);

    // On a break: its next stored episode airs more than FollowedBreakThreshold
    // from now. Judged at read time against the stored rows, so a show comes
    // back as soon as its next episode is near, with nothing refreshed. A show
    // with no upcoming row is never on a break (its schedule may just be
    // missing from AniList), and neither is one MAL reports as finished. Used
    // by the Followed section only; Currently watching and Airing today keep
    // their own rules.
    private static bool IsOnBreak(AnimeMetadata anime, Dictionary<int, DateTimeOffset> nextAiringInstantByAnimeId, DateTimeOffset now) =>
        anime.AiringStatus != "finished_airing"
        && nextAiringInstantByAnimeId.TryGetValue(anime.Id, out var next)
        && next > now + FollowedBreakThreshold;

    // Internal so MainDashboardServiceOrderingTests can assert the rule
    // against plain UserAnimeEntry objects without standing up the fakes
    // GetDashboardAsync itself requires.
    internal static IEnumerable<UserAnimeEntry> OrderCurrentlyWatching(IEnumerable<UserAnimeEntry> entries) =>
        entries
            .OrderByDescending(e => e.EpisodesWatched)
            .ThenBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase);
}
