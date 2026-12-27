using System.Globalization;
using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>The exact ChangeDetail strings ActivityFeedComposer parses back
/// into display phrases, falling back to raw text silently for anything it
/// does not recognise. Producing these exact formats is a correctness
/// condition rather than a convenience (design D2) — every writer of
/// ActivityLog builds its ChangeDetail through here so a second writer can
/// never drift away from what the composer parses.</summary>
public static class ActivityDetail
{
    public static string Added(WatchStatus status) => $"Added as {status}";

    public static string Episode(int episodesWatched) => $"Episode {episodesWatched}";

    public const string Completed = "Completed";

    /// <summary>A completion that names the status the anime had before it. One from an earlier
    /// version of the app is <see cref="Completed"/> alone.</summary>
    public static string CompletedFrom(WatchStatus from) => $"{Completed} from {from}";

    public static string StatusChange(WatchStatus from, WatchStatus to) => $"{from} -> {to}";

    /// <summary>How a <see cref="StatusChange"/> to Rewatching ends, whatever the status was
    /// before. A constant, so that the log's queries can look for it too.</summary>
    public const string ToRewatching = $"-> {nameof(WatchStatus.Rewatching)}";

    /// <summary>Whether a row of the log moves an anime to Rewatching.</summary>
    public static bool MovesToRewatching(ActivityLog row) =>
        row.ChangeType == ActivityChangeType.StatusChanged
        && row.ChangeDetail?.EndsWith(ToRewatching, StringComparison.Ordinal) == true;

    /// <summary>Whether a row of the log takes a rewatch back to Completed unfinished, which is
    /// the only <see cref="StatusChange"/> to Completed. Every other way there is a
    /// completion.</summary>
    public static bool BacksOutOfRewatch(ActivityLog row) =>
        row.ChangeType == ActivityChangeType.StatusChanged
        && row.ChangeDetail?.EndsWith($"-> {nameof(WatchStatus.Completed)}", StringComparison.Ordinal) == true;

    public static string Score(int? score) => score is { } value ? $"Score {value}" : "Score cleared";

    private const string RewatchCountPrefix = "Rewatch count ";

    public static string RewatchCount(int rewatchCount) => $"{RewatchCountPrefix}{rewatchCount}";

    /// <summary>The count a <see cref="RewatchCount"/> detail gives, or null when the detail
    /// is any other.</summary>
    public static int? ParseRewatchCount(string? detail) =>
        detail?.StartsWith(RewatchCountPrefix, StringComparison.Ordinal) == true
        && int.TryParse(detail[RewatchCountPrefix.Length..], out var rewatchCount)
            ? rewatchCount
            : null;

    public static string StartDate(DateOnly? date) => date is { } value ? $"Start date {value:yyyy-MM-dd}" : "Start date cleared";

    private const string FinishDatePrefix = "Finish date ";

    public static string FinishDate(DateOnly? date) => date is { } value ? $"{FinishDatePrefix}{value:yyyy-MM-dd}" : $"{FinishDatePrefix}cleared";

    /// <summary>The date a <see cref="FinishDate"/> detail gives, or null when it was cleared or
    /// the detail is any other.</summary>
    public static DateOnly? ParseFinishDate(string? detail) =>
        detail?.StartsWith(FinishDatePrefix, StringComparison.Ordinal) == true
        && DateOnly.TryParseExact(
            detail[FinishDatePrefix.Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    public const string Removed = "Removed from list";
}
