using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Wrapped;

// The parts of a year's story (redesign-wrapped-data design.md D2). They name their anime by
// id alone. A part whose own rule finds nothing is absent: it is never there with a zero, an
// empty list or a guess.

/// <summary>The time I spent on one anime of the period, in the period.</summary>
public record WrappedStoryTimeDto(int AnimeId, long Seconds);

/// <summary>The time I spent in the period, with the episodes and films behind it, by the
/// recap's own stat block rules: films count in the time and not in the episodes.</summary>
public record WrappedStoryHoursDto(long Seconds, int Episodes, int Films);

/// <summary>One calendar month and the anime I finished in it inside the period, in the
/// order I finished them.</summary>
public record WrappedStoryMonthDto(int Year, int Month, List<int> AnimeIds);

/// <summary>An anime I finished and the day I did.</summary>
public record WrappedStoryFinishDto(int AnimeId, DateOnly Date);

/// <summary>The thirteen months the period touches, December to December, the ones with
/// nothing finished included. <c>BiggestIndex</c> is the biggest one's place among them:
/// most anime, then most time spent on them in the period, then the earlier.
/// <c>BiggestEpisodes</c> is the episodes I watched in it, absent when the activity log
/// doesn't cover it. <c>First</c> and <c>Last</c> are the first and the last anime I
/// finished; a year with one has no last.</summary>
public record WrappedStoryMonthsDto(
    List<WrappedStoryMonthDto> Months,
    int BiggestIndex,
    int? BiggestEpisodes,
    WrappedStoryFinishDto? First,
    WrappedStoryFinishDto? Last);

/// <summary>The series I spent the most time on in the period, a film counting as one
/// episode. <c>AnimeIds</c> are its anime with time in the period, most first, and
/// <c>Count</c> how many there are. <c>NamesakeId</c> is the one it is named after, or the
/// one with the most time when I watched none that is.</summary>
public record WrappedStorySeriesDto(
    string Title,
    string? EnglishTitle,
    long Seconds,
    int Episodes,
    int Count,
    List<int> AnimeIds,
    int NamesakeId);

/// <summary>A watching day and its episodes.</summary>
public record WrappedStoryDayDto(DateOnly Date, int Episodes);

/// <summary>The period's watching days, as the recap counts them (taste-stats "A period's
/// watching days"): how many, their episodes in all and a day, and the busiest weekday,
/// 1 (Monday) to 7 (Sunday), with its episodes.</summary>
public record WrappedStoryWatchingDaysDto(
    int Count,
    int Episodes,
    double PerDay,
    int IsoWeekday,
    int WeekdayEpisodes,
    List<WrappedStoryDayDto> Days);

/// <summary>One anime of the busiest day, with its episodes and whole minutes that
/// day.</summary>
public record WrappedStoryDayAnimeDto(int AnimeId, int Episodes, int Minutes);

/// <summary>The watching day with the most time, not the most episodes (design.md D5), and
/// what it was made of, most time first. The anime's minutes add up to the day's.</summary>
public record WrappedStoryBusiestDayDto(
    DateOnly Date,
    int Episodes,
    int Minutes,
    int Count,
    List<WrappedStoryDayAnimeDto> Anime);

/// <summary>The most episodes of one anime on one day.</summary>
public record WrappedStoryBingeDto(DateOnly Date, int AnimeId, int Episodes);

/// <summary>The period's longest run of watching days, two or more: every day of it, its
/// episodes, its anime by the episodes I watched of each during it, most first, and the
/// biggest binge among its days, absent when no anime had two episodes on one.</summary>
public record WrappedStoryStreakDto(
    DateOnly Start,
    DateOnly End,
    int Episodes,
    List<WrappedStoryDayDto> Days,
    List<int> AnimeIds,
    WrappedStoryBingeDto? Binge);

/// <summary>The period's most-watched genre and how many of its anime carry it.
/// <c>AnimeIds</c> are all of them, the year's top show too, in an order that means nothing
/// (design.md D7). <c>FrontIds</c> are those that may stand in front of the others, none of
/// them from the Top 5: the best-ranked that has a song first, or the best-ranked when none
/// has, then the rest in an order that means as little.</summary>
public record WrappedStoryGenreDto(string Name, int Count, List<int> AnimeIds, List<int> FrontIds);

