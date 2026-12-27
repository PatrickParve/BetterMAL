namespace AnimeTracker.Api.Models;

/// <summary>A time zone the app works by, and from when (spec `app-time-zone`,
/// add-time-zone-setting-and-fix-dates design D1). There is one row for each zone that applies,
/// so normally one, and none until the first page that opens saves its browser's. Not part of
/// the device-transfer export or the list backup: each computer's app has its own.</summary>
public class TimeZoneEntry
{
    public int Id { get; set; }

    /// <summary>The zone's IANA name, such as <c>Europe/Helsinki</c>.</summary>
    public required string Zone { get; set; }

    /// <summary>The moment it applies from. Null for the first, which every day before the
    /// second one is read in.</summary>
    public DateTimeOffset? AppliesFrom { get; set; }
}
