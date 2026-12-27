namespace AnimeTracker.Api.Services.Scheduling;

/// <summary>Converts UTC instants and local calendar dates to/from wall-clock
/// time in the app's time zone (spec `app-time-zone`): the one that applied at
/// the moment asked about, or the current one for a moment to come. DST-aware,
/// and no DB access.</summary>
public interface IBroadcastLocalTimeConverter
{
    /// <summary>The Monday that starts the local week containing referenceDate.
    /// Backs the airing-schedule week grouping, where callers need the actual
    /// local calendar date behind a resolved day-of-week slot, not just the
    /// day-of-week itself.</summary>
    DateOnly GetStartOfWeek(DateOnly referenceDate);

    /// <summary>The calendar date in the app's time zone for instantUtc. Backs
    /// "what day is it locally right now" checks — the airing schedule's
    /// default week and the season page's once-per-local-day re-fetch both need
    /// this rather than the UTC calendar date.</summary>
    DateOnly GetLocalDate(DateTimeOffset instantUtc);

    /// <summary>The time-of-day in the app's time zone for instantUtc. Used to
    /// render an exact per-episode air time from AniList's UTC timestamps.</summary>
    TimeOnly GetLocalTime(DateTimeOffset instantUtc);

    /// <summary>The UTC instant localDate begins at in the app's time zone: its
    /// midnight, or the first moment after it where the clocks skip midnight —
    /// the inverse of <see cref="GetLocalDate"/>. Backs the day/week range
    /// queries behind "Airing today" and the airing-schedule grid, so a stored
    /// row range query stays in exact local-day bounds through a DST transition
    /// and through a change of time zone.</summary>
    DateTimeOffset LocalMidnightUtc(DateOnly localDate);

    /// <summary>Converts a MAL-reported weekly broadcast slot — a day of week
    /// and time of day, both JST, with no year/month/day of their own — to the
    /// equivalent local day of week and time of day, in the app's time zone at
    /// <paramref name="referenceUtc"/>. Anchored to the nearest occurrence on or
    /// after it purely to settle which DST offset applies on the local side; JST
    /// itself has no DST, so the choice of anchor never changes the answer by
    /// more than the hour DST itself moves. Used by the anime-updates feed so a
    /// broadcast slot (current or moved-from) reads in the same timezone as
    /// every other broadcast time in the app.</summary>
    (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(
        DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc);
}
