namespace AnimeTracker.Api.Services.Scheduling;

/// <summary>The app's time zone and today in it, which both status reads carry and both saves
/// answer with (add-time-zone-setting-and-fix-dates design D6). <paramref name="Zones"/> is in
/// the order they apply, the current one last. While <paramref name="Saved"/> is false it holds
/// Europe/Helsinki, which the app works by until a zone is saved.</summary>
public record AppTimeDto(bool Saved, IReadOnlyList<AppTimeZoneDto> Zones, DateOnly Today);

/// <summary>A zone's IANA name and the moment it applies from, null for the first.</summary>
public record AppTimeZoneDto(string Zone, DateTimeOffset? From);
