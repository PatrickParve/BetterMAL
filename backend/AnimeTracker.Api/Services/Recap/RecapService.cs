using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Recap;

public class RecapService(
    IUserAnimeEntryRepository entryRepository,
    IActivityLogRepository activityLogRepository,
    ITopAnimeSelectionRepository topAnimeSelectionRepository,
    IBroadcastLocalTimeConverter localTimeConverter) : IRecapService
{
    public async Task<RecapDto> GetRecapAsync(RecapPeriod period, string filter, CancellationToken ct = default)
    {
        // The period is read and selected by the reader the year's Wrapped shares
        // (add-year-wrapped design.md D1), so the two never disagree about which
        // anime a period holds. Made per call rather than taken from the container,
        // which keeps this constructor, and every test that builds one, as it was.
        var data = await new RecapPeriodReader(
                entryRepository, activityLogRepository, topAnimeSelectionRepository, localTimeConverter)
            .ReadAsync(period, filter, ct);
        var wholeList = data.WholeList;
        var rankingSnapshot = data.RankingSnapshot;
        var included = data.Included;
        var effectiveFilter = data.Filter;

        // Both filters' counts for *this* period (design.md decision 2), not
        // just the one actually selected on. The aired-attributed list is
        // also what RecapStatsBuilder counts CurrentlyWatching from
        // (decision 2), so it's kept rather than reduced straight to a count.
        var watchedCount = RecapEntrySelector.Select(wholeList, period, RecapTimeFilter.Watched, data.WatchedAnimeIds).Count;
        var airedIncluded = RecapEntrySelector.Select(wholeList, period, RecapTimeFilter.Aired);
        var airedCount = airedIncluded.Count;

        var stats = RecapStatsBuilder.Build(included, wholeList, airedIncluded, data.PeriodFigures, effectiveFilter);
        var items = included
            .Select(e => ToRow(e, rankingSnapshot))
            .OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var (seasonRanking, yearRanking, seasonTimeRanking, yearTimeRanking) =
            BuildRankings(included, period, effectiveFilter, wholeList, rankingSnapshot);

        var highlights = BuildHighlights(included, wholeList, rankingSnapshot, data.PeriodEpisodes);

        return new RecapDto(
            period.Mode, period.StartYear, period.EndYear, period.Season, effectiveFilter,
            watchedCount, airedCount, stats, items, seasonRanking, yearRanking,
            seasonTimeRanking, yearTimeRanking, highlights);
    }

    // taste-stats / list-recaps "Recap highlights row": every figure is over `included`,
    // the recap's own counted set — the stat block's, so the top 10's media-type
    // narrowing, which only the client applies, never changes them — ranked on the
    // whole list's mean score and the whole-list ranking snapshot, like the rankings
    // above. The biggest day and the watching days read the period's counted episodes
    // already worked out, so they make no query of their own and are built once. Genres
    // go out in most-watched order and studios in highest-rated order, whole: the client
    // reads the first of each for its card and the lot for the lists those cards open.
    private static RecapHighlightsDto BuildHighlights(
        List<UserAnimeEntry> included, List<UserAnimeEntry> wholeList, AnimeRankingSnapshot rankingSnapshot,
        List<CountedEpisode> periodEpisodes)
    {
        var wholeListMean = RecapRankingBuilder.ScoredMean(wholeList);

        var genres = TasteStatsBuilder.Genres(included, wholeListMean, rankingSnapshot);
        var studios = TasteStatsBuilder.Studios(included, wholeListMean, rankingSnapshot)
            .Where(s => s.ScoreRank is not null)
            .OrderBy(s => s.ScoreRank)
            .ToList();
        var hiddenGem = TasteStatsBuilder.HiddenGems(included, rankingSnapshot, limit: 1).FirstOrDefault();
        var watchingDays = TasteStatsBuilder.WatchingDays(periodEpisodes, included, rankingSnapshot);
        var biggestDay = TasteStatsBuilder.BiggestDay(watchingDays, included);

        return new RecapHighlightsDto(genres, studios, hiddenGem, biggestDay, watchingDays);
    }

    // design.md decision "Bayesian ranking of seasons and years" + tasks.md
    // 4.4: season ranking on multi-year/yearly under "aired" only; year
    // ranking on multi-year under "aired" only; neither on a season recap
    // (folded into effectiveFilter's own gate below) or under "watched". The
    // time rankings (design.md decision 8) share this same eligibility gate
    // but not the score rankings' global-mean requirement, since they don't
    // need a scored anime anywhere to be meaningful — so that guard is
    // scoped to the score rankings alone.
    // rankingSnapshot is the whole-list snapshot built above, not a
    // period-scoped one — a poster's placement is its place in my whole
    // ranking, matching how MyRank is already resolved for ToRow.
    private static (
        List<RecapSeasonRankingDto> Season, List<RecapYearRankingDto> Year,
        List<RecapTimeRankingDto> SeasonTime, List<RecapTimeRankingDto> YearTime) BuildRankings(
        List<UserAnimeEntry> included, RecapPeriod period, string effectiveFilter, List<UserAnimeEntry> wholeList,
        AnimeRankingSnapshot rankingSnapshot)
    {
        var rankingEligible = effectiveFilter == RecapTimeFilter.Aired && period.Mode != RecapMode.Season;
        if (!rankingEligible)
            return ([], [], [], []);

        var globalMean = RecapRankingBuilder.ScoredMean(wholeList);
        var seasonRanking = globalMean is { } sm
            ? RecapRankingBuilder.BuildSeasonRanking(included, period, sm, rankingSnapshot)
            : [];
        var yearRanking = period.Mode == RecapMode.MultiYear && globalMean is { } ym
            ? RecapRankingBuilder.BuildYearRanking(included, period, ym, rankingSnapshot)
            : [];

        var seasonTimeRanking = RecapRankingBuilder.BuildSeasonTimeRanking(included, period);
        var yearTimeRanking = period.Mode == RecapMode.MultiYear
            ? RecapRankingBuilder.BuildYearTimeRanking(included, period)
            : [];

        return (seasonRanking, yearRanking, seasonTimeRanking, yearTimeRanking);
    }

    private static RecapRowDto ToRow(UserAnimeEntry e, AnimeRankingSnapshot rankingSnapshot) =>
        new(e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl, e.Anime.MediaType,
            e.MyScore, e.Anime.MalScore, e.Status.IsScoreRevealable(), rankingSnapshot.RankOf(e.AnimeId));
}
