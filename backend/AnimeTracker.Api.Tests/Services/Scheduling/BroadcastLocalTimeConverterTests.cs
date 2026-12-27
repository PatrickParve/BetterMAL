using System.Collections.Concurrent;
using AnimeTracker.Api.Services.Scheduling;
using static AnimeTracker.Api.Tests.Services.Scheduling.AppTimeZoneKit;

namespace AnimeTracker.Api.Tests.Services.Scheduling;

// app-time-zone spec, and add-time-zone-setting-and-fix-dates design D2 and D3: a day's first
// moment in every zone, and which zone a moment is read in around a change.
public class BroadcastLocalTimeConverterTests
{
    private static BroadcastLocalTimeConverter Converter(params (string Zone, string? From)[] periods)
    {
        var converter = new BroadcastLocalTimeConverter();
        converter.Use(periods.Select(p =>
            new ZonePeriod(TimeZoneInfo.FindSystemTimeZoneById(p.Zone), p.From is null ? null : Utc(p.From))).ToList());
        return converter;
    }

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd");

    // --- A day's first moment ---

    [Fact]
    public void ADayStartsAtTheFirstMomentOnItInEveryZoneTheSystemKnows()
    {
        var zones = TimeZoneInfo.GetSystemTimeZones();
        Assert.NotEmpty(zones);
        var wrong = new ConcurrentBag<string>();

        Parallel.ForEach(zones, zone =>
        {
            var converter = new BroadcastLocalTimeConverter();
            converter.Use([new ZonePeriod(zone, null)]);
            for (var day = new DateOnly(2024, 1, 1); day.Year <= 2030; day = day.AddDays(1))
            {
                var start = converter.LocalMidnightUtc(day);
                if (converter.GetLocalDate(start) != day || converter.GetLocalDate(start.AddTicks(-1)) >= day || start.Offset != TimeSpan.Zero)
                    wrong.Add($"{zone.Id} {day:yyyy-MM-dd}: {start:u}");
            }
        });

        Assert.Empty(wrong);
    }

    [Theory]
    // The clocks skip midnight: Cairo goes on summer time at 00:00, and so did Asunción.
    [InlineData("Africa/Cairo", "2026-04-24", "2026-04-24T01:00+03:00")]
    [InlineData("America/Asuncion", "2024-10-06", "2024-10-06T01:00-03:00")]
    // Midnight comes twice in Havana, as the clocks go back from 01:00. The first one counts.
    [InlineData("America/Havana", "2025-11-02", "2025-11-02T00:00-04:00")]
    // Lord Howe's clocks move by half an hour, at 02:00.
    [InlineData("Australia/Lord_Howe", "2026-04-05", "2026-04-05T00:00+11:00")]
    [InlineData("Australia/Lord_Howe", "2026-04-06", "2026-04-06T00:00+10:30")]
    [InlineData("Australia/Lord_Howe", "2026-10-04", "2026-10-04T00:00+10:30")]
    [InlineData("Australia/Lord_Howe", "2026-10-05", "2026-10-05T00:00+11:00")]
    public void ADayStartsWhereTheClocksSaySo(string zone, string day, string start)
    {
        Assert.Equal(Utc(start), Converter((zone, null)).LocalMidnightUtc(Date(day)));
    }

    [Fact]
    public void BothOfHavanasMidnightsAreOnTheDayTheyBegin()
    {
        var converter = Converter(("America/Havana", null));

        var second = Utc("2025-11-02T00:00-05:00");

        Assert.Equal(TimeOnly.MinValue, converter.GetLocalTime(second));
        Assert.Equal(new DateOnly(2025, 11, 2), converter.GetLocalDate(second));
        Assert.True(converter.LocalMidnightUtc(new DateOnly(2025, 11, 2)) < second);
    }

    // --- Around a change of zone ---

