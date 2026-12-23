using System.Security.Cryptography;
using System.Text;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Season;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>What a year's story picks (redesign-wrapped-data design.md D4): the favourites,
/// the genre and the studio, the hottest take and the rewatched anime, together with the
/// parts of <see cref="WrappedStoryFacts"/> that name an anime. The year's top show is held
/// back from everything told before it (D11): only its own part and the Top 5 name it. The
/// months and the genre's anime still hold it, unmarked, because they feed small pictures of
/// a whole set. Pure, and the same for every list.</summary>
public sealed record WrappedStoryPicks(
    WrappedStoryMonthsDto? Months,
    WrappedStorySeriesDto? TopSeries,
    WrappedStoryBusiestDayDto? BusiestDay,
    WrappedStoryStreakDto? Streak,
    WrappedStoryGenreDto? Genre,
    WrappedStoryStudioDto? Studio,
    WrappedStoryTakeDto? Take,
    List<WrappedStorySeasonDto> Seasons,
    List<WrappedStoryGenreFavouriteDto> GenreFavourites,
    WrappedStoryRewatchedDto? Rewatched,
    WrappedStoryMovieDto? Movie,
    WrappedStoryTopShowDto? TopShow,
    List<int> TopFive)
{
    /// <summary>The Top 5 holds at most this many favourites...</summary>
    public const int TopFiveSize = 5;

    /// <summary>...and is left out below this many.</summary>
    public const int TopFiveMinimum = 2;

    /// <summary>An anime is a genre's favourite when I scored it this high or higher.</summary>
    public const int GenreFavouriteMinimumScore = 8;

    /// <summary>An anime I rewatched is told when I scored it this high or higher.</summary>
    public const int RewatchedMinimumScore = 8;

    /// <summary>The genres a favourite is given of, in this order, as MyAnimeList names them.
    /// Another genre stands in for each that has none (design.md D12).</summary>
    public static readonly IReadOnlyList<string> FavouriteGenres = ["Romance", "Action", "Isekai", "Fantasy", "Drama"];

    /// <param name="data">The period, read under What I watched.</param>
    /// <param name="facts">Its facts, the top show still in them.</param>
    /// <param name="filedSeasons">The season MyAnimeList files each anime under. An anime no
    /// stored season list holds is absent.</param>
    /// <param name="rewatchRecords">What the log says of the anime finished in the period
    /// being rewatched, before, in and after it, oldest first.</param>
    /// <param name="logStart">When the activity log began, null while it is empty.</param>
    /// <param name="animeWithSongs">The anime that have a song to play.</param>
    /// <param name="hideScores">Whether MyAnimeList's scores are hidden.</param>
    /// <param name="localTimeConverter">The app's own time zone, which days follow.</param>
    public static WrappedStoryPicks Build(
        RecapPeriodData data, WrappedStoryFacts facts, IReadOnlyDictionary<int, (int Year, string Season)> filedSeasons,
        List<ActivityLog> rewatchRecords, DateTimeOffset? logStart, IReadOnlySet<int> animeWithSongs, bool hideScores,
        IBroadcastLocalTimeConverter localTimeConverter)
    {
        var snapshot = data.RankingSnapshot;
        var wholeListMean = RecapRankingBuilder.ScoredMean(data.WholeList);
        // Both in most-watched order, whole: one with nothing scored can lead it.
        var genres = TasteStatsBuilder.Genres(data.Included, wholeListMean, snapshot).Select(g => g.Name).ToList();
        var studios = TasteStatsBuilder.Studios(data.Included, wholeListMean, snapshot).Select(s => s.Name).ToList();

        // Every favourite is one of these, the best first.
        var favourites = WrappedPeriodFigures.InRankOrder(
                WrappedStoryFacts.FinishedIn(data).Where(e => e.MyScore is not null), snapshot)
            .ToList();
        var topFive = favourites.Take(TopFiveSize).Select(e => e.AnimeId).ToList();

        var picks = new WrappedStoryPicks(
            facts.Months,
            facts.TopSeries,
            facts.BusiestDay,
            facts.Streak,
            genres.Count > 0 ? GenreOf(genres[0], data, topFive, animeWithSongs) : null,
            studios.Count > 0 ? StudioOf(studios[0], data, topFive) : null,
            HottestTake(data, hideScores),
            SeasonFavourites(data, filedSeasons),
            FavouritesByGenre(favourites, genres),
            RewatchedIn(data, KnownRewatches(data, rewatchRecords, logStart, localTimeConverter)),
            favourites.FirstOrDefault(e => WatchMath.IsMovie(e.Anime)) is { } movie ? new WrappedStoryMovieDto(movie.AnimeId) : null,
            TopShow: null,
            topFive.Count >= TopFiveMinimum ? topFive : []);
        return topFive.Count > 0 ? picks.HoldBack(topFive[0], facts) : picks;
    }

    // --- Favourites ---

    /// <summary>For each season of the year, winter to fall, the best-ranked anime of my whole
    /// list that belongs to it, whenever I finished it and whether or not I have. My ranking
    /// leaves out what I only plan to watch. An anime belongs to the season it is filed under,
    /// or, when no stored list holds it, to the one its first air date falls in.</summary>
    public static List<WrappedStorySeasonDto> SeasonFavourites(
        RecapPeriodData data, IReadOnlyDictionary<int, (int Year, string Season)> filedSeasons)
    {
        (int Year, string Season)? SeasonOf(UserAnimeEntry entry) =>
            filedSeasons.TryGetValue(entry.AnimeId, out var filed) ? filed
            : entry.Anime.AiredFrom is { } aired ? SeasonCalendar.GetSeasonFor(aired)
            : null;

        return data.Period.SeasonPoints
            .Select(point => (point.Season, Best: data.RankingSnapshot.RankedEntries.FirstOrDefault(e => SeasonOf(e) == point)))
            .Where(s => s.Best is not null)
            .Select(s => new WrappedStorySeasonDto(s.Season, s.Best!.AnimeId))
            .ToList();
    }

    // My favourite of each of the five genres, and then of another genre for each of the five
    // that has none: the most watched first, passing over one whose best anime has won a genre
    // already, so that every added favourite is another anime (design.md D12). The five are
    // counted by genre and not by anime, so two that share a favourite leave no gap. An anime
    // comes once, with every genre it won.
    private static List<WrappedStoryGenreFavouriteDto> FavouritesByGenre(
        List<UserAnimeEntry> favourites, List<string> genresByMostWatched)
    {
        UserAnimeEntry? BestOf(string genre) =>
            favourites.FirstOrDefault(e => Carries(e.Anime.Genres, genre)) is { MyScore: >= GenreFavouriteMinimumScore } best
                ? best
                : null;

        var won = new List<(string Genre, int AnimeId)>();
        foreach (var genre in FavouriteGenres)
        {
            if (BestOf(genre) is { } best)
                won.Add((genre, best.AnimeId));
        }

        foreach (var genre in genresByMostWatched.Where(genre => !FavouriteGenres.Contains(genre)))
        {
            if (won.Count >= FavouriteGenres.Count)
                break;
            if (BestOf(genre) is { } best && won.All(w => w.AnimeId != best.AnimeId))
                won.Add((genre, best.AnimeId));
        }

        return won
            .GroupBy(w => w.AnimeId, w => w.Genre)
            .Select(anime => new WrappedStoryGenreFavouriteDto(anime.ToList(), anime.Key))
            .ToList();
    }

    // --- The genre, the studio and the take ---

    private static WrappedStoryGenreDto GenreOf(
        string genre, RecapPeriodData data, List<int> topFive, IReadOnlySet<int> animeWithSongs)
    {
        var carrying = IdsInRankOrder(data, anime => Carries(anime.Genres, genre));

        // The best-ranked with a song leads those in front, or the best-ranked when none has
        // one: sorting keeps the order of equals.
        var front = carrying.Where(id => !topFive.Contains(id)).OrderByDescending(animeWithSongs.Contains).ToList();
        var year = data.Period.StartYear;
        return new WrappedStoryGenreDto(
            genre, carrying.Count, Shuffled(carrying, $"{year}:wall"),
            [.. front.Take(1), .. Shuffled(front.Skip(1), $"{year}:front")]);
    }

    private static WrappedStoryStudioDto StudioOf(string studio, RecapPeriodData data, List<int> topFive)
    {
        var made = IdsInRankOrder(data, anime => Carries(anime.Studios, studio));
        var first = made.Where(id => !topFive.Contains(id)).Take(1).ToList();
        return new WrappedStoryStudioDto(studio, made.Count, [.. first, .. made.Where(id => !first.Contains(id))]);
    }

    // The recap picks its hot takes by the disagreement alone, hidden or not, and the story's
    // is the first of them that may be shown.
    private static WrappedStoryTakeDto? HottestTake(RecapPeriodData data, bool hideScores) =>
        RecapStatsBuilder.Build(data.Included, data.WholeList, [], data.WatchLog, data.Filter).HotTakes
            .FirstOrDefault(take => take.MalRevealed || !hideScores) is { } hottest
                ? new WrappedStoryTakeDto(hottest.AnimeId, hottest.MyScore, hottest.MalScore)
                : null;

    // Exactly as MyAnimeList names it.
    private static bool Carries(List<string>? names, string name) => names?.Contains(name, StringComparer.Ordinal) == true;

    private static List<int> IdsInRankOrder(RecapPeriodData data, Func<AnimeMetadata, bool> isOne) =>
        WrappedPeriodFigures.InRankOrder(data.Included.Where(e => isOne(e.Anime)), data.RankingSnapshot)
            .Select(e => e.AnimeId)
            .ToList();

    // An order that means nothing (design.md D7): by a hash of what it is for and the anime. An
    // anime's place depends on no other, so a new one moves none of them, and a year's order
    // is the same each time it is told.
    private static List<int> Shuffled(IEnumerable<int> animeIds, string purpose) =>
        animeIds
            .OrderBy(id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{purpose}:{id}"))), StringComparer.Ordinal)
            .ToList();

    // --- What I rewatched ---

    // The period's anime the log moves to Rewatching in it, or that have a known count.
    private static WrappedStoryRewatchedDto? RewatchedIn(RecapPeriodData data, Dictionary<int, int> knownRewatches)
    {
        var rewatchStarted = WrappedPeriodFigures.RewatchStartIds(data.LogRows);
        var rewatched = WrappedPeriodFigures.InRankOrder(
                data.Included.Where(e =>
                    e.MyScore >= RewatchedMinimumScore
                    && (rewatchStarted.Contains(e.AnimeId) || knownRewatches.ContainsKey(e.AnimeId))),
                data.RankingSnapshot)
            .Select(e => new WrappedStoryRewatchedAnimeDto(
                e.AnimeId, knownRewatches.TryGetValue(e.AnimeId, out var times) ? times : null))
            .ToList();
        return rewatched.Count > 0 ? new WrappedStoryRewatchedDto(rewatched.Count, rewatched) : null;
    }

    // How often each anime had been rewatched when the period ended, where that is known and
    // not zero (design.md D6). A stored count says nothing about when. So it is known only of
    // an anime finished in the period, whose rewatches can't be older than that, and only when
    // the log had begun by the period's last day, or they could all be younger. When the log
    // shows an anime being rewatched after the period, it is the last count logged up to the
    // period's end instead, and unknown when none was.
    private static Dictionary<int, int> KnownRewatches(
        RecapPeriodData data, List<ActivityLog> rewatchRecords, DateTimeOffset? logStart,
        IBroadcastLocalTimeConverter localTimeConverter)
    {
        var (_, end) = data.Period.DateRange;
        if (logStart is not { } began || localTimeConverter.GetLocalDate(began) > end)
            return [];

        var recordsByAnime = rewatchRecords.ToLookup(record => record.AnimeId);
        var known = new Dictionary<int, int>();
        foreach (var entry in WrappedStoryFacts.FinishedIn(data))
        {
            var records = recordsByAnime[entry.AnimeId].ToList();
            var upToTheEnd = records.Where(record => localTimeConverter.GetLocalDate(record.Timestamp) <= end).ToList();
            var count = upToTheEnd.Count == records.Count
                ? entry.RewatchCount
                : upToTheEnd.Select(record => ActivityDetail.ParseRewatchCount(record.ChangeDetail)).LastOrDefault(c => c is not null);
            if (count > 0)
                known[entry.AnimeId] = count.Value;
        }

        return known;
    }

    // --- Holding back the top show ---

    // The one place the top show leaves what is told before it (design.md D11), so that no rule
    // above has to think of it. The counts were taken before and stay true. The first and the
    // last finished, the namesake and the binge step to the next in line. Any other part with
    // no anime left is dropped, and the top show's own part says what it won. The busiest day
    // and the streak are never dropped: what they tell is a day and a run of days, with or
    // without an anime to show.
    private WrappedStoryPicks HoldBack(int topShow, WrappedStoryFacts facts)
    {
        List<int> WithoutIt(List<int> animeIds) => animeIds.Where(id => id != topShow).ToList();

        var first = facts.FirstFinished.FirstOrDefault(f => f.AnimeId != topShow);
        var last = facts.LastFinished.FirstOrDefault(f => f.AnimeId != topShow);
        return this with
        {
            // One anime can stand in on both ends of a year finished in a single day. It is
            // then the only one there is to name, which makes it the first.
            Months = Months is { } months ? months with { First = first, Last = last == first ? null : last } : null,
            TopSeries = TopSeries is { } series && WithoutIt(series.AnimeIds) is { Count: > 0 } ofSeries
                ? series with { AnimeIds = ofSeries, NamesakeId = WithoutIt(facts.Namesakes)[0] }
                : null,
            BusiestDay = BusiestDay is { } day ? day with { Anime = day.Anime.Where(a => a.AnimeId != topShow).ToList() } : null,
            Streak = Streak is { } streak
                ? streak with { AnimeIds = WithoutIt(streak.AnimeIds), Binge = facts.Binges.FirstOrDefault(b => b.AnimeId != topShow) }
                : null,
            Studio = Studio is { } studio && WithoutIt(studio.AnimeIds) is { Count: > 0 } ofStudio
                ? studio with { AnimeIds = ofStudio }
                : null,
            Take = Take?.AnimeId == topShow ? null : Take,
            Seasons = Seasons.Where(s => s.AnimeId != topShow).ToList(),
            GenreFavourites = GenreFavourites.Where(g => g.AnimeId != topShow).ToList(),
            Rewatched = Rewatched is { } rewatched && rewatched.Anime.Where(a => a.AnimeId != topShow).ToList() is { Count: > 0 } others
                ? rewatched with { Anime = others }
                : null,
            Movie = Movie?.AnimeId == topShow ? null : Movie,
            TopShow = new WrappedStoryTopShowDto(topShow, new WrappedStoryWonDto(
                Movie: Movie?.AnimeId == topShow,
                Genres: GenreFavourites.FirstOrDefault(g => g.AnimeId == topShow)?.Genres ?? [],
                Season: Seasons.FirstOrDefault(s => s.AnimeId == topShow)?.Season,
                Take: Take?.AnimeId == topShow,
                Series: TopSeries?.AnimeIds is [var only] && only == topShow,
                Times: Rewatched?.Anime.FirstOrDefault(a => a.AnimeId == topShow)?.Times)),
        };
    }
}
