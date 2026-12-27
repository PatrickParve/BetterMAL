using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using static AnimeTracker.Api.Tests.Services.Scheduling.AppTimeZoneKit;

namespace AnimeTracker.Api.Tests.Services.Scheduling;

// app-time-zone spec, "The first page to open saves the browser's time zone", "A new time zone
// counts from the moment it is set" and "The time zone can be used for past days too", and
// data-persistence, "Time zone record" (add-time-zone-setting-and-fix-dates design D1 and D4).
public class AppTimeZoneTests
{
    private static async Task<AppTimeZoneKit> KitAsync(string now, string? saved = "Europe/Helsinki")
    {
        var kit = new AppTimeZoneKit(Utc(now));
        await kit.Zone.LoadAsync();
        if (saved is not null)
            Assert.True(await kit.Zone.SaveFirstAsync(saved));
        return kit;
    }

    private static AppTimeZoneDto Entry(string zone, string? from = null) => new(zone, from is null ? null : Utc(from));

    private static (DateOnly, TimeOnly) Local(AppTimeZoneKit kit, string moment) =>
        (kit.Converter.GetLocalDate(Utc(moment)), kit.Converter.GetLocalTime(Utc(moment)));

    private static (DateOnly, TimeOnly) On(int year, int month, int day, int hour, int minute) =>
        (new DateOnly(year, month, day), new TimeOnly(hour, minute));

    // --- The first save ---

    [Fact]
    public async Task WithNothingSavedTheAppWorksByHelsinki()
    {
        var kit = await KitAsync("2026-12-27T00:30+02:00", saved: null);

        var time = kit.Zone.Read();

        Assert.False(time.Saved);
        Assert.Equal([Entry("Europe/Helsinki")], time.Zones);
        Assert.Equal(new DateOnly(2026, 12, 27), time.Today);
        Assert.Empty(await kit.StoredAsync());
    }

    [Fact]
    public async Task TheFirstSaveCountsForEveryDay()
    {
        var kit = await KitAsync("2026-12-27T12:00+01:00", saved: null);

        Assert.True(await kit.Zone.SaveFirstAsync("Europe/Stockholm"));

        Assert.True(kit.Zone.Read().Saved);
        Assert.Equal([Entry("Europe/Stockholm")], kit.Zone.Read().Zones);
        Assert.Equal([("Europe/Stockholm", null)], await kit.StoredAsync());
        // Past midnight in Helsinki, which the app worked by before.
        Assert.Equal(On(2026, 5, 9, 23, 30), Local(kit, "2026-05-10T00:30+03:00"));
    }

    [Fact]
    public async Task ASecondBrowserChangesNothing()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00");

        Assert.True(await kit.Zone.SaveFirstAsync("Asia/Tokyo"));