    [Fact]
    public void AMomentIsReadInTheZoneThatAppliedAtIt()
    {
        var change = Utc("2026-12-27T12:00+02:00");
        var converter = Converter(("Europe/Helsinki", null), ("Asia/Tokyo", "2026-12-27T12:00+02:00"));

        Assert.Equal(new TimeOnly(11, 59), converter.GetLocalTime(change.AddMinutes(-1)));
        Assert.Equal(new TimeOnly(19, 0), converter.GetLocalTime(change));
        // 17:30 UTC is the evening in Helsinki, and the next day in Tokyo.
        Assert.Equal(new DateOnly(2026, 12, 26), converter.GetLocalDate(Utc("2026-12-26T17:30Z")));
        Assert.Equal(new DateOnly(2026, 12, 28), converter.GetLocalDate(Utc("2026-12-27T17:30Z")));
        // The first zone counts for every moment before the change.
        Assert.Equal(new TimeOnly(2, 0), converter.GetLocalTime(Utc("2020-01-01T00:00Z")));
    }

    public static TheoryData<string[]> ZonesWithAChange => new()
    {
        { ["Europe/Helsinki", "2026-12-27T12:00+02:00", "Asia/Tokyo"] },
        // To the west shortly after midnight: from the start of the day that had just begun.
        { ["Europe/Helsinki", "2026-12-27T00:00+02:00", "America/New_York"] },
        // To the east late in the evening, where it is tomorrow already.
        { ["Europe/Helsinki", "2026-12-26T23:30+02:00", "Asia/Tokyo"] },
        // Over the date line, which leaves out the whole of 26 December.
        { ["Pacific/Pago_Pago", "2026-12-25T23:30-11:00", "Pacific/Kiritimati"] },
        // Three in two days, the middle one shorter than a day.
        { ["America/New_York", "2026-12-26T20:00-05:00", "Pacific/Auckland", "2026-12-28T00:00+13:00", "Europe/Helsinki"] },
    };

    [Theory]
    [MemberData(nameof(ZonesWithAChange))]
    public void EveryMomentLiesInExactlyOneDaysRange(string[] zonesAndChanges)
    {
        var periods = zonesAndChanges.Where((_, i) => i % 2 == 0)
            .Select((zone, i) => (zone, i == 0 ? null : zonesAndChanges[2 * i - 1])).ToArray();
        var converter = Converter(periods);
        var days = Enumerable.Range(0, 13).Select(i => new DateOnly(2026, 12, 20).AddDays(i)).ToList();

        for (var moment = Utc("2026-12-23T00:00Z"); moment < Utc("2026-12-30T00:00Z"); moment = moment.AddMinutes(30))
        {
            var holding = days.Where(day => converter.LocalMidnightUtc(day) <= moment && moment < converter.LocalMidnightUtc(day.AddDays(1)));

            Assert.Equal([converter.GetLocalDate(moment)], holding);
        }
    }

    [Fact]
    public void ABroadcastSlotComesOutInTheNewZoneAfterAChange()
    {
        var change = Utc("2026-12-27T12:00+02:00"); // Sunday, 19:00 in Tokyo
        var converter = Converter(("Europe/Helsinki", null), ("America/New_York", "2026-12-27T12:00+02:00"));

        // Mondays at 00:30 in Japan: Sundays at 17:30 in Helsinki and at 10:30 in New York.
        Assert.Equal((DayOfWeek.Sunday, new TimeOnly(17, 30)), converter.ConvertBroadcastSlot(DayOfWeek.Monday, new TimeOnly(0, 30), change.AddMinutes(-1)));
        Assert.Equal((DayOfWeek.Sunday, new TimeOnly(10, 30)), converter.ConvertBroadcastSlot(DayOfWeek.Monday, new TimeOnly(0, 30), change));
        // Sundays at 01:00 in Japan. This Sunday's was before the change, and still reads in the new zone.
        Assert.Equal((DayOfWeek.Saturday, new TimeOnly(11, 0)), converter.ConvertBroadcastSlot(DayOfWeek.Sunday, new TimeOnly(1, 0), change));
    }

    [Fact]
    public void WithoutAListItIsHelsinkiForEveryMoment()
    {
        var period = Assert.Single(new BroadcastLocalTimeConverter().Periods);

        Assert.Equal(("Europe/Helsinki", (DateTimeOffset?)null), (period.Zone.Id, period.From));
    }
}