/// <summary>The period's most-watched studio and how many of its anime it made.
/// <c>AnimeIds</c> are those but the top show, the best-ranked outside the Top 5 first, then
/// the others in my ranking's order.</summary>
public record WrappedStoryStudioDto(string Name, int Count, List<int> AnimeIds);

/// <summary>The period's hottest take of those whose MyAnimeList score may be shown.</summary>
public record WrappedStoryTakeDto(int AnimeId, int MyScore, double MalScore);

/// <summary>My best-ranked anime of one season of the year, winter to fall, whenever I
/// finished it.</summary>
public record WrappedStorySeasonDto(string Season, int AnimeId);

/// <summary>An anime that is my favourite of these genres.</summary>
public record WrappedStoryGenreFavouriteDto(List<string> Genres, int AnimeId);

/// <summary>An anime I rewatched. <c>Times</c> is how often, absent when that isn't known
/// (design.md D6).</summary>
public record WrappedStoryRewatchedAnimeDto(int AnimeId, int? Times);

/// <summary>The period's anime I rewatched and scored 8 or higher, in my ranking's order,
/// without the top show, and how many there are with it.</summary>
public record WrappedStoryRewatchedDto(int Count, List<WrappedStoryRewatchedAnimeDto> Anime);

/// <summary>My favourite film of the period.</summary>
public record WrappedStoryMovieDto(int AnimeId);

/// <summary>What else the top show won, each named here because no part told before it may
/// (design.md D11): the favourite movie, these genres, this season, the hottest take, the top
/// series when it is that series' only anime of the period, and how often I rewatched it,
/// when known.</summary>
public record WrappedStoryWonDto(bool Movie, List<string> Genres, string? Season, bool Take, bool Series, int? Times);

/// <summary>The year's top show and what else it won.</summary>
public record WrappedStoryTopShowDto(int AnimeId, WrappedStoryWonDto Won);

/// <summary>One of an anime's landscapes: TMDB's full-size file, and how many pixels wide it
/// is.</summary>
public record WrappedStoryLandscapeDto(string Url, int Width);

/// <summary>A stored opening or ending with audio. <c>ThemeId</c> is AnimeThemes' own id for
/// it. The browser plays it straight from AnimeThemes' audio host.</summary>
public record WrappedStorySongDto(
    int ThemeId,
    AnimeThemeKind Kind,
    string Label,
    string? SongTitle,
    List<string> Artists,
    string AudioUrl);

/// <summary>An anime of the period, or one that only a part names. <c>Rank</c> is its place in
/// my ranking, absent for one I never scored. <c>IsAnswer</c> says that it answers a part of
/// the story, so that wherever it only decorates it can appear in one of its
/// <c>OtherPictures</c>, which are given for the answers and the longest streak's anime
/// (design.md D8). <c>Show</c> is where its <c>Landscapes</c> come from, "tv/1234" or else
/// "movie/1234", the same for every season of one show, and absent with no TMDB id. They come
/// best first (D9). <c>Songs</c> are its openings, then its endings, each by number.</summary>
public record WrappedStoryAnimeDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int? MyScore,
    int? Rank,
    bool IsAnswer,
    List<string> OtherPictures,
    string? Show,
    List<WrappedStoryLandscapeDto> Landscapes,
    List<WrappedStorySongDto> Songs);

/// <summary>What a year's Wrapped tells, apart from how it looks. <c>Anime</c> holds every
/// anime of the period and every one a part names, each once: the period's in
/// <c>ByTime</c>'s order, then the others in my ranking's. A part's count is always the true
/// one, while its anime leave out the year's top show, which only <c>TopShow</c> and
/// <c>TopFive</c> name (design.md D11). <c>PicturesToFetch</c> is how many TMDB sets the
/// story could use that were never fetched.</summary>
public record WrappedStoryDto(
    int Year,
    DateOnly Start,
    DateOnly End,
    int AnimeCount,
    List<WrappedStoryAnimeDto> Anime,
    List<WrappedStoryTimeDto> ByTime,
    WrappedStoryHoursDto? Hours,
    WrappedStoryMonthsDto? Months,
    WrappedStorySeriesDto? TopSeries,
    WrappedStoryWatchingDaysDto? WatchingDays,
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
    List<int> TopFive,
    int PicturesToFetch);
