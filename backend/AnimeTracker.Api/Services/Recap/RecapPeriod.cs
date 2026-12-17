using AnimeTracker.Api.Services.Season;

namespace AnimeTracker.Api.Services.Recap;

/// <summary>The three recap period modes, as plain validated strings (like
/// <c>TopAnimeRankingType</c>) rather than a C# enum, since a controller
/// receives and echoes this as a query-string token, not a wire enum.</summary>
public static class RecapMode
{
    public const string MultiYear = "multiYear";
    public const string Yearly = "yearly";
    public const string Season = "season";

    /// <summary>A year's Wrapped period (year-wrapped design.md D1): 20 December of
    /// the year before through 19 December of the year. Deliberately not one of
    /// <see cref="SupportedValues"/>, so <c>/api/recap</c> keeps refusing it as it
    /// refuses any unknown mode; only the Wrapped's own read builds one.</summary>
    public const string Wrapped = "wrapped";

    public static readonly IReadOnlyList<string> SupportedValues = [MultiYear, Yearly, Season];

    public static bool IsSupported(string? mode) => mode is not null && SupportedValues.Contains(mode);
}

/// <summary>A recap's period: a mode plus the parameters that resolve it to
/// an inclusive date range and to the years/seasons it covers. Multi-year
/// bounds are normalised to ascending order on construction (tasks.md 2.1),
/// so a reversed range behaves exactly like the same range the right way
/// round rather than producing an empty period.</summary>
public sealed class RecapPeriod
{
    private static readonly string[] SeasonOrder = ["winter", "spring", "summer", "fall"];

    public string Mode { get; }
    public int StartYear { get; }
    public int EndYear { get; }
    public string? Season { get; }

    private RecapPeriod(string mode, int startYear, int endYear, string? season)
    {
        Mode = mode;
        StartYear = startYear;
        EndYear = endYear;
        Season = season;
    }

    public static RecapPeriod MultiYear(int startYear, int endYear) =>
        new(RecapMode.MultiYear, Math.Min(startYear, endYear), Math.Max(startYear, endYear), null);

    public static RecapPeriod Yearly(int year) => new(RecapMode.Yearly, year, year, null);

    public static RecapPeriod OfSeason(int year, string season) => new(RecapMode.Season, year, year, season);

    /// <summary>A year's Wrapped period (year-wrapped design.md D1). Its years are
    /// the one year and its season points that year's four seasons, as a yearly
    /// period's are; only its date range differs.</summary>
    public static RecapPeriod Wrapped(int year) => new(RecapMode.Wrapped, year, year, null);

    /// <summary>The Wrapped year a local date belongs to (year-wrapped design.md
    /// D3): its own year through 19 December, the next year from 20 December. The
    /// counterpart of a Wrapped period's <see cref="DateRange"/>, kept beside it so
    /// the years list and the period cannot disagree about the 20th.</summary>
    public static int WrappedYearOf(DateOnly localDate) =>
        localDate.Month == 12 && localDate.Day >= WrappedStartDay ? localDate.Year + 1 : localDate.Year;

    /// <summary>Whether a year's Wrapped may be opened on a local date
    /// (make-wrapped-a-full-screen-page design.md D2): once its period has ended, so every
    /// earlier year always, the current year from 20 December and a later year never.
    /// Kept beside <see cref="WrappedYearOf"/>, which it is defined by, so the years list
    /// and the refusal cannot disagree about the 20th.</summary>
    public static bool WrappedAvailable(int year, DateOnly localToday) => year < WrappedYearOf(localToday);

    // A Wrapped period starts on this day of December of the year before.
    private const int WrappedStartDay = 20;

    /// <summary>The inclusive calendar-date range this period resolves to:
    /// a season's own quarter, 20 Dec of the year before through 19 Dec of the
    /// year for a Wrapped, or 1 Jan of StartYear through 31 Dec of EndYear for
    /// the other two modes (which coincide for a yearly period, where
    /// StartYear == EndYear).</summary>
    public (DateOnly Start, DateOnly End) DateRange => Mode switch
    {
        RecapMode.Season => SeasonDateRange(StartYear, Season!),
        RecapMode.Wrapped => (new DateOnly(StartYear - 1, 12, WrappedStartDay), new DateOnly(StartYear, 12, WrappedStartDay - 1)),
        _ => (new DateOnly(StartYear, 1, 1), new DateOnly(EndYear, 12, 31)),
    };

    /// <summary>Every calendar year the period spans, ascending.</summary>
    public List<int> Years => Enumerable.Range(StartYear, EndYear - StartYear + 1).ToList();

    /// <summary>Every (year, season) point the period spans, ascending — the
    /// single season for a season recap, or the four seasons of every year
    /// covered otherwise. Drives the season ranking's candidate groups
    /// (tasks.md 4.1), so a season with nothing scored is considered and
    /// then correctly omitted rather than never being looked at.</summary>
    public List<(int Year, string Season)> SeasonPoints => Mode == RecapMode.Season
        ? [(StartYear, Season!)]
        : Years.SelectMany(year => SeasonOrder.Select(season => (year, season))).ToList();

    private static (DateOnly Start, DateOnly End) SeasonDateRange(int year, string season)
    {
        var startMonth = SeasonCalendar.GetSeasonIndex(season) * 3 + 1;
        var endMonth = startMonth + 2;
        return (new DateOnly(year, startMonth, 1), new DateOnly(year, endMonth, DateTime.DaysInMonth(year, endMonth)));
    }
}
