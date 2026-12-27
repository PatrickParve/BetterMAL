namespace AnimeTracker.Api.Services.Scheduling;

/// <summary>A time zone, and the moment the app works by it from. Null for the first of a list,
/// which counts for everything before the second one
/// (add-time-zone-setting-and-fix-dates design D1).</summary>
public record ZonePeriod(TimeZoneInfo Zone, DateTimeOffset? From);
