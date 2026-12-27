using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;

namespace AnimeTracker.Api.Services.Profile;

/// <summary>A collapsed run of consecutive episode-watched entries for one
/// anime, used to render "Episodes a-b" instead of one row per episode.</summary>
public readonly record struct EpisodeRun(int From, int To);

/// <summary>What a Completed row tells beside the completion (see
/// <see cref="ActivityFeedComposer.FindCompletionMerges"/>): the rewatch count
/// its edit raised, and the score that belongs to it (null when that row read
/// "Score cleared"). Records are the rows of both, which get none of their
/// own.</summary>
public sealed record CompletionMerge(int? RewatchCount, int? Score, IReadOnlyList<ActivityLog> Records);

public enum ActivityFieldGroup
{
    Progress,
    Score,
    RewatchCount,
    Membership,
}

/// <summary>Turns ActivityLog rows into the single display phrase shared by
/// "Latest updates" and the full history, and owns the grouping/merging rules
/// both surfaces apply. Stateless: every ChangeDetail format ever written by
/// any version of the app must parse here, with a fallback to the raw detail
/// (or a humanized change-type name) for anything that doesn't match, since
/// the log is append-only and never migrated.</summary>
public static class ActivityFeedComposer
{
    private static readonly TimeSpan CompletionScoreMergeWindow = TimeSpan.FromMinutes(5);

    private static readonly Dictionary<WatchStatus, string> StatusLabels = new()
    {
        [WatchStatus.Watching] = "Watching",
        [WatchStatus.OnHold] = "On hold",
        [WatchStatus.PlanToWatch] = "Plan to watch",
        [WatchStatus.Completed] = "Completed",
        [WatchStatus.Dropped] = "Dropped",
        [WatchStatus.Rewatching] = "Rewatching",
    };

    public static ActivityFieldGroup? FieldGroupOf(ActivityChangeType changeType) => changeType switch
    {
        ActivityChangeType.EpisodeIncremented or ActivityChangeType.Completed => ActivityFieldGroup.Progress,
        ActivityChangeType.ScoreChanged => ActivityFieldGroup.Score,
        ActivityChangeType.RewatchCountChanged => ActivityFieldGroup.RewatchCount,
        ActivityChangeType.Added or ActivityChangeType.Removed => ActivityFieldGroup.Membership,
        _ => null,
    };

    public static string Summarize(ActivityLog log, CompletionMerge? merge = null, EpisodeRun? episodeRun = null) => log.ChangeType switch
    {
        ActivityChangeType.Added => ComposeAdded(log),
        ActivityChangeType.EpisodeIncremented => ComposeEpisodeIncrement(log, episodeRun),
        ActivityChangeType.Completed => ComposeCompletion(merge),
        ActivityChangeType.StatusChanged => ComposeStatusChange(log),
        ActivityChangeType.Removed => "Removed from list",
        _ => Fallback(log), // ScoreChanged, RewatchCountChanged, Start/FinishDateChanged already write display-ready detail
    };

    // Keyed by the completion's Id. logs must be most-recent-first (as the
    // repository returns them). Read edit by edit within one anime, whose
    // records share one time: a completion takes the rewatch count and the
    // score of its own edit. Without a score there, it takes the one that
    // begins the anime's next edit within the window, so nothing else about
    // the anime changed in between.
    public static Dictionary<long, CompletionMerge> FindCompletionMerges(IReadOnlyList<ActivityLog> logs)
    {
        var merges = new Dictionary<long, CompletionMerge>();

        foreach (var anime in logs.GroupBy(l => l.AnimeId))
        {
            ActivityLog? next = null; // the first record of the edit after this one
            foreach (var edit in anime.GroupBy(l => l.Timestamp))
            {
                if (edit.FirstOrDefault(l => l.ChangeType == ActivityChangeType.Completed) is { } completion)
                {
                    // A count of 0 can't have been raised.
                    var rewatch = edit.FirstOrDefault(l => ActivityDetail.ParseRewatchCount(l.ChangeDetail) > 0);
                    var score = edit.FirstOrDefault(l => l.ChangeType == ActivityChangeType.ScoreChanged);
                    if (score is null && next?.ChangeType == ActivityChangeType.ScoreChanged
                        && next.Timestamp - completion.Timestamp <= CompletionScoreMergeWindow)
                        score = next;

                    if (rewatch is not null || score is not null)
                        merges[completion.Id] = new CompletionMerge(
                            ActivityDetail.ParseRewatchCount(rewatch?.ChangeDetail),
                            ParseScore(score?.ChangeDetail),
                            new[] { rewatch, score }.OfType<ActivityLog>().ToList());
                }

                next = edit.Last();
            }
        }

        return merges;
    }

    private static string ComposeCompletion(CompletionMerge? merge)
    {
        var summary = "Completed";
        if (merge?.RewatchCount is { } rewatchCount)
            summary += $" — Rewatch {rewatchCount}";
        if (merge?.Score is { } score)
            summary += $" — Score {score}";

        return summary;
    }

    private static string ComposeAdded(ActivityLog log)
    {
        const string prefix = "Added as ";
        if (log.ChangeDetail is { } detail && detail.StartsWith(prefix, StringComparison.Ordinal)
            && TryParseWatchStatus(detail[prefix.Length..], out var status))
        {
            return $"Added to list as {HumanizeStatus(status)}";
        }

        return Fallback(log);
    }

    private static string ComposeEpisodeIncrement(ActivityLog log, EpisodeRun? episodeRun)
    {
        if (episodeRun is { } run)
            return run.From == run.To ? $"Episode {run.To}" : $"Episodes {run.From}-{run.To}";

        return ParseEpisodeNumber(log.ChangeDetail) is { } n ? $"Episode {n}" : Fallback(log);
    }

    private static string ComposeStatusChange(ActivityLog log)
    {
        const string separator = " -> ";
        if (log.ChangeDetail is { } detail)
        {
            var separatorIndex = detail.IndexOf(separator, StringComparison.Ordinal);
            if (separatorIndex >= 0
                && TryParseWatchStatus(detail[..separatorIndex], out var from)
                && TryParseWatchStatus(detail[(separatorIndex + separator.Length)..], out var to))
            {
                return $"{HumanizeStatus(from)} → {HumanizeStatus(to)}";
            }
        }

        return Fallback(log);
    }

    private static string HumanizeStatus(WatchStatus status) => StatusLabels.GetValueOrDefault(status, status.ToString());

    private static bool TryParseWatchStatus(string text, out WatchStatus status) =>
        Enum.TryParse(text.Trim(), out status) && Enum.IsDefined(status);

    private static int? ParseEpisodeNumber(string? detail)
    {
        const string prefix = "Episode ";
        return detail is { } d && d.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(d[prefix.Length..], out var n)
            ? n
            : null;
    }

    private static int? ParseScore(string? detail)
    {
        const string prefix = "Score ";
        return detail is { } d && d.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(d[prefix.Length..], out var n)
            ? n
            : null;
    }

    // Falls back to the raw stored text, or, if there is none, a humanized
    // change-type name — what keeps rows written by any earlier version of
    // the app, or in a shape this composer doesn't recognize, rendering
    // sensibly instead of blank or wrong.
    private static string Fallback(ActivityLog log) => log.ChangeDetail ?? HumanizeChangeType(log.ChangeType);

    private static string HumanizeChangeType(ActivityChangeType changeType)
    {
        var name = changeType.ToString();
        var humanized = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c))
                humanized.Append(' ');
            humanized.Append(i == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }

        return humanized.ToString();
    }
}
