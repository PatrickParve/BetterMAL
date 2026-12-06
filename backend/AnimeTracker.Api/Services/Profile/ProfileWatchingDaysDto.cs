using AnimeTracker.Api.Services.Recap;

namespace AnimeTracker.Api.Services.Profile;

/// <summary>An anime that a watching day names: the title and picture the profile's
/// watching days overlay draws its row with, looked up by id. Unlike
/// <see cref="RecapRowDto"/> it carries no score, rank or type, which the overlay
/// never reads (design.md D5).</summary>
public record WatchingDayItemDto(int AnimeId, string Title, string? EnglishTitle, string? PictureUrl);

/// <summary>One local calendar year's watching days across my whole list (taste-stats
/// "A year's watching days across my whole list"): the recap's watching-day shape, with
/// the year as its period.</summary>
public record ProfileWatchingYearDto(int Year, RecapWatchingDaysDto WatchingDays);

/// <summary>The profile's watching days: every year that holds a watching day, oldest
/// first, and each anime those days name, once (design.md D5). Every year is in one
/// payload, so stepping between years asks the server nothing. Both lists are empty
/// when no year holds a watching day.</summary>
public record ProfileWatchingDaysDto(List<ProfileWatchingYearDto> Years, List<WatchingDayItemDto> Items);
