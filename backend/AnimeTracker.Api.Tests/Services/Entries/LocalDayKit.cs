using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.Scheduling;

namespace AnimeTracker.Api.Tests.Services.Entries;

/// <summary>What the tests of a filled-in date share: a day, the first and the last minute of it
/// in three time zones, and a converter that works by one of them.</summary>
internal static class LocalDayKit
{
    public static readonly DateOnly Day = new(2026, 9, 21);

    /// <summary>00:01 on <see cref="Day"/> in Helsinki, where UTC still has the day before.</summary>
    public static readonly DateTimeOffset JustAfterMidnight = AppTimeZoneKit.Utc("2026-09-21T00:01+03:00");

    /// <summary>A zone, and a moment on <see cref="Day"/> in it. By UTC the first minute is on
    /// the day before in Helsinki and Tokyo, and the last one on the day after in New York.</summary>
    public static TheoryData<string, string> FirstAndLastMinute => new()
    {
        { "Europe/Helsinki", "2026-09-21T00:01+03:00" },
        { "Europe/Helsinki", "2026-09-21T23:59+03:00" },
        { "America/New_York", "2026-09-21T00:01-04:00" },
        { "America/New_York", "2026-09-21T23:59-04:00" },
        { "Asia/Tokyo", "2026-09-21T00:01+09:00" },
        { "Asia/Tokyo", "2026-09-21T23:59+09:00" },
    };

    public static BroadcastLocalTimeConverter ConverterIn(string zone)
    {
        var converter = new BroadcastLocalTimeConverter();
        converter.Use([new ZonePeriod(TimeZoneInfo.FindSystemTimeZoneById(zone), null)]);
        return converter;
    }
}

/// <summary>A clock that has moved on by a minute each time it is read.</summary>
internal sealed class MovingClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _next = start;

    public override DateTimeOffset GetUtcNow()
    {
        var now = _next;
        _next = now.AddMinutes(1);
        return now;
    }
}
