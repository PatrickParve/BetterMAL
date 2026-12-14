using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Season;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>Every slide fact of a year's Wrapped (add-year-wrapped design.md D2, D4-D7),
/// worked out from one read of its period. Pure, like <see cref="TasteStatsBuilder"/>: it
/// takes what <see cref="RecapPeriodReader"/> read, my stored series and the app's time
/// zone, and does no I/O. The period's anime are the recap's own included set under What
/// I watched, and every figure reuses the recap's builders over them, so a Wrapped can
/// never count an anime, an hour or a day differently from the recap. <c>Songs</c> are
/// left empty here: <see cref="WrappedSongs"/> chooses whose songs are read, and the
/// service reads them.</summary>
public static class WrappedBuilder
{
    /// <summary>The Opening slide shows this many of the period's anime.</summary>
    public const int OpeningPictureCount = 6;

    /// <summary>The Top 5 holds at most this many picks...</summary>
    public const int TopFiveSize = 5;

    /// <summary>...and is left out below this many.</summary>
    public const int TopFiveMinimum = 2;

    /// <summary>A genre slide is shown only when its favourite is scored this high or
    /// higher.</summary>
    public const int GenreFavouriteMinimumScore = 8;

    /// <summary>Beside its favourite, a genre slide draws its songs from this many more
    /// picks of the genre.</summary>
    public const int GenreOthersCount = 2;

    /// <summary>A rewatch is a rewatched favourite when scored this high or higher.</summary>
    public const int RewatchedFavouriteMinimumScore = 8;

    /// <summary>The Longest streak slide needs a streak of this many days or more.</summary>
    public const int LongestStreakMinimumDays = 2;

    /// <summary>The Longest streak slide shows this many of the streak's anime.</summary>
    public const int LongestStreakAnimeCount = 3;

    /// <summary>The genre slides' genres, in slide order, as MyAnimeList names them.</summary>
    public static readonly IReadOnlyList<string> FavouriteGenres = ["Romance", "Action", "Isekai", "Fantasy", "Drama"];

    private const string RewatchStartSuffix = "-> Rewatching";

    public static WrappedDto Build(
        RecapPeriodData data, SeriesRankingIndex seriesIndex, IBroadcastLocalTimeConverter localTimeConverter)
    {
        var period = data.Period;
        var (start, end) = period.DateRange;
        var snapshot = data.RankingSnapshot;
        var included = data.Included;
        var includedById = included.ToDictionary(e => e.AnimeId);

        // design.md D6/D7: each anime's time in the period, by the very figure the
        // recap's stat block sums, so Hours watched, the opening's pictures and the top
        // series all read one number.
        var periodTime = included.ToDictionary(e => e.AnimeId, e => PeriodTimeOf(e, data));

        // Hours watched and the hot takes: the recap's stat block over the period. The
        // Wrapped has no Currently watching figure, so no aired set is passed.
        var stats = RecapStatsBuilder.Build(included, data.WholeList, [], data.WatchLog, data.Filter);

        // design.md D4: the picks are the scored first watches, in my ranking's order.
        var rewatchStartIds = RewatchStartIds(data.LogRows);
        var picks = InRankOrder(
                included.Where(e => e.MyScore is not null && IsFirstWatch(e, period, rewatchStartIds)), snapshot)
            .ToList();

        var watchingDays = TasteStatsBuilder.WatchingDays(data.LogRows, included, localTimeConverter, snapshot);
        var wholeListMean = RecapRankingBuilder.ScoredMean(data.WholeList);

        return new WrappedDto(
            period.StartYear,
            start,
            end,
            included.Count,
            OpeningPictures(included, periodTime, snapshot),
            stats.TimeSpentSeconds > 0
                ? new WrappedHoursDto(stats.TimeSpentSeconds, stats.EpisodesWatched, stats.MoviesWatched)
                : null,
            TopSeries(included, periodTime, seriesIndex),
            BusiestDay(watchingDays, includedById),
            LongestStreak(watchingDays, includedById, snapshot),
            // Most-watched order, whole: an unscored studio or genre can lead it.
            TasteStatsBuilder.Genres(included, wholeListMean, snapshot).FirstOrDefault(),
            TasteStatsBuilder.Studios(included, wholeListMean, snapshot).FirstOrDefault(),
            stats.HotTakes,
            picks.Count > 0 ? ToAnime(picks[0], snapshot) : null,
            SeasonFavourites(period, picks, snapshot),
            picks.FirstOrDefault(e => WatchMath.IsMovie(e.Anime)) is { } movie ? ToAnime(movie, snapshot) : null,
            GenreFavourites(picks, snapshot),
            RewatchedFavourites(included, rewatchStartIds, snapshot),
            picks.Count >= TopFiveMinimum ? picks.Take(TopFiveSize).Select(e => ToAnime(e, snapshot)).ToList() : [],
            Songs: []);
    }

