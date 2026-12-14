using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Taste;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>One anime as a Wrapped slide shows it (add-year-wrapped design.md D2).
/// <c>MyRank</c> is its place in my whole ranking, null where the ranking does not
/// place it.</summary>
public record WrappedAnimeDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    int? MyScore,
    int? MyRank);

/// <summary>The period's time spent, with the episodes and films behind it, by the
/// recap's own stat block rules: films count in the time and not in the episodes.</summary>
public record WrappedHoursDto(long TimeSpentSeconds, int Episodes, int Films);

/// <summary>The series I spent the most time on in the period (design.md D6), named and
/// pictured as the series is everywhere else, or as its one anime when it has no stored
/// series. <c>Episodes</c> counts a film as one episode, as its time counts it.
/// <c>AnimeIds</c> are
/// its anime with time in the period, most first: the anime its songs come from.</summary>
public record WrappedTopSeriesDto(
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    long TimeSpentSeconds,
    int Episodes,
    List<int> AnimeIds);

/// <summary>One anime of the busiest day, with its episodes that day.</summary>
public record WrappedDayAnimeDto(int AnimeId, string Title, string? EnglishTitle, string? PictureUrl, int Episodes);

/// <summary>The period's biggest day (taste-stats "The biggest day of a period") and
/// every anime of it, in the day's order: most episodes that day first, then my
/// ranking's order, then the title.</summary>
public record WrappedBusiestDayDto(DateOnly Date, int Episodes, List<WrappedDayAnimeDto> Anime);

/// <summary>The period's longest streak of watching days, of two days or more, the
/// episodes across it, and up to three of the anime I watched most of during it: most
/// episodes first, then my ranking's order, then the title.</summary>
public record WrappedStreakDto(int Days, DateOnly Start, DateOnly End, int Episodes, List<WrappedAnimeDto> Anime);

/// <summary>My favourite first watch among the anime that started airing in one season
/// of the Wrapped's year.</summary>
public record WrappedSeasonFavouriteDto(int Year, string Season, WrappedAnimeDto Anime);

/// <summary>My favourite first watch carrying one genre, scored 8 or higher, and
/// <c>Others</c>, my next two first watches carrying it, whatever their score, for the
/// slide's songs.</summary>
public record WrappedGenreFavouriteDto(string Genre, WrappedAnimeDto Anime, List<WrappedAnimeDto> Others);

/// <summary>One song a slide can play (design.md D16): a stored opening or ending with
/// audio, played by the browser straight from AnimeThemes' audio host. <c>ThemeId</c> is
/// AnimeThemes' own id, which names the song within its anime.</summary>
public record WrappedSongDto(
    int AnimeId,
    int ThemeId,
    AnimeThemeKind Kind,
    string Label,
    string? SongTitle,
    List<string> Artists,
    string AudioUrl);

/// <summary>Every song of one anime, openings before endings, each by number, as its own
/// page lists them.</summary>
public record WrappedSongGroupDto(int AnimeId, List<WrappedSongDto> Songs);

/// <summary>A year's Wrapped (<c>GET /api/wrapped/{year}</c>, add-year-wrapped design.md
/// D2): every slide's facts, already picked, over the year's Wrapped period, 20 December
/// of the year before through 19 December. A slide whose field is null or empty has
/// nothing to show. <c>HotTakes</c> are all of the period's, in the recap's order,
/// because only the client knows which MyAnimeList scores it may show. Favourites are
/// first watches in my ranking's order (design.md D4), and the same anime may be picked
/// on several slides. <c>Songs</c> hold every song of every anime any slide may draw its
/// music from, one group per anime with a song; it is empty when the songs catalogue
/// has never finished a refresh.</summary>
public record WrappedDto(
    int Year,
    DateOnly Start,
    DateOnly End,
    int AnimeCount,
    List<WrappedAnimeDto> OpeningPictures,
    WrappedHoursDto? Hours,
    WrappedTopSeriesDto? TopSeries,
    WrappedBusiestDayDto? BusiestDay,
    WrappedStreakDto? LongestStreak,
    TasteGenreDto? FavouriteGenre,
    TasteStudioDto? TopStudio,
    List<RecapHotTakeDto> HotTakes,
    WrappedAnimeDto? TopShow,
    List<WrappedSeasonFavouriteDto> SeasonFavourites,
    WrappedAnimeDto? FavouriteMovie,
    List<WrappedGenreFavouriteDto> GenreFavourites,
    List<WrappedAnimeDto> RewatchedFavourites,
    List<WrappedAnimeDto> TopFive,
    List<WrappedSongGroupDto> Songs);

/// <summary>One year that has a Wrapped (<c>GET /api/wrapped/years</c>), with the number
/// of anime its period holds.</summary>
public record WrappedYearDto(int Year, int Count);
