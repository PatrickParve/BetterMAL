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
    private const string AddedPrefix = "Added as ";

    public static string Added(WatchStatus status) => $"{AddedPrefix}{status}";

    /// <summary>The status an <see cref="Added"/> detail names, or null when the detail is any
    /// other.</summary>
    public static WatchStatus? ParseAdded(string? detail) =>
        detail?.StartsWith(AddedPrefix, StringComparison.Ordinal) == true ? ParseStatus(detail[AddedPrefix.Length..]) : null;

    /// <summary>Whether a row of the log adds an anime as Completed.</summary>
    public static bool AddsAsCompleted(ActivityLog row) =>
        row.ChangeType == ActivityChangeType.Added && row.ChangeDetail == Added(WatchStatus.Completed);

    public static string Episode(int episodesWatched) => $"Episode {episodesWatched}";

    /// <summary>A completion, naming the status the anime had before it so that it can be taken
    /// back. No page shows that part. One from an earlier version of the app reads "Completed"
    /// alone.</summary>
    public static string CompletedFrom(WatchStatus from) => $"Completed from {from}";

    /// <summary>The status a <see cref="CompletedFrom"/> detail names, or null when it is an
    /// earlier version's or the detail is any other.</summary>
    public static WatchStatus? ParseCompletedFrom(string? detail)
    {
        foreach (var status in Enum.GetValues<WatchStatus>())
            if (detail == CompletedFrom(status))
                return status;

        return null;
    }

    private const string StatusSeparator = " -> ";

    public static string StatusChange(WatchStatus from, WatchStatus to) => $"{from}{StatusSeparator}{to}";

    /// <summary>The two statuses a <see cref="StatusChange"/> detail names, or null when the
    /// detail is any other.</summary>
    public static (WatchStatus From, WatchStatus To)? ParseStatusChange(string? detail) =>
        detail?.Split(StatusSeparator, 2) is [var before, var after] && ParseStatus(before) is { } from && ParseStatus(after) is { } to
            ? (from, to)
            : null;

    /// <summary>The status a row of the log leaves an anime with, or null when the row says nothing
    /// of it.</summary>
    public static WatchStatus? StatusAfter(ActivityLog row) => row.ChangeType switch
    {
        ActivityChangeType.Added => ParseAdded(row.ChangeDetail),
        ActivityChangeType.StatusChanged => ParseStatusChange(row.ChangeDetail)?.To,
        ActivityChangeType.Completed => WatchStatus.Completed,
        _ => null,
    };

    private static WatchStatus? ParseStatus(string text) =>
        Enum.TryParse<WatchStatus>(text.Trim(), out var status) && Enum.IsDefined(status) ? status : null;

    /// <summary>How a <see cref="StatusChange"/> to Rewatching ends, whatever the status was
    /// before. A constant, so that the log's queries can look for it too.</summary>
    public const string ToRewatching = $"-> {nameof(WatchStatus.Rewatching)}";

    /// <summary>Whether a row of the log moves an anime to Rewatching.</summary>
    public static bool MovesToRewatching(ActivityLog row) =>
        row.ChangeType == ActivityChangeType.StatusChanged
        && row.ChangeDetail?.EndsWith(ToRewatching, StringComparison.Ordinal) == true;

    /// <summary>Whether a row of the log puts a rewatch On hold or drops it.</summary>
    public static bool SetsRewatchAside(ActivityLog row) =>
        row.ChangeType == ActivityChangeType.StatusChanged
        && (row.ChangeDetail == StatusChange(WatchStatus.Rewatching, WatchStatus.OnHold)
            || row.ChangeDetail == StatusChange(WatchStatus.Rewatching, WatchStatus.Dropped));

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
