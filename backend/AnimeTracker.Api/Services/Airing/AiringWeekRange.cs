using AnimeTracker.Api.Services.Season;

namespace AnimeTracker.Api.Services.Airing;

/// <summary>The airing schedule's accepted date range: 1 January
/// EarliestArchiveYear through 31 December of the year after the current
/// one (design D8) — the same range the frontend's year selector and week
/// arrows offer. The page takes today from the server too, so neither ever
/// offers a week past it (add-time-zone-setting-and-fix-dates design
/// D11).</summary>
public static class AiringWeekRange
{
    /// <summary>Mirrors the frontend's AIRING_YEARS_AHEAD (AiringPage.tsx).</summary>
    public const int YearsAhead = 1;

    public static readonly DateOnly Earliest = new(SeasonCalendar.EarliestArchiveYear, 1, 1);

    public static DateOnly Latest(DateOnly localToday) => new(localToday.Year + YearsAhead, 12, 31);

    public static bool Contains(DateOnly date, DateOnly localToday) =>
        date >= Earliest && date <= Latest(localToday);
}
