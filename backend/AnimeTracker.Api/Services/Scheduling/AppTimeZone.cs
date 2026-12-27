using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Scheduling;

/// <summary>The app's one time zone (spec `app-time-zone`, add-time-zone-setting-and-fix-dates
/// design D1, D4). It stores the zone and hands it to the converter, which every reader of a day
/// asks.
/// <para>Loaded once at startup (<see cref="LoadAsync"/>), right after the migration and before
/// anything can read a day. A save takes no cancellation token: a page that closes halfway must
/// not leave the stored zone and the converter's apart.</para></summary>
public class AppTimeZone(
    IServiceScopeFactory scopeFactory,
    BroadcastLocalTimeConverter converter,
    ILogger<AppTimeZone> logger,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // Serializes the saves, so of two first ones at once only one stores its zone.
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private volatile bool _saved;

    /// <summary>The time zone and today, from memory (design D6).</summary>
    public AppTimeDto Read() => new(
        _saved,
        converter.Periods.Select(p => new AppTimeZoneDto(p.Zone.Id, p.From)).ToList(),
        converter.GetLocalDate(_clock.GetUtcNow()));

    /// <summary>Reads the stored zones once. With none, the converter stays on Europe/Helsinki.
    /// A name this system doesn't know is logged and skipped, so the app still starts.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();

        var periods = new List<ZonePeriod>();
        // Put in order here: Postgres sorts the first one, whose moment is null, last.
        foreach (var entry in (await db.TimeZoneEntries.AsNoTracking().ToListAsync(ct)).OrderBy(e => e.AppliesFrom))
        {
            if (Find(entry.Zone) is { } zone)
                periods.Add(new ZonePeriod(zone, periods.Count == 0 ? null : entry.AppliesFrom));
            else
                logger.LogWarning("The stored time zone {Zone} isn't one this system knows, so it is skipped.", entry.Zone);
        }

        if (periods.Count > 0)
            Use(periods);
    }

    /// <summary>Saves a browser's zone for every day, only while none is saved (design D7).
    /// False when the system doesn't know the name, and nothing is saved then.</summary>
    public async Task<bool> SaveFirstAsync(string? name)
    {
        await _saveLock.WaitAsync();
        try
        {
            if (_saved)
                return true;
            if (Find(name) is not { } zone)
                return false;

            await StoreAsync([new ZonePeriod(zone, null)]);
            return true;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>Sets the zone. It counts from now on, or for every day when
    /// <paramref name="allDays"/> says so and while none is saved (design D4). False when the
    /// system doesn't know the name, and nothing is saved then.</summary>
    public async Task<bool> SetAsync(string? name, bool allDays)
    {
        if (Find(name) is not { } zone)
            return false;

        await _saveLock.WaitAsync();
        try
        {
            // To the second: Postgres keeps microseconds and a browser milliseconds, so a finer
            // moment would read differently in each.
            var now = _clock.GetUtcNow();
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));

            if (allDays || !_saved)
                await StoreAsync([new ZonePeriod(zone, null)]);
            else if (!IsInUse(zone, now))
                await StoreAsync(AfterChange(zone, now));
            return true;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    // Set again from a page that hadn't followed the first change, a zone keeps its moment.
    private bool IsInUse(TimeZoneInfo zone, DateTimeOffset now)
    {
        var current = converter.Periods[^1];
        return current.Zone.Id == zone.Id && !(current.From > now);
    }

    private List<ZonePeriod> AfterChange(TimeZoneInfo zone, DateTimeOffset now)
    {
        // A zone set today gives way, with any after it, so a wrong choice put right leaves
        // nothing behind.
        var today = converter.GetLocalDate(now);
        var kept = converter.Periods
            .TakeWhile(p => p.From is not { } began || BroadcastLocalTimeConverter.DateIn(p.Zone, began) < today)
            .ToList();
        var former = kept[^1].Zone;
        if (former.Id == zone.Id)
            return kept;

        // Shortly after midnight the new zone can still be on yesterday. Counting from now would
        // begin today, go back to yesterday and begin today again, so it counts from the start of
        // the day that had only just begun.
        var formerToday = BroadcastLocalTimeConverter.DateIn(former, now);
        var from = BroadcastLocalTimeConverter.DateIn(zone, now) < formerToday
            ? BroadcastLocalTimeConverter.StartOfDay(former, formerToday)
            : now;
        kept.Add(new ZonePeriod(zone, from));
        return kept;
    }

    private async Task StoreAsync(IReadOnlyList<ZonePeriod> periods)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();

        db.TimeZoneEntries.RemoveRange(await db.TimeZoneEntries.ToListAsync());
        db.TimeZoneEntries.AddRange(periods.Select(p => new TimeZoneEntry { Zone = p.Zone.Id, AppliesFrom = p.From }));
        await db.SaveChangesAsync();

        // Only after the save, so the app never works by a zone a restart wouldn't find.
        Use(periods);
    }

    private void Use(IReadOnlyList<ZonePeriod> periods)
    {
        converter.Use(periods);
        _saved = true;
    }

    // An IANA name the system knows. .NET knows Windows names too, which a browser doesn't.
    private static TimeZoneInfo? Find(string? name) =>
        name is not null && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) && zone.HasIanaId ? zone : null;
}
