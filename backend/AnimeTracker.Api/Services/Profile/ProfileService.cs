using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Profile;

public class ProfileService(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    ITopAnimeSelectionRepository topAnimeSelectionRepository,
    SeriesRankingLookup seriesRankingLookup,
    ISeriesBuildTrigger seriesBuildTrigger,
    IEpisodeScheduleService episodeScheduleService,
    IAnimeRankingService rankingService) : IProfileService
{
    // The Latest-updates feed's floor: a quiet 30-day window still reaches
    // back until it holds this many rows (design.md D4).
    private const int RecentActivityFloor = 20;

    // The Latest-updates feed's window: every row within the last 30 days is
    // shown, uncapped (design.md D4) — RecentActivityMaxRows below is a
    // safety valve, not this rule.
    private const int RecentActivityWindowDays = 30;

    // A safety valve, not a product rule: bounds one profile read's
    // Include-bearing query against a pathologically busy 30-day window. Set
    // well above any plausible month and expected never to bind.
    private const int RecentActivityMaxRows = 5000;

    // Bounded per read so a cold install's my-list (which can hold thousands
    // of anime with no series) doesn't turn opening the profile page into
    // tens of thousands of queued MAL fetches — coverage instead grows a
    // batch at a time across visits (design.md decision 6/task 4.2).
    private const int MaxSeriesBackfillPerRead = 20;

    // Filtering and per-anime/per-field-group collapsing are both
    // subtractive, so a much larger raw window is pulled before collapsing
    // down to RecentActivityCount — otherwise a long binge or editing
    // session on one anime could leave the feed short of its 20 items.
    private const int RecentActivityFetchWindow = 400;

    private const int TopAnimeMinimumSize = 10;

    // How many favourite combinations of each size, and how many hidden gems, the taste
    // read carries (taste-stats design.md D9). Genres, studios and the splits go out whole.
    private const int TasteCombinationLimit = 5;
    private const int TasteHiddenGemLimit = 10;

    // The app-wide fallback runtime for an anime with no cached average
    // episode duration (design.md decision 2) — not the sole basis for
    // "Days" any more, since most anime now carry a real cached duration
    // that WatchMath.EpisodeSeconds prefers. Internal (not private) so
    // WatchMath and SeriesService's runtime stats fall back to the same
    // assumption instead of a second literal.
    internal const int AssumedMinutesPerEpisode = 24;

    public async Task<ProfileDto> GetProfileAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var orderedAnimeIds = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);

        // profile-stats "All-list episode progress" (design.md decision 8):
        // resolved in one batched call, over just the shortfall — non-dropped
        // entries whose anime publishes no total episode count at all. A show
        // that hasn't started airing has nothing to fetch here (it's excluded
        // from the figure outright — BuildEpisodeProgress), so it's left out
        // of the shortfall too.
        var undeterminedTotalAnime = entries
            .Where(e => e.Status != WatchStatus.Dropped && e.Anime.TotalEpisodes is null && e.Anime.AiringStatus != "not_yet_aired")
            .Select(e => e.Anime)
            .DistinctBy(a => a.Id)
            .ToList();
        var airedCounts = await episodeScheduleService.EpisodesAiredAsOfAsync(undeterminedTotalAnime, DateTimeOffset.UtcNow, ct);

        // refine-ranking-posters-and-score-filters design.md D6: built once
        // here and passed to both BuildTopAnimeSection and
        // BuildFavouriteSeasonsAndYears so this read doesn't order the whole
        // list twice.
        var rankingSnapshot = AnimeRankingSnapshot.Build(entries, orderedAnimeIds);

        var (theyLikedItIDidnt, iLikedItTheyDidnt) = BuildOpinionDivergence(entries);
        var (favouriteSeasons, favouriteYears) = BuildFavouriteSeasonsAndYears(entries, rankingSnapshot);
        var recentActivity = await BuildRecentActivityFeedAsync(ct);

        return new ProfileDto(
            BuildStats(entries),
            BuildEpisodeProgress(entries, airedCounts),
            BuildScopeOptions(entries, rankingSnapshot),
            recentActivity,
            BuildTopAnimeSection(entries, rankingSnapshot, TopAnimeMediaTypeScope.All),
            BuildRewatchedSection(entries, TopAnimeMediaTypeScope.All),
            BuildScoreDistribution(entries, rankingSnapshot),
            theyLikedItIDidnt,
            iLikedItTheyDidnt,
            favouriteSeasons,
            favouriteYears);
    }

    // The Latest-updates feed's 30-day window with a 20-row floor (design.md
    // D4): the common case is one read of everything since the cutoff, built
    // straight into the feed. Only a month quiet enough to collapse to fewer
    // than the floor pays for the second, wider read — reusing today's fixed
    // 400-row query and rebuilding over it with the same cutoff and floor, so
    // the top-up is a strict continuation of the recent rows rather than a
    // second list stitched on.
    private async Task<List<ActivityFeedItemDto>> BuildRecentActivityFeedAsync(CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-RecentActivityWindowDays);
        var window = await activityLogRepository.GetSinceAsync(cutoff, RecentActivityMaxRows, ct);
        var feed = BuildActivityFeed(window, cutoff, RecentActivityFloor);
        if (feed.Count >= RecentActivityFloor)
            return feed;

        var widerWindow = await activityLogRepository.GetRecentAsync(RecentActivityFetchWindow, ct);
        return BuildActivityFeed(widerWindow, cutoff, RecentActivityFloor);
    }

    public async Task<List<ActivityHistoryItemDto>> GetActivityHistoryAsync(CancellationToken ct = default)
    {
        var history = await activityLogRepository.GetAllAsync(ct);
        return CollapseEpisodeRuns(history);
    }

    public Task<List<ActivityFeedItemDto>> GetRecentActivityAsync(CancellationToken ct = default) =>
        BuildRecentActivityFeedAsync(ct);

    public async Task<TopAnimeSectionDto> GetTopAnimeSectionAsync(string mediaType, CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var orderedAnimeIds = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(entries, orderedAnimeIds);
        return BuildTopAnimeSection(entries, rankingSnapshot, mediaType);
    }

    public async Task<RewatchedSectionDto> GetRewatchedSectionAsync(string mediaType, CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        return BuildRewatchedSection(entries, mediaType);
    }

    public async Task<TopSeriesSectionDto> GetTopSeriesSectionAsync(CancellationToken ct = default)
    {
        var rankingIndex = await seriesRankingLookup.LoadAsync(ct);

        // Resolved the same way SeriesListService.GetSeriesListAsync does
        // (tier-season-refresh-and-top-series-order design.md D3), so the
        // two figures below are computed from the same numbers the Series
        // page's cards carry.
        var currentlyAiringIds = rankingIndex.CurrentlyAiringMainLineAnimeIds();
        var airedEpisodesByAnimeId = currentlyAiringIds.Count > 0
            ? await episodeScheduleService.EpisodesAiredAsOfAsync(currentlyAiringIds, DateTimeOffset.UtcNow, ct)
            : [];
        var ranking = await rankingService.GetSnapshotAsync(ct);

        var items = rankingIndex.EligibleSeries(airedEpisodesByAnimeId, ranking)
            // Base ordering is the full my-score chain (design.md D4), the
            // same chain series-browser's My average sort uses: my average
            // descending (nulls last), then average ranking position
            // ascending (nulls last), then main-line episodes aired
            // descending, then raw title — the client re-sorts/filters this
            // same array when the basis is switched (design.md decision
            // 4/D5).
            .OrderByDescending(s => s.MineMain.Value.HasValue)
            .ThenByDescending(s => s.MineMain.Value ?? 0)
            .ThenBy(s => s.MainLineAverageRank.HasValue ? 0 : 1)
            .ThenBy(s => s.MainLineAverageRank ?? 0)
            .ThenByDescending(s => s.MainLineAiredEpisodes)
            .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .Select(ToTopSeriesItem)
            .ToList();

        await ScheduleMissingSeriesBuildsAsync(rankingIndex, ct);

        return new TopSeriesSectionDto(items);
    }

    private static TopSeriesItemDto ToTopSeriesItem(SeriesRankingResult s) =>
        new(s.SeriesId, s.Title, s.EnglishTitle, s.PictureUrl, s.EntryCount, s.MainLineAiredCount,
            s.MalMain, s.MineMain, s.MalRevealed, s.MainLineAiredEpisodes, s.MainLineAverageRank);

    // No ScheduleMissingSeriesBuildsAsync call here (design.md D10): the same
    // profile page's Top series read already backfills missing series on
    // every visit, so a second enqueue from this read would only contend on
    // the same queue for no extra coverage.
    public async Task<RewatchedSeriesSectionDto> GetRewatchedSeriesSectionAsync(CancellationToken ct = default)
    {
        var rankingIndex = await seriesRankingLookup.LoadAsync(ct);
        var items = rankingIndex.RewatchedSeries().Select(ToRewatchedSeriesItem).ToList();
        return new RewatchedSeriesSectionDto(items);
    }

    private static RewatchedSeriesItemDto ToRewatchedSeriesItem(SeriesRewatchResult s) =>
        new(s.SeriesId, s.Title, s.EnglishTitle, s.PictureUrl, s.RewatchSeconds);

    // No ScheduleMissingSeriesBuildsAsync call here (design.md D6): the same
    // profile page's Top series read already backfills missing series on
    // every visit, so a second enqueue from this read would only contend on
    // the same queue for no extra coverage.
    public async Task<TimeSpentSeriesSectionDto> GetTimeSpentSeriesSectionAsync(CancellationToken ct = default)
    {
        var rankingIndex = await seriesRankingLookup.LoadAsync(ct);
        var items = rankingIndex.TimeSpentSeries().Select(ToTimeSpentSeriesItem).ToList();
        return new TimeSpentSeriesSectionDto(items);
    }

    private static TimeSpentSeriesItemDto ToTimeSpentSeriesItem(SeriesWatchTimeResult s) =>
        new(s.SeriesId, s.Title, s.EnglishTitle, s.PictureUrl, s.WatchedSeconds);

    // The counted set is every entry but Plan to watch, whatever its other status
    // (taste-stats "Taste figures count a defined set of entries"). Weighted scores use
    // the whole list's mean, not the counted set's, like the favourite seasons and years.
    // Studios are StudioRanking's rows, the very list a studio page's Top studios overlay
    // reads: the same builder over the same counted set, plus my time on each studio
    // (every entry crediting it, as its page's Time spent counts) for the Time spent tab.
    // Built from the lean list read alone and my stored ranking, so nothing here can
    // reach MyAnimeList or AniList.
    public async Task<TasteSectionDto> GetTasteSectionAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var orderedAnimeIds = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(entries, orderedAnimeIds);

        var counted = entries.Where(e => e.Status != WatchStatus.PlanToWatch).ToList();
        var wholeListMean = RecapRankingBuilder.ScoredMean(entries);

        return new TasteSectionDto(
            TasteStatsBuilder.Genres(counted, wholeListMean, rankingSnapshot),
            StudioRanking.Rows(entries, rankingSnapshot),
            TasteStatsBuilder.Pairs(counted, wholeListMean, TasteCombinationLimit),
            TasteStatsBuilder.Trios(counted, wholeListMean, TasteCombinationLimit),
            TasteStatsBuilder.Demographics(counted),
            TasteStatsBuilder.Sources(counted),
            TasteStatsBuilder.Eras(counted),
            TasteStatsBuilder.HiddenGems(counted, rankingSnapshot, TasteHiddenGemLimit));
    }

    // Fire-and-forget: enqueues a bounded batch of my-list anime with no
    // stored series onto the existing background build queue, reusing the
    // ranking projection's membership set rather than issuing a second query
    // (design.md decision 6/task 4.1). Enqueue itself never blocks or
    // throws, so nothing here can slow or fail the response (task 4.2); the
    // trigger's own dedupe means repeat reads advance to new ids instead of
    // re-queueing the same batch (task 4.3).
    private async Task ScheduleMissingSeriesBuildsAsync(SeriesRankingIndex rankingIndex, CancellationToken ct)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var missingIds = entries
            .Select(e => e.AnimeId)
            .Where(id => !rankingIndex.HasSeries(id))
            .Take(MaxSeriesBackfillPerRead);

        foreach (var animeId in missingIds)
            seriesBuildTrigger.Enqueue(animeId);
    }

    private static ActivityFeedItemDto ToActivityFeedItem(ActivityLog log, CompletionMerge? merge = null, EpisodeRun? episodeRun = null) =>
        new(log.Id, log.Timestamp, log.AnimeId, log.Anime.Title, log.Anime.EnglishTitle, log.Anime.PictureUrl, log.ChangeType, log.ChangeDetail,
            ActivityFeedComposer.Summarize(log, merge, episodeRun));

    // A history row: the feed item plus the ids of every record it stands for.
    private static ActivityHistoryItemDto ToActivityHistoryItem(
        ActivityLog log, List<Guid> logIds, CompletionMerge? merge = null, EpisodeRun? episodeRun = null)
    {
        var item = ToActivityFeedItem(log, merge, episodeRun);
        return new ActivityHistoryItemDto(
            item.Id, item.Timestamp, item.AnimeId, item.AnimeTitle, item.AnimeEnglishTitle, item.PictureUrl,
            item.ChangeType, item.ChangeDetail, item.Summary, logIds);
    }

    // history is most-recent-first and, unlike BuildActivityFeed, unfiltered:
    // the full history is meant to show everything. A rewatch count and a
    // score merged into their completion (see ActivityFeedComposer) are
    // dropped as rows of their own, with their values folded into the
    // completion's row instead. A binge of consecutive same-anime genuine
    // episode-watched entries would otherwise be one row per episode, so it
    // collapses into a single "Episodes low-high" row — the completed run's
    // episode range stays its own row even when the completion right after it
    // is merged with a score. Any other change type, a different anime, a
    // non-genuine (decreasing) entry, or a gap in the log ends the run. The
    // range begins at the first episode the run added, so one entry that added
    // several names them all, and a single episode reads "Episode N".
    //
    // Every row also carries the EventId of each record it stands for (design D3):
    // a run's records, a completion and what is folded into it, or the one record
    // of any other row. Each stored record is in exactly one row, so deleting a row
    // by these ids deletes what it showed and nothing else.
    private static List<ActivityHistoryItemDto> CollapseEpisodeRuns(List<ActivityLog> history)
    {
        var merges = ActivityFeedComposer.FindCompletionMerges(history);
        var mergedLogIds = merges.Values.SelectMany(m => m.Records).Select(l => l.Id).ToHashSet();

        var result = new List<ActivityHistoryItemDto>();

        var index = 0;
        while (index < history.Count)
        {
            var log = history[index];

            if (mergedLogIds.Contains(log.Id))
            {
                index++;
                continue;
            }

            if (log.ChangeType != ActivityChangeType.EpisodeIncremented || !IsGenuineIncrease(log))
            {
                var merge = merges.GetValueOrDefault(log.Id);
                List<Guid> ids = [log.EventId, .. merge?.Records.Select(l => l.EventId) ?? []];
                result.Add(ToActivityHistoryItem(log, ids, merge));
                index++;
                continue;
            }

            var runEnd = index;
            while (runEnd + 1 < history.Count
                && history[runEnd + 1].ChangeType == ActivityChangeType.EpisodeIncremented
                && history[runEnd + 1].AnimeId == log.AnimeId
                && IsGenuineIncrease(history[runEnd + 1]))
            {
                runEnd++;
            }

            var run = history.GetRange(index, runEnd - index + 1);
            result.Add(ToActivityHistoryItem(log, run.Select(l => l.EventId).ToList(), episodeRun: EpisodesAddedBy(run)));

            index = runEnd + 1;
        }

        return result;
    }

    // Null when no entry of the run says which episode it reached. One without
    // the count before it stands for the episode it names alone.
    private static EpisodeRun? EpisodesAddedBy(List<ActivityLog> run)
    {
        var added = run
            .Where(l => ParseNewEpisodesWatched(l) is not null)
            .Select(l => (Log: l, To: ParseNewEpisodesWatched(l)!.Value))
            .ToList();

        return added.Count > 0
            ? new EpisodeRun(added.Min(a => a.Log.PreviousEpisodesWatched + 1 ?? a.To), added.Max(a => a.To))
            : null;
    }

    // window is most-recent-first and contains every change type.
    // ActivityFeedComposer.FieldGroupOf both selects the types the feed
    // carries (Added, EpisodeIncremented, Completed, ScoreChanged,
    // RewatchCountChanged, Removed — status and date changes have no group
    // and are dropped) and drives the collapsing below. The feed keeps at most
    // one row per (AnimeId, FieldGroup): walking most-recent-first, the first
    // row seen for a pair is that anime's newest value for that field and
    // every older row for the same pair is dropped. Two kinds of record are told
    // by another row and get none, but are their field's newest value all the
    // same, or an older one would come back in their place: the rewatch count
    // and the score a completion's row carries, and the episodes filled in
    // when an anime is added as Completed, which the addition speaks for.
    // Grouping Added and Removed together means an add -> remove -> re-add
    // cycle shows only the latest membership state. A completion is the newest progress row for
    // its anime whenever one exists, so it wins over the increases behind it
    // without a separate adjacency check.
    //
    // Termination (design.md D4): walking stops once the log under
    // consideration is older than cutoff AND the feed already holds floor
    // items — so a busy window is carried in full (nothing in it is ever
    // "older than cutoff"), and a quiet one keeps reaching back, past the
    // cutoff, until it reaches floor or the window runs out.
    private static List<ActivityFeedItemDto> BuildActivityFeed(List<ActivityLog> window, DateTimeOffset cutoff, int floor)
    {
        var merges = ActivityFeedComposer.FindCompletionMerges(window);
        var mergedLogIds = merges.Values.SelectMany(m => m.Records).Select(l => l.Id).ToHashSet();
        var completedAdditions = window.Where(ActivityDetail.AddsAsCompleted).Select(l => (l.AnimeId, l.Timestamp)).ToHashSet();

        var feed = new List<ActivityFeedItemDto>();
        var seenGroups = new HashSet<(int AnimeId, ActivityFieldGroup Group)>();

        foreach (var log in window)
        {
            if (log.Timestamp < cutoff && feed.Count >= floor)
                break;

            if (log.ChangeType == ActivityChangeType.EpisodeIncremented && !IsGenuineIncrease(log))
                continue;

            if (ActivityFeedComposer.FieldGroupOf(log.ChangeType) is not { } group)
                continue;

            if (!seenGroups.Add((log.AnimeId, group)))
                continue;

            if (mergedLogIds.Contains(log.Id)
                || (log.ChangeType == ActivityChangeType.EpisodeIncremented && completedAdditions.Contains((log.AnimeId, log.Timestamp))))
                continue;

            feed.Add(ToActivityFeedItem(log, merges.GetValueOrDefault(log.Id)));
        }

        return feed;
    }

    // Pre-migration rows have no PreviousEpisodesWatched; treated as a
    // best-effort increase since direction can't be reconstructed for them.
    private static bool IsGenuineIncrease(ActivityLog log) =>
        log.PreviousEpisodesWatched is not { } previous
        || (ParseNewEpisodesWatched(log) is { } newEpisodesWatched && newEpisodesWatched > previous);

    // internal (not private): reused by WatchedEpisodes so the "Episode N"
    // format is parsed in exactly one place.
    internal static int? ParseNewEpisodesWatched(ActivityLog log)
    {
        const string prefix = "Episode ";
        return log.ChangeDetail is { } detail && detail.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(detail[prefix.Length..], out var newEpisodesWatched)
            ? newEpisodesWatched
            : null;
    }

    // profile-stats "Anime stats computed from local data" (design.md
    // decision D4, page-polish-and-first-run-defaults): Episodes counts only
    // first-viewing episodes and excludes movies and music (neither is
    // episodic); Movies picks up exactly what Episodes dropped. Rewatched
    // episodes counts every rewatched episode, films included. Days sums
    // both populations, without the movie/music exclusion, across every
    // entry whatever its media type or status — a film or a dropped show
    // still consumed the time I spent on it even though it contributes no
    // episodes.
    private static AnimeStatsDto BuildStats(List<UserAnimeEntry> entries)
    {
        var episodeEligible = entries.Where(e => !WatchMath.IsMovie(e.Anime) && !WatchMath.IsMusic(e.Anime));
        var rewatchedEpisodesOf = (UserAnimeEntry e) =>
            WatchMath.RewatchEpisodesIncludingCurrentRun(e.RewatchCount, e.Anime.TotalEpisodes, e.EpisodesWatched, e.Status);
        var totalSeconds = entries.Sum(e => WatchMath.EntrySeconds(e));

        return new AnimeStatsDto(
            Days: Math.Round(totalSeconds / 86400.0, 1),
            Watching: entries.Count(e => e.Status == WatchStatus.Watching),
            Completed: entries.Count(e => e.Status == WatchStatus.Completed),
            OnHold: entries.Count(e => e.Status == WatchStatus.OnHold),
            Dropped: entries.Count(e => e.Status == WatchStatus.Dropped),
            PlanToWatch: entries.Count(e => e.Status == WatchStatus.PlanToWatch),
            TotalEntries: entries.Count,
            Rewatched: entries.Count(e => e.RewatchCount > 0),
            RewatchedEpisodes: entries.Sum(rewatchedEpisodesOf),
            Episodes: episodeEligible.Sum(WatchMath.FirstViewingEpisodes),
            Movies: entries.Count(e => WatchMath.IsMovie(e.Anime) && e.EpisodesWatched > 0),
            Rewatching: entries.Count(e => e.Status == WatchStatus.Rewatching));
    }

    // profile-stats "All-list episode progress" (design.md decision 7):
    // dropped entries are excluded outright; every other entry resolves its
    // total to its published TotalEpisodes, else the aired-so-far count when
    // known and non-zero. Failing both, a show that hasn't started airing at
    // all has nothing to progress against yet — that's a legitimate "not
    // applicable", not a data gap — so it's excluded outright too, the same
    // as a dropped entry. Anything else reaching this point (airing or
    // finished, with no published total and no stored aired rows) really is
    // missing data and is unresolved: it sits out of both sides of the
    // figure but is still returned in full (alphabetical by title) so the
    // frontend's unresolved-entries overlay can list exactly what the count
    // covers. Watched uses WatchMath.FirstViewingEpisodes, same as the Anime
    // stats Episodes figure, so a Rewatching entry counts its completed
    // first viewing rather than just the current rewatch's progress; it's
    // still clamped to the resolved total so a stored over-count can never
    // push the bar past 100%.
    private static EpisodeProgressDto BuildEpisodeProgress(List<UserAnimeEntry> entries, IReadOnlyDictionary<int, int> airedCounts)
    {
        var episodesWatched = 0;
        var episodesTotal = 0;
        var unresolvedAnime = new List<UserAnimeEntry>();

        foreach (var entry in entries.Where(e => e.Status != WatchStatus.Dropped))
        {
            var total = entry.Anime.TotalEpisodes
                ?? (airedCounts.TryGetValue(entry.AnimeId, out var aired) && aired > 0 ? aired : null);

            if (total is { } resolvedTotal)
            {
                episodesTotal += resolvedTotal;
                episodesWatched += Math.Min(WatchMath.FirstViewingEpisodes(entry), resolvedTotal);
                continue;
            }

            if (entry.Anime.AiringStatus == "not_yet_aired")
                continue;

            unresolvedAnime.Add(entry);
        }

        var unresolvedAnimeDto = unresolvedAnime
            .OrderBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .Select(e => new UnresolvedEpisodeEntryDto(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl, e.EpisodesWatched))
            .ToList();

        return new EpisodeProgressDto(episodesWatched, episodesTotal, unresolvedAnime.Count, entries.Count, unresolvedAnimeDto);
    }

    // profile-stats "Favourite seasons and years" (design.md decision 6): a
    // synthetic whole-list period spanning every air year I have, fed into
    // the same RecapRankingBuilder a recap uses, with the same whole-list
    // mean — so a season's/year's weighted score here is byte-identical to
    // the score a recap covering it reports.
    private static (List<RecapSeasonRankingDto> Seasons, List<RecapYearRankingDto> Years) BuildFavouriteSeasonsAndYears(
        List<UserAnimeEntry> entries, AnimeRankingSnapshot rankingSnapshot)
    {
        var airDated = entries.Where(e => e.Anime.AiredFrom is not null).ToList();
        if (airDated.Count == 0)
            return ([], []);

        var globalMean = RecapRankingBuilder.ScoredMean(entries);
        if (globalMean is not { } mean)
            return ([], []);

        var years = airDated.Select(e => e.Anime.AiredFrom!.Value.Year);
        var period = RecapPeriod.MultiYear(years.Min(), years.Max());

        return (
            RecapRankingBuilder.BuildSeasonRanking(airDated, period, mean, rankingSnapshot),
            RecapRankingBuilder.BuildYearRanking(airDated, period, mean, rankingSnapshot));
    }

    // All score-10 anime are shown uncapped; if that's fewer than 10, fill the
    // remainder with the next-highest score tiers, in descending order, each
    // banded and ordered by the anime-ranking capability's shared rule
    // (design.md D1/D2 via task 3.1) rather than a section-local ordering, so
    // dropped and short-form members sink to the bottom of their tier here
    // exactly as they do everywhere else the ranking is read. The tier that
    // doesn't fully fit is truncated — its full hand-orderable membership is
    // still returned (via Tiers) so the overlay can render a cut line and let
    // the user move members across it; short-form and dropped members are
    // never listed there, since the ranking places them by band and title
    // alone (design.md D8). Tiers that can never reach the list (score
    // dominance) are omitted entirely. An anime the ranking excludes
    // outright — unscored, plan-to-watch, or unaired — never appears here.
    private static TopAnimeSectionDto BuildTopAnimeSection(List<UserAnimeEntry> entries, AnimeRankingSnapshot snapshot, string mediaType)
    {
        var tierGroups = snapshot.RankedEntries
            .Where(e => TopAnimeMediaTypeScope.Matches(mediaType, e.Anime.MediaType))
            .GroupBy(e => e.MyScore!.Value)
            .OrderByDescending(g => g.Key)
            .Select(g => (Score: g.Key, Members: g.ToList()));

        var items = new List<TopAnimeEntryDto>();
        var tiers = new List<TopAnimeTierDto>();
        var slotsRemaining = TopAnimeMinimumSize;

        foreach (var (score, members) in tierGroups)
        {
            int includedCount;
            if (score == 10)
            {
                includedCount = members.Count;
                slotsRemaining = Math.Max(0, slotsRemaining - includedCount);
            }
            else
            {
                if (slotsRemaining == 0) break;
                includedCount = Math.Min(members.Count, slotsRemaining);
                slotsRemaining -= includedCount;
            }

            items.AddRange(members.Take(includedCount).Select(e => ToTopAnimeEntry(e, snapshot)));

            // design.md D8: the editor never lists short-form/dropped
            // members, so IncludedCount is capped to the listed (hand-
            // orderable) count — once the raw cut reaches past every listed
            // member and into the pinned ones, every listed row is included
            // and the frontend draws no cut line for this tier.
            var listedMembers = members.Where(e => RankBandResolver.Resolve(e) == RankBand.HandOrdered).ToList();
            var listedIncludedCount = Math.Min(includedCount, listedMembers.Count);
            tiers.Add(new TopAnimeTierDto(score, listedMembers.Select(e => ToTopAnimeEntry(e, snapshot)).ToList(), listedIncludedCount));
        }

        return new TopAnimeSectionDto(items, tiers, mediaType);
    }

    private static TopAnimeEntryDto ToTopAnimeEntry(UserAnimeEntry e, AnimeRankingSnapshot snapshot) =>
        new(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl, e.MyScore!.Value, snapshot.RankOf(e.AnimeId)!.Value);

    // No tiers, no cut line, no cap: every entry with a rewatch count above
    // zero, most-rewatched first. Ties break by title alone — the same
    // tie-break vocabulary as TopAnimeOrdering, but over the raw Title rather
    // than display title so the order doesn't shift with title-preference
    // display logic.
    private static RewatchedSectionDto BuildRewatchedSection(List<UserAnimeEntry> entries, string mediaType)
    {
        var items = entries
            .Where(e => e.RewatchCount > 0 && TopAnimeMediaTypeScope.Matches(mediaType, e.Anime.MediaType))
            .OrderByDescending(e => e.RewatchCount)
            .ThenBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .Select(ToRewatchedEntry)
            .ToList();

        return new RewatchedSectionDto(items, mediaType);
    }

    private static RewatchedEntryDto ToRewatchedEntry(UserAnimeEntry e) =>
        new(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl, e.RewatchCount, e.MyScore);

    // Each predicate below is the owning section's own membership rule —
    // BuildTopAnimeSection's ranking membership, BuildRewatchedSection's
    // RewatchCount > 0 — rather than a third copy of either, so "offered" and
    // "non-empty" cannot disagree (add-time-spent-and-trim-empty-scopes
    // design.md D2). The rule is deliberately one-sided: a type is offered
    // when it has entries, not only when selecting it would also narrow what
    // All shows (design.md D2's rejection of the my-list filters' two-sided
    // rule).
    private static ScopeOptionsDto BuildScopeOptions(List<UserAnimeEntry> entries, AnimeRankingSnapshot snapshot)
    {
        var topAnime = TopAnimeMediaTypeScope.MediaTypes
            .Where(scope => snapshot.RankedEntries.Any(e => TopAnimeMediaTypeScope.Matches(scope, e.Anime.MediaType)))
            .ToList();
        var rewatched = TopAnimeMediaTypeScope.MediaTypes
            .Where(scope => entries.Any(e => e.RewatchCount > 0 && TopAnimeMediaTypeScope.Matches(scope, e.Anime.MediaType)))
            .ToList();
        return new ScopeOptionsDto(topAnime, rewatched);
    }

    // The items come from the same scored list the buckets count, so each
    // score's items number exactly its bucket's count (add-profile-score-board
    // design.md D1/D2). They go out in anime-id order so the payload is
    // stable; the board orders each slot itself, as the recap's does.
    private static ScoreDistributionDto BuildScoreDistribution(List<UserAnimeEntry> entries, AnimeRankingSnapshot rankingSnapshot)
    {
        var scored = entries.Where(e => e.MyScore is not null).ToList();
        var counts = scored.GroupBy(e => e.MyScore!.Value).ToDictionary(g => g.Key, g => g.Count());

        var buckets = Enumerable.Range(1, 10)
            .Select(score => new ScoreDistributionBucketDto(score, counts.GetValueOrDefault(score)))
            .ToList();

        var meanScore = scored.Count > 0 ? Math.Round(scored.Average(e => e.MyScore!.Value), 2) : (double?)null;

        var items = scored
            .OrderBy(e => e.AnimeId)
            .Select(e => new ScoreBoardItemDto(
                e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl,
                e.MyScore!.Value, rankingSnapshot.RankOf(e.AnimeId)))
            .ToList();

        return new ScoreDistributionDto(buckets, meanScore, items);
    }

    private static (List<OpinionDivergenceItemDto> TheyLikedItIDidnt, List<OpinionDivergenceItemDto> ILikedItTheyDidnt)
        BuildOpinionDivergence(List<UserAnimeEntry> entries)
    {
        if (ScoreDivergence.TryCompute(entries) is not { } context)
            return ([], []);

        var rated = entries.Where(e => e.MyScore is not null && e.Anime.MalScore is not null).ToList();

        // divergence > 0 means MAL sits further above its mean than I sit
        // above mine — a "they liked it more than I did" direction; < 0 is
        // the reverse (design.md decision 3).
        var scored = rated
            .Select(e => (Entry: e, Divergence: context.DivergenceOf(e)))
            .ToList();

        var theyLikedItIDidnt = scored
            .Where(x => ScoreDivergence.IsTheyLikedItIDidnt(x.Entry, x.Divergence))
            .OrderByDescending(x => x.Divergence)
            .ThenBy(x => x.Entry.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => ToDivergenceItem(x.Entry))
            .ToList();

        var iLikedItTheyDidnt = scored
            .Where(x => ScoreDivergence.IsILikedItTheyDidnt(x.Entry, x.Divergence))
            .OrderByDescending(x => -x.Divergence)
            .ThenBy(x => x.Entry.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => ToDivergenceItem(x.Entry))
            .ToList();

        return (theyLikedItIDidnt, iLikedItTheyDidnt);
    }

    private static OpinionDivergenceItemDto ToDivergenceItem(UserAnimeEntry e) =>
        new(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl, e.MyScore!.Value, e.Anime.MalScore!.Value, e.Status.IsScoreRevealable());
}