    /// <summary>Whether an anime of the period was first watched in it (design.md D4,
    /// year-wrapped "First watches"). It was not when I completed it before the period,
    /// or when it has no completion inside the period and is being rewatched: its status
    /// is Rewatching, or the period's log moves it to Rewatching. A completion inside the
    /// period is a first watch even if a rewatch followed it.</summary>
    public static bool IsFirstWatch(UserAnimeEntry entry, RecapPeriod period, IReadOnlySet<int> rewatchStartIds)
    {
        var (start, end) = period.DateRange;
        if (entry.CompletedAt is { } completed)
        {
            if (completed < start)
                return false;
            if (completed <= end)
                return true;
        }

        return entry.Status != WatchStatus.Rewatching && !rewatchStartIds.Contains(entry.AnimeId);
    }

    /// <summary>The anime the given log rows move to Rewatching. "Rewatching -> Completed"
    /// is never logged, so the start of a rewatch is its only dated signal.</summary>
    public static HashSet<int> RewatchStartIds(IEnumerable<ActivityLog> logRows) =>
        logRows
            .Where(row => row.ChangeType == ActivityChangeType.StatusChanged
                && row.ChangeDetail?.EndsWith(RewatchStartSuffix, StringComparison.Ordinal) == true)
            .Select(row => row.AnimeId)
            .ToHashSet();

    // The period's seconds and episodes of one anime, both from the one figure. A film is
    // one episode a viewing, so it counts in a series' episodes as in its time (the
    // user's word, 2026-12-13); only Hours watched lists films apart.
    private static (long Seconds, int Episodes) PeriodTimeOf(UserAnimeEntry entry, RecapPeriodData data)
    {
        var figure = RecapStatsBuilder.EntryEpisodeFigure(entry, data.Filter, data.WatchLog);
        return ((long)figure * WatchMath.EpisodeSeconds(entry.Anime), figure);
    }

