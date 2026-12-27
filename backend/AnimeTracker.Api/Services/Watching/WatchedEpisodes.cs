using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Watching;

/// <summary>One episode that counts as watched. <c>Watch</c> is which watch of the anime it
/// belongs to: 0 for the first the log has, and one more after each move to Rewatching and each
/// removal. <c>Day</c> is the local day it counts on.</summary>
public sealed record CountedEpisode(int AnimeId, int Watch, int Episode, DateOnly Day);

/// <summary>What the activity log says I watched (episode-counting): each episode once per watch,
/// on the day I marked it, and none that I have taken back since. Pure, and worked out from the
/// whole log each time, since a later day can take back an earlier one's episodes.</summary>
public sealed class WatchedEpisodes
{
    private readonly Dictionary<int, int> _rewatches;

    // The year of each anime's first counted episode that isn't part of a rewatch.
    private readonly Dictionary<int, int> _firstYears;

    private WatchedEpisodes(List<CountedEpisode> counted, Dictionary<int, int> rewatches, Dictionary<int, int> firstYears)
    {
        Counted = counted;
        _rewatches = rewatches;
        _firstYears = firstYears;
    }

    /// <summary>Every episode that counts, by anime, then watch, then episode number.</summary>
    public IReadOnlyList<CountedEpisode> Counted { get; }

    /// <summary>How many rewatches of an anime the log holds: moves to Rewatching that were
    /// completed.</summary>
    public int RewatchesInLog(int animeId) => _rewatches.GetValueOrDefault(animeId);

    /// <summary>Whether the log holds the watch that ended on an anime's finish date, which then
    /// adds nothing of its own. The year decides and not the day, because a finish date can be a
    /// day early or set by hand.</summary>
    public bool HoldsWatchEnding(int animeId, DateOnly finishDate) =>
        _firstYears.TryGetValue(animeId, out var year) && year <= finishDate.Year;

    /// <param name="records">The log's count changes, completions, removals and moves to
    /// Rewatching, all of them and oldest first (time, then id). Records of any other kind are
    /// ignored.</param>
    /// <param name="localTimeConverter">Gives the local day each record belongs to.</param>
    public static WatchedEpisodes From(IEnumerable<ActivityLog> records, IBroadcastLocalTimeConverter localTimeConverter)
    {
        var counted = new List<CountedEpisode>();
        var rewatches = new Dictionary<int, int>();
        var firstYears = new Dictionary<int, int>();

        foreach (var anime in records.GroupBy(r => r.AnimeId).OrderBy(g => g.Key))
        {
            var watch = 0;
            var rewatching = false; // moved to Rewatching and not completed yet
            var rewatchWatches = new HashSet<int>();
            var changes = new List<(int Watch, DateOnly Day, int From, int To)>();

            // The records of one edit share one time.
            foreach (var edit in anime.GroupBy(r => r.Timestamp))
            {
                if (edit.Any(StartsWatch))
                {
                    // A count changed in the same edit is a reset saved with it, not watching.
                    watch++;
                    rewatching = edit.Any(ActivityDetail.MovesToRewatching);
                    if (rewatching)
                        rewatchWatches.Add(watch);
                    continue;
                }

                if (rewatching && edit.Any(r => r.ChangeType == ActivityChangeType.Completed))
                {
                    rewatches[anime.Key] = rewatches.GetValueOrDefault(anime.Key) + 1;
                    rewatching = false;
                }

                foreach (var record in edit)
                {
                    if (record.ChangeType == ActivityChangeType.EpisodeIncremented
                        && record.PreviousEpisodesWatched is { } from
                        && ProfileService.ParseNewEpisodesWatched(record) is { } to)
                        changes.Add((watch, localTimeConverter.GetLocalDate(record.Timestamp), from, to));
                }
            }

            // (watch, episode) -> the day it counts on.
            var days = new Dictionary<(int Watch, int Episode), DateOnly>();

            // Day by day in log order, which GroupBy keeps.
            foreach (var day in changes.GroupBy(c => (c.Watch, c.Day)))
            {
                // A day begins at the count its first record changed from and ends at the one its
                // last record set, whatever it did in between.
                var start = day.First().From;
                var end = day.Last().To;

                // What already counts above either of them has been taken back.
                var floor = Math.Min(start, end);
                foreach (var key in days.Keys.Where(k => k.Watch == day.Key.Watch && k.Episode > floor).ToList())
                    days.Remove(key);

                // Between them an episode counts only if a raise passed it, so that one the log
                // doesn't have stays missing.
                foreach (var change in day)
                {
                    for (var episode = Math.Max(change.From, start) + 1; episode <= Math.Min(change.To, end); episode++)
                        days[(day.Key.Watch, episode)] = day.Key.Day;
                }
            }

            counted.AddRange(days
                .OrderBy(d => d.Key.Watch)
                .ThenBy(d => d.Key.Episode)
                .Select(d => new CountedEpisode(anime.Key, d.Key.Watch, d.Key.Episode, d.Value)));

            var ownYears = days.Where(d => !rewatchWatches.Contains(d.Key.Watch)).Select(d => d.Value.Year).ToList();
            if (ownYears.Count > 0)
                firstYears[anime.Key] = ownYears.Min();
        }

        return new WatchedEpisodes(counted, rewatches, firstYears);
    }

    // Moving to Rewatching, or leaving the list, begins a new watch. Nothing else does: moving
    // Completed back to Watching is how a completion is undone, and a log can hold two adds of one
    // anime after a transfer.
    private static bool StartsWatch(ActivityLog record) =>
        record.ChangeType == ActivityChangeType.Removed || ActivityDetail.MovesToRewatching(record);
}