        Assert.Equal([Entry("Europe/Helsinki")], kit.Zone.Read().Zones);
        Assert.Equal([("Europe/Helsinki", null)], await kit.StoredAsync());
    }

    [Fact]
    public async Task OfTwoFirstSavesAtOnceOneIsStoredAndBothGetIt()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00", saved: null);
        async Task<AppTimeDto> SaveAsync(string zone)
        {
            Assert.True(await kit.Zone.SaveFirstAsync(zone));
            return kit.Zone.Read();
        }

        // The second one arrives while the first is on its way to the database.
        Task<AppTimeDto>? second = null;
        kit.OnDatabaseUse = () =>
        {
            kit.OnDatabaseUse = null;
            second = SaveAsync("Asia/Tokyo");
        };
        var first = await SaveAsync("Europe/Stockholm");

        Assert.Equal([Entry("Europe/Stockholm")], first.Zones);
        Assert.Equal(first.Zones, (await second!.WaitAsync(TimeSpan.FromSeconds(5))).Zones);
        Assert.Equal([("Europe/Stockholm", null)], await kit.StoredAsync());
    }

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("../../etc/hostname")]
    [InlineData("Europe/../Europe/Helsinki")]
    [InlineData("/usr/share/zoneinfo/Europe/Helsinki")]
    [InlineData("FLE Standard Time")] // Windows' name for Helsinki's zone, which .NET knows
    public async Task ANameThatIsNoTimeZoneIsRefusedAndNothingIsStored(string? name)
    {
        var fresh = await KitAsync("2026-12-27T12:00+02:00", saved: null);

        Assert.False(await fresh.Zone.SaveFirstAsync(name));
        Assert.False(await fresh.Zone.SetAsync(name, allDays: false));
        Assert.False(await fresh.Zone.SetAsync(name, allDays: true));

        Assert.False(fresh.Zone.Read().Saved);
        Assert.Empty(await fresh.StoredAsync());

        var saved = await KitAsync("2026-12-27T12:00+02:00", saved: "Asia/Tokyo");

        Assert.False(await saved.Zone.SetAsync(name, allDays: false));
        Assert.False(await saved.Zone.SetAsync(name, allDays: true));

        Assert.Equal([Entry("Asia/Tokyo")], saved.Zone.Read().Zones);
        Assert.Equal([("Asia/Tokyo", null)], await saved.StoredAsync());
    }

    [Fact]
    public async Task AZoneSetWhileNoneIsSavedCountsForEveryDay()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00", saved: null);
        Assert.False(await kit.Zone.SaveFirstAsync("Mars/Olympus_Mons"));

        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        Assert.True(kit.Zone.Read().Saved);
        Assert.Equal([Entry("Asia/Tokyo")], kit.Zone.Read().Zones);
        Assert.Equal([("Asia/Tokyo", null)], await kit.StoredAsync());
        Assert.Equal(On(2020, 1, 1, 9, 0), Local(kit, "2020-01-01T00:00Z"));
    }

    // --- A change ---

    [Fact]
    public async Task DaysThatHavePassedStay()
    {
        var kit = await KitAsync("2026-06-15T12:00+03:00");
        Assert.Equal(On(2026, 5, 10, 0, 30), Local(kit, "2026-05-10T00:30+03:00"));

        Assert.True(await kit.Zone.SetAsync("America/New_York", allDays: false));

        Assert.Equal(On(2026, 5, 10, 0, 30), Local(kit, "2026-05-10T00:30+03:00"));
        Assert.Equal([Entry("Europe/Helsinki"), Entry("America/New_York", "2026-06-15T12:00+03:00")], kit.Zone.Read().Zones);
        Assert.Equal([("Europe/Helsinki", null), ("America/New_York", Utc("2026-06-15T12:00+03:00"))], await kit.StoredAsync());
    }

    [Fact]
    public async Task ComingEpisodesMove()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00");

        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        Assert.Equal(On(2026, 12, 29, 1, 0), Local(kit, "2026-12-28T18:00+02:00"));
    }

    [Fact]
    public async Task ChangedShortlyAfterMidnightTheHoursSinceCountAsYesterday()
    {
        var kit = await KitAsync("2026-12-27T01:00+02:00");
        Assert.Equal(new DateOnly(2026, 12, 27), kit.Zone.Read().Today);

        Assert.True(await kit.Zone.SetAsync("America/New_York", allDays: false));

        Assert.Equal(new DateOnly(2026, 12, 26), kit.Zone.Read().Today);
        Assert.Equal([Entry("Europe/Helsinki"), Entry("America/New_York", "2026-12-27T00:00+02:00")], kit.Zone.Read().Zones);
        Assert.Equal(On(2026, 12, 26, 17, 30), Local(kit, "2026-12-27T00:30+02:00"));
        Assert.Equal(On(2026, 12, 26, 23, 59), Local(kit, "2026-12-26T23:59+02:00"));
        // The whole of it is one range, from Helsinki's midnight to New York's.
        Assert.Equal(Utc("2026-12-26T00:00+02:00"), kit.Converter.LocalMidnightUtc(new DateOnly(2026, 12, 26)));
        Assert.Equal(Utc("2026-12-27T00:00-05:00"), kit.Converter.LocalMidnightUtc(new DateOnly(2026, 12, 27)));
    }

    [Theory]
    [InlineData("Asia/Tokyo", "2026-12-27T12:00+02:00", "2026-12-27T12:05+02:00")]
    [InlineData("America/New_York", "2026-12-27T01:00+02:00", "2026-12-27T01:05+02:00")]
    public async Task AWrongChoicePutRightTheSameDayLeavesNothingBehind(string wrong, string set, string putRight)
    {
        var kit = await KitAsync(set);
        Assert.True(await kit.Zone.SetAsync(wrong, allDays: false));

        kit.Clock.Now = Utc(putRight);
        Assert.True(await kit.Zone.SetAsync("Europe/Helsinki", allDays: false));

        Assert.Equal([Entry("Europe/Helsinki")], kit.Zone.Read().Zones);
        Assert.Equal([("Europe/Helsinki", null)], await kit.StoredAsync());
    }

    [Fact]
    public async Task ASecondChangeOnTheSameDayReplacesTheFirst()
    {
        var kit = await KitAsync("2026-12-27T10:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        kit.Clock.Now = Utc("2026-12-27T15:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Europe/London", allDays: false));

        Assert.Equal([Entry("Europe/Helsinki"), Entry("Europe/London", "2026-12-27T15:00+02:00")], kit.Zone.Read().Zones);
        Assert.Equal(2, (await kit.StoredAsync()).Count);
        // In between the first one applied, and now it reads as if it never had.
        Assert.Equal(On(2026, 12, 27, 12, 0), Local(kit, "2026-12-27T12:00+02:00"));
    }

    [Fact]
    public async Task AChangeOnALaterDayKeepsTheOneBefore()
    {
        var kit = await KitAsync("2026-12-27T10:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        kit.Clock.Now = Utc("2026-12-28T15:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Europe/London", allDays: false));

        Assert.Equal(
            [Entry("Europe/Helsinki"), Entry("Asia/Tokyo", "2026-12-27T10:00+02:00"), Entry("Europe/London", "2026-12-28T15:00+02:00")],
            kit.Zone.Read().Zones);
    }

    [Fact]
    public async Task SettingTheZoneInUseAgainKeepsItsMoment()
    {
        var kit = await KitAsync("2026-12-27T10:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        kit.Clock.Now = Utc("2026-12-27T15:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        Assert.Equal([Entry("Europe/Helsinki"), Entry("Asia/Tokyo", "2026-12-27T10:00+02:00")], kit.Zone.Read().Zones);
        Assert.Equal(On(2026, 12, 27, 19, 0), Local(kit, "2026-12-27T12:00+02:00"));
    }

    [Fact]
    public async Task ThreeChangesOverTheDateLineLeaveTheLastOneInUse()
    {
        // 26 December in Tokyo, 27 December in Kiritimati and still 25 December in Pago Pago.
        var kit = await KitAsync("2026-12-26T10:05Z");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));
        kit.Clock.Now = Utc("2026-12-26T10:20Z");
        Assert.True(await kit.Zone.SetAsync("Pacific/Kiritimati", allDays: false));
        kit.Clock.Now = Utc("2026-12-26T10:30Z");

        Assert.True(await kit.Zone.SetAsync("Pacific/Pago_Pago", allDays: false));

        Assert.Equal([Entry("Europe/Helsinki"), Entry("Pacific/Pago_Pago", "2026-12-26T00:00+02:00")], kit.Zone.Read().Zones);
        Assert.Equal(new DateOnly(2026, 12, 25), kit.Zone.Read().Today);
        Assert.Equal(kit.Zone.Read().Zones, (await kit.RestartAsync()).Zone.Read().Zones);
    }

    [Fact]
    public async Task AZoneThatGivesWayTakesTheOnesAfterItAlong()
    {
        // Kiritimati on its 27 December, and Pago Pago from the start of Kiritimati's 28th, which
        // is late on the 26th there. On Pago Pago's 27th only Kiritimati began today.
        var kit = await KitAsync("2026-12-27T19:00+14:00");
        Assert.True(await kit.Zone.SetAsync("Pacific/Kiritimati", allDays: false));
        kit.Clock.Now = Utc("2026-12-28T00:30+14:00");
        Assert.True(await kit.Zone.SetAsync("Pacific/Pago_Pago", allDays: false));
        kit.Clock.Now = Utc("2026-12-27T12:30-11:00");

        Assert.True(await kit.Zone.SetAsync("Asia/Kathmandu", allDays: false));

        Assert.Equal([Entry("Europe/Helsinki"), Entry("Asia/Kathmandu", "2026-12-27T12:30-11:00")], kit.Zone.Read().Zones);
        Assert.Equal(On(2026, 12, 27, 12, 0), Local(kit, "2026-12-27T12:00+02:00"));
    }

    [Theory]
    [InlineData("Asia/Tokyo")]
    [InlineData("Europe/Helsinki")]
    public async Task AZoneSetWhileTheServersClockWasAheadGivesWay(string chosen)
    {
        var kit = new AppTimeZoneKit(Utc("2026-12-27T12:00+02:00"));
        await kit.SeedAsync(("Europe/Helsinki", null), ("Asia/Tokyo", Utc("2030-01-01T12:00Z")));
        await kit.Zone.LoadAsync();

        Assert.True(await kit.Zone.SetAsync(chosen, allDays: false));

        AppTimeZoneDto[] expected = chosen == "Asia/Tokyo"
            ? [Entry("Europe/Helsinki"), Entry("Asia/Tokyo", "2026-12-27T12:00+02:00")]
            : [Entry("Europe/Helsinki")];
        Assert.Equal(expected, kit.Zone.Read().Zones);
    }

    [Fact]
    public async Task AChangeIsStoredToTheSecond()
    {
        var kit = await KitAsync("2026-12-27T12:00:07.1234567+02:00");

        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        Assert.Equal(Entry("Asia/Tokyo", "2026-12-27T12:00:07+02:00"), kit.Zone.Read().Zones[^1]);
    }

    // The days around a change, over many made-up ones: a few minutes to a few weeks apart, among
    // zones on both sides of the date line, with summer times that differ, and with offsets of
    // half and of three quarters of an hour.
    [Fact]
    public async Task WhateverTheChangesTodayIsTheNewZonesAndEveryMomentIsOnOneDay()
    {
        string[] zones =
        [
            "Europe/Helsinki", "Asia/Tokyo", "America/New_York", "UTC", "Pacific/Kiritimati", "Pacific/Pago_Pago", "Pacific/Auckland",
            "Asia/Kathmandu", "Africa/Cairo", "America/Havana", "Australia/Lord_Howe", "America/St_Johns", "Asia/Beirut",
        ];
        var random = new Random(27);
        string Pick() => zones[random.Next(zones.Length)];
        var changes = 0;

        for (var run = 0; run < 300; run++)
        {
            var kit = await KitAsync("2026-01-01T00:00Z", saved: Pick());
            kit.Clock.Advance(TimeSpan.FromMinutes(random.Next(60 * 24 * 500)));
            for (var change = random.Next(1, 6); change > 0; change--)
            {
                var chosen = Pick();
                Assert.True(await kit.Zone.SetAsync(chosen, allDays: false));
                changes++;

                var time = kit.Zone.Read();
                Assert.Equal(chosen, time.Zones[^1].Zone);
                Assert.Equal(BroadcastLocalTimeConverter.DateIn(TimeZoneInfo.FindSystemTimeZoneById(chosen), kit.Clock.Now), time.Today);
                Assert.Null(time.Zones[0].From);
                Assert.Equal(time.Zones.Skip(1).Select(z => z.From).Distinct().Order(), time.Zones.Skip(1).Select(z => z.From));
                Assert.Equal(time.Zones, (await kit.RestartAsync()).Zone.Read().Zones);

                kit.Clock.Advance(TimeSpan.FromMinutes(random.Next(random.Next(2) == 0 ? 90 : 60 * 24 * 20)));
            }

            // A move of 24 hours or more to the west repeats a day, as it does in life.
            var periods = kit.Converter.Periods;
            if (periods.Zip(periods.Skip(1)).Any(p =>
                    p.First.Zone.GetUtcOffset(p.Second.From!.Value) - p.Second.Zone.GetUtcOffset(p.Second.From.Value) >= TimeSpan.FromHours(24)))
                continue;

            foreach (var from in periods.Skip(1).Select(p => p.From!.Value))
            {
                for (var moment = from.AddHours(-40); moment < from.AddHours(40); moment = moment.AddMinutes(30))
                {
                    var day = kit.Converter.GetLocalDate(moment);
                    Assert.True(
                        kit.Converter.LocalMidnightUtc(day) <= moment && moment < kit.Converter.LocalMidnightUtc(day.AddDays(1)),
                        $"{moment:u} is outside the range of {day:yyyy-MM-dd}, with {string.Join(", ", periods.Select(p => $"{p.Zone.Id} {p.From:u}"))}");
                }
            }
        }

        Assert.True(changes > 600);
    }

    // --- For past days too ---

    [Fact]
    public async Task UsedForAllDaysThePastFollowsTheZoneToo()
    {
        var kit = await KitAsync("2026-12-20T12:00Z", saved: "UTC");
        kit.Clock.Now = Utc("2026-12-27T12:00Z");
        Assert.True(await kit.Zone.SetAsync("Europe/Stockholm", allDays: false));
        Assert.Equal(On(2026, 5, 9, 22, 30), Local(kit, "2026-05-10T00:30+02:00"));

        Assert.True(await kit.Zone.SetAsync("Europe/Stockholm", allDays: true));

        Assert.Equal([Entry("Europe/Stockholm")], kit.Zone.Read().Zones);
        Assert.Equal([("Europe/Stockholm", null)], await kit.StoredAsync());
        Assert.Equal(On(2026, 5, 10, 0, 30), Local(kit, "2026-05-10T00:30+02:00"));
    }

    [Fact]
    public async Task UsedForAllDaysStoredDatesStay()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00");
        using (var db = kit.NewDb())
        {
            db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
            db.UserAnimeEntries.Add(new UserAnimeEntry
            {
                AnimeId = 1, Status = WatchStatus.Completed, StartedAt = new DateOnly(2026, 9, 1), CompletedAt = new DateOnly(2026, 9, 21),
            });
            await db.SaveChangesAsync();
        }

        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: true));

        using var after = kit.NewDb();
        var entry = Assert.Single(after.UserAnimeEntries);
        Assert.Equal((new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 21)), (entry.StartedAt, entry.CompletedAt));
        Assert.False(entry.PendingSync);
        Assert.Empty(after.ActivityLogs);
    }

    // --- Loading ---

    [Fact]
    public async Task TheZonesSurviveARestart()
    {
        var kit = await KitAsync("2026-12-27T12:00+02:00");
        Assert.True(await kit.Zone.SetAsync("Asia/Tokyo", allDays: false));

        var restarted = await kit.RestartAsync();

        Assert.True(restarted.Zone.Read().Saved);
        Assert.Equal([Entry("Europe/Helsinki"), Entry("Asia/Tokyo", "2026-12-27T12:00+02:00")], restarted.Zone.Read().Zones);
        Assert.Equal(On(2026, 12, 29, 1, 0), Local(restarted, "2026-12-28T18:00+02:00"));
        Assert.Empty(restarted.Log.Lines);
        // Saved before the restart, so a page that opens after it changes nothing.
        Assert.True(await restarted.Zone.SaveFirstAsync("America/New_York"));
        Assert.Equal(2, (await restarted.StoredAsync()).Count);
    }

    [Fact]
    public async Task TheZonesAreLoadedInTheOrderTheyApply()
    {
        var kit = new AppTimeZoneKit(Noon);
        await kit.SeedAsync(("Asia/Tokyo", Utc("2026-12-20T00:00Z")), ("Europe/London", Utc("2026-12-10T00:00Z")), ("Europe/Helsinki", null));

        await kit.Zone.LoadAsync();

        Assert.Equal(["Europe/Helsinki", "Europe/London", "Asia/Tokyo"], kit.Zone.Read().Zones.Select(z => z.Zone));
    }

    [Fact]
    public async Task AStoredNameTheSystemDoesNotKnowIsSkippedAndLogged()
    {
        var kit = new AppTimeZoneKit(Noon);
        await kit.SeedAsync(("Europe/Helsinki", null), ("Mars/Olympus_Mons", Utc("2026-12-10T00:00Z")), ("Asia/Tokyo", Utc("2026-12-20T00:00Z")));

        await kit.Zone.LoadAsync();

        Assert.True(kit.Zone.Read().Saved);
        Assert.Equal([Entry("Europe/Helsinki"), Entry("Asia/Tokyo", "2026-12-20T00:00Z")], kit.Zone.Read().Zones);
        Assert.Equal(["Warning: The stored time zone Mars/Olympus_Mons isn't one this system knows, so it is skipped."], kit.Log.Lines);
    }

    [Fact]
    public async Task WhereTheFirstStoredNameIsSkippedTheNextCountsForEveryDayBefore()
    {
        var kit = new AppTimeZoneKit(Noon);
        await kit.SeedAsync(("Mars/Olympus_Mons", null), ("Asia/Tokyo", Utc("2026-12-20T00:00Z")));

        await kit.Zone.LoadAsync();

        Assert.Equal([Entry("Asia/Tokyo")], kit.Zone.Read().Zones);
        Assert.Equal(On(2020, 1, 1, 9, 0), Local(kit, "2020-01-01T00:00Z"));
    }

    [Fact]
    public async Task WithNoStoredNameKnownTheNextPageSavesItsOwn()
    {
        var kit = new AppTimeZoneKit(Noon);
        await kit.SeedAsync(("Mars/Olympus_Mons", null));
        await kit.Zone.LoadAsync();
        Assert.False(kit.Zone.Read().Saved);
        Assert.Equal([Entry("Europe/Helsinki")], kit.Zone.Read().Zones);

        Assert.True(await kit.Zone.SaveFirstAsync("Europe/Stockholm"));

        Assert.Equal([("Europe/Stockholm", null)], await kit.StoredAsync());
    }
}