    // design.md D7: by time, not rank, so the opening never names the #1 before its reveal.
    private static List<WrappedAnimeDto> OpeningPictures(
        List<UserAnimeEntry> included, Dictionary<int, (long Seconds, int Episodes)> periodTime,
        AnimeRankingSnapshot snapshot) =>
        included
            .OrderByDescending(e => periodTime[e.AnimeId].Seconds)
            .ThenBy(e => GroupRanking.RankKey(snapshot, e.AnimeId))
            .ThenBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.AnimeId)
            .Take(OpeningPictureCount)
            .Select(e => ToAnime(e, snapshot))
            .ToList();

    private sealed record SeriesCandidate(
        int Id, string Title, string? EnglishTitle, string? PictureUrl, long Seconds, int Episodes, List<int> AnimeIds);

    // design.md D6: every stored series whose main line has period time, plus every anime
    // of the period with no stored series as a series of its own. The most time wins, and
    // equal times go to the title.
    private static WrappedTopSeriesDto? TopSeries(
        List<UserAnimeEntry> included, Dictionary<int, (long Seconds, int Episodes)> periodTime,
        SeriesRankingIndex seriesIndex)
    {
        var stored = seriesIndex
            .PeriodTimeSeries(animeId => periodTime.GetValueOrDefault(animeId))
            .Select(s => new SeriesCandidate(s.SeriesId, s.Title, s.EnglishTitle, s.PictureUrl, s.Seconds, s.Episodes, s.AnimeIds));
        var alone = included
            .Where(e => !seriesIndex.HasSeries(e.AnimeId) && periodTime[e.AnimeId].Seconds > 0)
            .Select(e => new SeriesCandidate(
                e.AnimeId, e.Anime.Title, e.Anime.EnglishTitle, e.Anime.PictureUrl,
                periodTime[e.AnimeId].Seconds, periodTime[e.AnimeId].Episodes, [e.AnimeId]));

        return stored.Concat(alone)
            .OrderByDescending(c => c.Seconds)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id)
            .Select(c => new WrappedTopSeriesDto(c.Title, c.EnglishTitle, c.PictureUrl, c.Seconds, c.Episodes, c.AnimeIds))
            .FirstOrDefault();
    }

    // The watching days' first top day, with every one of its anime, in the day's order.
    private static WrappedBusiestDayDto? BusiestDay(
        RecapWatchingDaysDto? watchingDays, Dictionary<int, UserAnimeEntry> includedById)
    {
        if (watchingDays is null)
            return null;

        var day = watchingDays.Days.Single(d => d.Date == watchingDays.TopDays[0]);
        var anime = day.Anime
            .Select(a =>
            {
                var metadata = includedById[a.AnimeId].Anime;
                return new WrappedDayAnimeDto(a.AnimeId, metadata.Title, metadata.EnglishTitle, metadata.PictureUrl, a.Episodes);
            })
            .ToList();
        return new WrappedBusiestDayDto(day.Date, day.Episodes, anime);
    }

    // The watching days' longest streak when it spans two days or more, its episodes
    // summed over its days, and the anime I watched most of across them.
    private static WrappedStreakDto? LongestStreak(
        RecapWatchingDaysDto? watchingDays, Dictionary<int, UserAnimeEntry> includedById, AnimeRankingSnapshot snapshot)
    {
        if (watchingDays is null || watchingDays.LongestStreak.Days < LongestStreakMinimumDays)
            return null;

        var streak = watchingDays.LongestStreak;
        var days = watchingDays.Days.Where(d => d.Date >= streak.Start && d.Date <= streak.End).ToList();
        var anime = days
            .SelectMany(d => d.Anime)
            .GroupBy(a => a.AnimeId)
            .Select(g => (Entry: includedById[g.Key], Episodes: g.Sum(a => a.Episodes)))
            .OrderByDescending(x => x.Episodes)
            .ThenBy(x => GroupRanking.RankKey(snapshot, x.Entry.AnimeId))
            .ThenBy(x => x.Entry.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Entry.AnimeId)
            .Take(LongestStreakAnimeCount)
            .Select(x => ToAnime(x.Entry, snapshot))
            .ToList();
        return new WrappedStreakDto(streak.Days, streak.Start, streak.End, days.Sum(d => d.Episodes), anime);
    }

    // For each season of the Wrapped's year, Winter to Fall, the first pick that started
    // airing in it. An anime of last year's Fall, finished in late December, is none of
    // this year's.
    private static List<WrappedSeasonFavouriteDto> SeasonFavourites(
        RecapPeriod period, List<UserAnimeEntry> picks, AnimeRankingSnapshot snapshot) =>
        period.SeasonPoints
            .Select(point => (Point: point, Pick: picks.FirstOrDefault(e =>
                e.Anime.AiredFrom is { } aired && SeasonCalendar.GetSeasonFor(aired) == point)))
            .Where(x => x.Pick is not null)
            .Select(x => new WrappedSeasonFavouriteDto(x.Point.Year, x.Point.Season, ToAnime(x.Pick!, snapshot)))
            .ToList();

    // For each genre slide in order, the first pick carrying the genre, exactly as
    // MyAnimeList names it, kept only when scored 8 or higher, with the genre's next
    // picks for its songs.
    private static List<WrappedGenreFavouriteDto> GenreFavourites(List<UserAnimeEntry> picks, AnimeRankingSnapshot snapshot)
    {
        var favourites = new List<WrappedGenreFavouriteDto>();
        foreach (var genre in FavouriteGenres)
        {
            var carrying = picks
                .Where(e => e.Anime.Genres?.Contains(genre, StringComparer.Ordinal) == true)
                .Take(1 + GenreOthersCount)
                .ToList();
            if (carrying.Count == 0 || carrying[0].MyScore < GenreFavouriteMinimumScore)
                continue;

            favourites.Add(new WrappedGenreFavouriteDto(
                genre, ToAnime(carrying[0], snapshot), carrying.Skip(1).Select(e => ToAnime(e, snapshot)).ToList()));
        }

        return favourites;
    }

    // design.md D5: anime of the period the log moves to Rewatching inside it, scored 8 or
    // higher, in my ranking's order. Being in the period means something was watched or
    // completed in it, so a move to Rewatching with nothing watched is not a rewatch.
    private static List<WrappedAnimeDto> RewatchedFavourites(
        List<UserAnimeEntry> included, HashSet<int> rewatchStartIds, AnimeRankingSnapshot snapshot) =>
        InRankOrder(
                included.Where(e => rewatchStartIds.Contains(e.AnimeId) && e.MyScore >= RewatchedFavouriteMinimumScore),
                snapshot)
            .Select(e => ToAnime(e, snapshot))
            .ToList();

    // My ranking's order: a higher score first, my hand order within a score, then the
    // title as the last resort for an anime the ranking does not place.
    private static IEnumerable<UserAnimeEntry> InRankOrder(IEnumerable<UserAnimeEntry> entries, AnimeRankingSnapshot snapshot) =>
        entries
            .OrderBy(e => GroupRanking.RankKey(snapshot, e.AnimeId))
            .ThenBy(e => e.Anime.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.AnimeId);

    private static WrappedAnimeDto ToAnime(UserAnimeEntry entry, AnimeRankingSnapshot snapshot) =>
        new(entry.AnimeId, entry.Anime.Title, entry.Anime.EnglishTitle, entry.Anime.PictureUrl,
            entry.Anime.MediaType, entry.MyScore, snapshot.RankOf(entry.AnimeId));
}
