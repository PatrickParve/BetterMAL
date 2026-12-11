namespace AnimeTracker.Api.Services.Games;

/// <summary>One card of a game in play (add-timeline-game design.md D6/D8): which
/// anime, its picture, its type and its two titles, each without a year in brackets
/// at its end. Nothing on it says when the anime started.</summary>
public record TimelineCardDto(int AnimeId, string Title, string? EnglishTitle, string? PictureUrl, string? MediaType);

/// <summary>A game in progress: its five cards in the order they were dealt. How
/// they've been arranged since lives in the browser (design D3).</summary>
public record TimelineGameDto(int Id, List<TimelineCardDto> Cards);

/// <summary>What opening either page needs: the game in progress, if any, the years
/// to offer, and two posters of popular anime for the Games tile and the setup
/// screen.</summary>
public record TimelineStateDto(TimelineGameDto? Game, GameYearsDto? Years, List<string> Pictures);

/// <summary>A check: the game's five anime in the order on screen, earliest first.
/// Null only when the body leaves it out, which is no order at all.</summary>
public record TimelineCheckRequest(List<int>? Order);

/// <summary>One card of a checked game: its full titles, the month (1 to 12) and year
/// it started, whether it's on my list, and whether it was in the right place.
/// <see cref="Year"/> and <see cref="Month"/> are null only for an anime whose start
/// date has gone since it was dealt, which then sorts last.</summary>
public record TimelineCheckedCardDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    int? Year,
    int? Month,
    bool InMyList,
    bool RightPlace);

/// <summary>A checked game (design D7): how many cards were in the right place, the
/// order that was checked, and the cards in the real order, earliest first.</summary>
public record TimelineCheckDto(int RightPlaces, List<int> Placed, List<TimelineCheckedCardDto> Cards);
