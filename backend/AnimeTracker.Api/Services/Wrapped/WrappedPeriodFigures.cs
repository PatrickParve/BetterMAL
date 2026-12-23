using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>A series and its time in a Wrapped's period: a stored series, or an anime with
/// none as a series of its own, <c>Id</c> then being the anime's. <c>Episodes</c> counts a
/// film as one, as its time does. <c>AnimeIds</c> are its anime with time in the period,
/// most first.</summary>
internal sealed record WrappedSeriesTime(
    int Id, string Title, string? EnglishTitle, string? PictureUrl, long Seconds, int Episodes, List<int> AnimeIds);

/// <summary>What <see cref="WrappedBuilder"/> and a year's story both work out of a period by
/// the same rules (redesign-wrapped-data design.md D4), so the two can't count an anime's
/// time or name a top series differently. Pure, like them.</summary>
internal static class WrappedPeriodFigures
{
    /// <summary>A longest streak is told from this many days on.</summary>
    public const int LongestStreakMinimumDays = 2;

    private const string RewatchStartSuffix = "-> Rewatching";

    /// <summary>The period's seconds and episodes of one anime, both from the one figure the
    /// recap's stat block sums. A film is one episode a viewing, so it counts in a series'
    /// episodes as in its time (the user's word, 2026-12-13); only the hours watched list
    /// films apart.</summary>
    public static (long Seconds, int Episodes) PeriodTimeOf(UserAnimeEntry entry, RecapPeriodData data)
    {
        var figure = RecapStatsBuilder.EntryEpisodeFigure(entry, data.Filter, data.WatchLog);
        return ((long)figure * WatchMath.EpisodeSeconds(entry.Anime), figure);
    }

    /// <summary>The series with the most time in the period (add-year-wrapped design.md D6):
    /// every stored series whose main line has period time, plus every anime of the period
    /// with no stored series as a series of its own. Equal times go to the title.</summary>
    public static WrappedSeriesTime? TopSeries(
        List<UserAnimeEntry> included, Dictionary<int, (long Seconds, int Episodes)> periodTime,
        SeriesRankingIndex seriesIndex)
    {
        var stored = seriesIndex
            .PeriodTimeSeries(animeId => periodTime.GetValueOrDefault(animeId))
            .Select(s => new WrappedSeriesTime(s.SeriesId, s.Title, s.EnglishTitle, s.PictureUrl, s.Seconds, s.Episodes, s.AnimeIds));
        var alone = included
            .Where(e => !seriesIndex.HasSeries(e.AnimeId) && periodTime[e.AnimeId].Seconds > 0)
            .Select(e => new WrappedSeriesTime(
                e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl,
                periodTime[e.AnimeId].Seconds, periodTime[e.AnimeId].Episodes, [e.AnimeId]));

        return stored.Concat(alone)
            .OrderByDescending(s => s.Seconds)
            .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .FirstOrDefault();
    }

    /// <summary>My ranking's order: a higher score first, my hand order within a score, then
    /// the title as the last resort for an anime the ranking does not place.</summary>
    public static IEnumerable<UserAnimeEntry> InRankOrder(IEnumerable<UserAnimeEntry> entries, AnimeRankingSnapshot snapshot) =>
        entries
            .OrderBy(e => GroupRanking.RankKey(snapshot, e.AnimeId))
            .ThenBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.AnimeId);

    /// <summary>The anime the given log rows move to Rewatching. "Rewatching -> Completed"
    /// is never logged, so the start of a rewatch is its only dated signal.</summary>
    public static HashSet<int> RewatchStartIds(IEnumerable<ActivityLog> logRows) =>
        logRows
            .Where(row => row.ChangeType == ActivityChangeType.StatusChanged
                && row.ChangeDetail?.EndsWith(RewatchStartSuffix, StringComparison.Ordinal) == true)
            .Select(row => row.AnimeId)
            .ToHashSet();
}
