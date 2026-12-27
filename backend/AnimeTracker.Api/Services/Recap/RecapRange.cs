using AnimeTracker.Api.Services.Season;

namespace AnimeTracker.Api.Services.Recap;

/// <summary>The recap's accepted period range: winter EarliestArchiveYear
/// through the current season (design D6), the one localToday falls in. The
/// page takes today from the server too, so its own controls never offer a
/// period past it (add-time-zone-setting-and-fix-dates design D11).</summary>
public static class RecapRange
{
    public static SeasonRequestRange For(DateOnly localToday)
    {
        var (year, season) = SeasonCalendar.GetSeasonFor(localToday);
        return new SeasonRequestRange(SeasonCalendar.EarliestArchiveYear, year, season);
    }
}
