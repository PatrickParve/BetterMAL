using System.Globalization;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnimeTracker.Api.Tests.Services.Scheduling;

/// <summary>The app's time zone with its converter, over an in-memory database and on a clock
/// the test sets.</summary>
internal sealed class AppTimeZoneKit
{
    /// <summary>27 December 2026, 12:00 in Helsinki: a moment for the tests that don't look at
    /// the clock.</summary>
    public static readonly DateTimeOffset Noon = Utc("2026-12-27T12:00+02:00");

    private readonly DbContextOptions<AnimeTrackerDbContext> _store;

    public AppTimeZoneKit(DateTimeOffset now, DbContextOptions<AnimeTrackerDbContext>? store = null)
    {
        _store = store ?? new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        Clock = new SettableClock(now);

        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            OnDatabaseUse?.Invoke();
            return NewDb();
        });
        Zone = new AppTimeZone(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Converter, Log, Clock);
    }

    public SettableClock Clock { get; }
    public BroadcastLocalTimeConverter Converter { get; } = new();
    public CapturingLogger<AppTimeZone> Log { get; } = new();
    public AppTimeZone Zone { get; }

    /// <summary>Runs each time the service opens the database, before it reads or saves.</summary>
    public Action? OnDatabaseUse { get; set; }

    public AnimeTrackerDbContext NewDb() => new(_store);

    /// <summary>A moment written with its offset, such as <c>2026-12-27T01:00+02:00</c>, in UTC
    /// as the app keeps it.</summary>
    public static DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture).ToUniversalTime();

    /// <summary>A new service and converter over the same database, loaded, as after a
    /// restart.</summary>
    public async Task<AppTimeZoneKit> RestartAsync()
    {
        var restarted = new AppTimeZoneKit(Clock.Now, _store);
        await restarted.Zone.LoadAsync();
        return restarted;
    }

    public async Task SeedAsync(params (string Zone, DateTimeOffset? From)[] entries)
    {
        using var db = NewDb();
        db.TimeZoneEntries.AddRange(entries.Select(e => new TimeZoneEntry { Zone = e.Zone, AppliesFrom = e.From }));
        await db.SaveChangesAsync();
    }

    /// <summary>The stored rows, in the order they apply.</summary>
    public async Task<List<(string Zone, DateTimeOffset? From)>> StoredAsync()
    {
        using var db = NewDb();
        return (await db.TimeZoneEntries.AsNoTracking().ToListAsync())
            .OrderBy(e => e.AppliesFrom)
            .Select(e => (e.Zone, e.AppliesFrom))
            .ToList();
    }
}
