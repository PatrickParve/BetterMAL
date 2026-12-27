namespace AnimeTracker.Api.Services.Scheduling;

/// <summary>Keeps the app's time zones in memory and reads a moment in the one that applied at
/// it, so a change of zone moves no day that has passed (add-time-zone-setting-and-fix-dates
/// design D2). Europe/Helsinki for every moment until <see cref="AppTimeZone"/> hands it
/// another list.</summary>
public class BroadcastLocalTimeConverter : IBroadcastLocalTimeConverter
{
    private static readonly TimeZoneInfo JstZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    // Replaced as a whole and never changed in place, so a read running beside a change sees
    // the list before it or the one after it.
    private volatile IReadOnlyList<ZonePeriod> _periods =
        [new ZonePeriod(TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki"), null)];

    /// <summary>The zones in use, in the order they apply. Never empty.</summary>
    public IReadOnlyList<ZonePeriod> Periods => _periods;

    /// <summary>Works by <paramref name="periods"/> from now on: in the order they apply, the
    /// first with no moment.</summary>
    public void Use(IReadOnlyList<ZonePeriod> periods) => _periods = periods;

    public DateOnly GetStartOfWeek(DateOnly referenceDate) => StartOfWeek(referenceDate);

    public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateIn(ZoneAt(instantUtc), instantUtc);

    public TimeOnly GetLocalTime(DateTimeOffset instantUtc) =>
        TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instantUtc, ZoneAt(instantUtc)).DateTime);

    public DateTimeOffset LocalMidnightUtc(DateOnly localDate)
    {
        // The day starts in the first zone whose own start of it comes before the next zone
        // begins, and never before that zone itself began. So the ranges between two such starts
        // hold exactly the moments of their days, around a change of zone too.
        var periods = _periods;
        for (var i = 0; ; i++)
        {
            var start = StartOfDay(periods[i].Zone, localDate);
            if (periods[i].From is { } from && start < from)
                start = from;
            if (i == periods.Count - 1 || start < periods[i + 1].From)
                return start;
        }
    }

    public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(
        DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc)
    {
        var referenceJstDate = DateIn(JstZone, referenceUtc);
        var daysUntilSlot = ((int)jstDayOfWeek - (int)referenceJstDate.DayOfWeek + 7) % 7;
        var slotJstDate = referenceJstDate.AddDays(daysUntilSlot);

        var slotJstWallClock = DateTime.SpecifyKind(slotJstDate.ToDateTime(jstTime), DateTimeKind.Unspecified);
        var slotInstantUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(slotJstWallClock, JstZone), TimeSpan.Zero);

        // The reference's zone, not the slot's own: a slot earlier on the reference's day can lie
        // before a change of zone, and a weekly slot reads in the current one.
        var local = TimeZoneInfo.ConvertTime(slotInstantUtc, ZoneAt(referenceUtc));
        return (local.DayOfWeek, TimeOnly.FromDateTime(local.DateTime));
    }

    /// <summary>The date in <paramref name="zone"/> at a moment.</summary>
    internal static DateOnly DateIn(TimeZoneInfo zone, DateTimeOffset instantUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instantUtc, zone).DateTime);

    /// <summary>The first moment in <paramref name="zone"/> whose date is
    /// <paramref name="date"/> or later. Midnight itself can be skipped by the clocks, or come
    /// twice. It is one of two moments, by the offset of the day before or by that of the day
    /// after, and the first of them on which the date has come is the day's start (design D3).
    /// It only ever converts from UTC, which always has an answer; <c>IsInvalidTime</c> gives
    /// wrong ones for some zones.</summary>
    internal static DateTimeOffset StartOfDay(TimeZoneInfo zone, DateOnly date)
    {
        var midnight = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var byDayBefore = midnight - zone.GetUtcOffset(midnight.AddDays(-1));
        var byDayAfter = midnight - zone.GetUtcOffset(midnight.AddDays(1));
        var (first, second) = byDayBefore <= byDayAfter ? (byDayBefore, byDayAfter) : (byDayAfter, byDayBefore);
        return DateIn(zone, first) >= date ? first : second;
    }

    // The last zone that had begun by then, or the first of the list.
    private TimeZoneInfo ZoneAt(DateTimeOffset instantUtc)
    {
        var periods = _periods;
        var i = periods.Count - 1;
        while (i > 0 && periods[i].From > instantUtc)
            i--;
        return periods[i].Zone;
    }

    private static DateOnly StartOfWeek(DateOnly date)
    {
        var daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-daysSinceMonday);
    }
}
