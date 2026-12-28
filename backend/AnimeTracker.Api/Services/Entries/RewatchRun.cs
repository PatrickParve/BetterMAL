using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>The raises that took a rewatch to where it stands without a pause between them, up to
/// one more made at <c>At</c> (fix-log-records-rewatches-and-undo design D10). <c>From</c> is the
/// count before the first of them, and <c>Records</c> are theirs in the log, with those of a
/// lowering in between.</summary>
public sealed record RewatchRun(int From, DateTimeOffset At, IReadOnlyList<ActivityLog> Records)
{
    /// <summary>The longest time between two raises of one run.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(60);

    /// <summary>How many episodes a run may add before it is a rush.</summary>
    private const int AtMyOwnPace = 4;

    /// <summary>Whether that raise makes it a rush by going to this count: more episodes than say by
    /// themselves that I watched them.</summary>
    public bool IsRushTo(int episodesWatched) => episodesWatched - From > AtMyOwnPace;

    /// <summary>The run before a raise from this count, made at this time.</summary>
    public static async Task<RewatchRun> BeforeAsync(
        AnimeTrackerDbContext db, int animeId, int episodesWatched, DateTimeOffset at, CancellationToken ct = default) =>
        Before(
            await db.ActivityLogs
                .Where(l => l.AnimeId == animeId)
                .OrderByDescending(l => l.Timestamp)
                .ThenByDescending(l => l.Id)
                .ToListAsync(ct),
            episodesWatched, at);

    /// <param name="log">The anime's records, newest first.</param>
    /// <param name="episodesWatched">The count the raise starts from.</param>
    /// <param name="at">When it was made.</param>
    public static RewatchRun Before(IEnumerable<ActivityLog> log, int episodesWatched, DateTimeOffset at)
    {
        var (from, later) = (episodesWatched, at);
        var records = new List<ActivityLog>();
        var passed = new List<ActivityLog>(); // part of the run only if it began below them

        // The records of one edit share one time.
        foreach (var edit in log.GroupBy(l => l.Timestamp))
        {
            var counts = edit.Where(l => l.ChangeType == ActivityChangeType.EpisodeIncremented).ToList();
            var raise = counts.Find(l => ProfileService.ParseNewEpisodesWatched(l) > l.PreviousEpisodesWatched);
            if (edit.Any(l => BeginsOrEndsWatch(l, raised: raise is not null)))
                break;

            passed.AddRange(counts);
            if (raise is null)
                continue;
            if (later - edit.Key > Pause)
                break;

            later = edit.Key;
            // A lowering that went below a raise has taken it back already, so the run began
            // after that.
            if (raise.PreviousEpisodesWatched <= from)
            {
                from = raise.PreviousEpisodesWatched.Value;
                records.AddRange(passed);
                passed.Clear();
            }
        }

        return new RewatchRun(from, at, records);
    }

    // What is before it isn't this rewatch. Raising the count of one I had set aside moves it to
    // Rewatching too, and that goes on with it.
    private static bool BeginsOrEndsWatch(ActivityLog record, bool raised) =>
        record.ChangeType is ActivityChangeType.Added or ActivityChangeType.Removed or ActivityChangeType.Completed
        || ActivityDetail.BacksOutOfRewatch(record)
        || (!raised && ActivityDetail.MovesToRewatching(record));
}
