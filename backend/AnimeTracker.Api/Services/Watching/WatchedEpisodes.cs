using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Watching;

/// <summary>One episode that counts as watched. <c>Watch</c> is which watch of the anime it
/// belongs to: 0 for the first the log has, and one more for each that begins after it.
/// <c>Day</c> is the local date it counts for, which decides the periods it is in.
/// <c>OnDay</c> is whether it also counts on that day itself, and so in the calendar: not when
/// its step was too large for the day, nor when it was filled in with a finish date.</summary>
public sealed record CountedEpisode(int AnimeId, int Watch, int Episode, DateOnly Day, bool OnDay = true);

/// <summary>A rewatch I finished, with at least one raise of its count in the log.
/// <c>Day</c> is the local day of the completion that ended it.</summary>
public sealed record FinishedRewatch(int AnimeId, DateOnly Day);

/// <summary>What the activity log says I watched (episode-counting): each episode once per watch,
/// on the day I marked it, and none that I have taken back since. A day takes only so many
/// episodes from larger steps (<see cref="DailyLimit"/>). Pure, and worked out from the
/// whole log each time, since a later day can take back an earlier one's episodes.</summary>
public sealed class WatchedEpisodes
{
    /// <summary>How many episodes a day takes, over all anime together. A step of more than one
    /// episode that would bring the day above it is held back.</summary>
    public const int DailyLimit = 30;

    private readonly List<FinishedRewatch> _finishedRewatches = [];
    private readonly Dictionary<int, int> _rewatches = [];
    private readonly HashSet<(int AnimeId, int Watch)> _rewatchWatches = [];

    // The year of each anime's first counted episode that isn't part of a rewatch.
    private readonly Dictionary<int, int> _firstYears;

    private WatchedEpisodes(IEnumerable<ActivityLog> records, IBroadcastLocalTimeConverter localTimeConverter)
    {
        var raises = new List<Raise>();
        foreach (var anime in records.Index().GroupBy(r => r.Item.AnimeId).OrderBy(g => g.Key))
        {
            var changes = ReadChanges(anime.Key, anime, localTimeConverter);
            var finishDate = ActivityDetail.ParseFinishDate(
                anime.LastOrDefault(r => r.Item.ChangeType == ActivityChangeType.FinishDateChanged).Item?.ChangeDetail);
            raises.AddRange(EpisodesByRaise(changes).Select(r => new Raise(anime.Key, r.Change, finishDate, r.Episodes)));
        }

        Counted = Place(raises)
            .OrderBy(e => e.AnimeId)
            .ThenBy(e => e.Watch)
            .ThenBy(e => e.Episode)
            .ToList();

        _firstYears = Counted
            .Where(e => !_rewatchWatches.Contains((e.AnimeId, e.Watch)))
            .GroupBy(e => e.AnimeId)
            .ToDictionary(g => g.Key, g => g.Min(e => e.Day.Year));
    }

    /// <summary>Every episode that counts, by anime, then watch, then episode number.</summary>
    public IReadOnlyList<CountedEpisode> Counted { get; }

    /// <summary>Every rewatch I finished, by anime, then oldest first.</summary>
    public IReadOnlyList<FinishedRewatch> FinishedRewatches => _finishedRewatches;

    /// <summary>How many rewatches of an anime the log holds: those it has the beginning of
    /// that were completed, and those whose completion says that it ended one.</summary>
    public int RewatchesInLog(int animeId) => _rewatches.GetValueOrDefault(animeId);

    /// <summary>Whether the log holds the watch that ended on an anime's finish date, which then
    /// adds nothing of its own. The year decides and not the day, because a finish date can be a
    /// day early or set by hand.</summary>
    public bool HoldsWatchEnding(int animeId, DateOnly finishDate) =>
        _firstYears.TryGetValue(animeId, out var year) && year <= finishDate.Year;

    /// <param name="records">The log's records, all of them and oldest first (time, then id).
    /// Scores and start dates are ignored, so they may be left out.</param>
    /// <param name="localTimeConverter">Gives the local day each record belongs to.</param>
    public static WatchedEpisodes From(IEnumerable<ActivityLog> records, IBroadcastLocalTimeConverter localTimeConverter) =>
        new(records, localTimeConverter);

    // One change of a count. Position is its place in the whole log. Completes is whether its
    // edit completed the anime, and Dated whether that edit filled in episodes and gave another
    // day as the finish date.
    private sealed record Change(int Position, int Watch, DateOnly Day, int From, int To, bool Completes, bool Dated);

    // A raise with the episodes that still count from it, and the anime's finish date as the log
    // last gave it.
    private sealed record Raise(int AnimeId, Change Change, DateOnly? FinishDate, List<int> Episodes);

    // One anime's count changes, each in its watch, and with them its rewatches.
    private List<Change> ReadChanges(
        int animeId, IEnumerable<(int Position, ActivityLog Record)> records, IBroadcastLocalTimeConverter localTimeConverter)
    {
        var changes = new List<Change>();
        var watch = 0;
        var rewatching = false; // a rewatch that hasn't ended yet
        var raised = false; // the watch has a raise in it
        int? completedAt = null; // the count it was completed at, while the log says nothing newer of its status

        void StartWatch(bool rewatch)
        {
            watch++;
            rewatching = rewatch;
            raised = false;
            completedAt = null;
            if (rewatch)
                _rewatchWatches.Add((animeId, watch));
        }

        // The records of one edit share one time.
        foreach (var edit in records.GroupBy(r => r.Record.Timestamp))
        {
            var rows = edit.Select(r => r.Record).ToList();
            var day = localTimeConverter.GetLocalDate(edit.Key);
            var counts = new List<(int Position, int From, int To)>();
            foreach (var (position, record) in edit)
            {
                if (record.ChangeType == ActivityChangeType.EpisodeIncremented
                    && record.PreviousEpisodesWatched is { } from
                    && ProfileService.ParseNewEpisodesWatched(record) is { } to)
                    counts.Add((position, from, to));
            }

            var raises = counts.Where(c => c.To > c.From).ToList();

            // Leaving the list begins a new watch. An add doesn't: a log can hold two of one
            // anime after a transfer.
            if (rows.Any(r => r.ChangeType == ActivityChangeType.Removed))
            {
                StartWatch(rewatch: false);
                continue;
            }

            if (rows.Any(ActivityDetail.MovesToRewatching))
            {
                // Raising the count is how an On hold or Dropped rewatch is picked up again, and
                // it goes on if the log has it. In any other move a count changed with it is a
                // reset saved with it, not watching.
                var pickedUp = raises.Count > 0 && rows.Any(PicksUp);
                if (!pickedUp || !rewatching)
                    StartWatch(rewatch: true);
                if (!pickedUp)
                    continue;
            }
            else if (raises.Count > 0 && raises[0].From < completedAt)
            {
                // Set back since it was completed, and not here: the rewatch began somewhere
                // else, on another computer or on MyAnimeList.
                StartWatch(rewatch: true);
            }

            raised |= raises.Count > 0;

            var completion = rows.Find(r => r.ChangeType == ActivityChangeType.Completed);
            if (completion is not null)
            {
                if (EndsRewatch(completion, rows))
                {
                    rewatching = true;
                    _rewatchWatches.Add((animeId, watch));
                }

                if (rewatching)
                {
                    _rewatches[animeId] = _rewatches.GetValueOrDefault(animeId) + 1;
                    if (raised)
                        _finishedRewatches.Add(new FinishedRewatch(animeId, day));
                }
            }

            var completes = completion is not null || rows.Any(AddsAsCompleted);
            if (completes || rows.Any(ActivityDetail.BacksOutOfRewatch))
                rewatching = false;

            var finishDate = ActivityDetail.ParseFinishDate(
                rows.FindLast(r => r.ChangeType == ActivityChangeType.FinishDateChanged)?.ChangeDetail);
            changes.AddRange(counts.Select(c => new Change(
                c.Position, watch, day, c.From, c.To, completes,
                Dated: completes && c.To - c.From > 1 && finishDate is not null && finishDate != day)));

            if (completes)
            {
                // Completed at the count the log has it at, which this edit may have raised. That
                // count is unknown when the log has none in this watch, or when the completion
                // holds the one before it, having filled in episodes without a record. A raise
                // that comes next then starts below it, whatever it was.
                completedAt = completion?.PreviousEpisodesWatched is null
                    ? changes.FindLast(c => c.Watch == watch)?.To ?? int.MaxValue
                    : int.MaxValue;
            }
            else if (rows.Any(r => r.ChangeType == ActivityChangeType.StatusChanged))
            {
                completedAt = null;
            }
        }

        return changes;
    }

    // Which episodes count, each from the last raise that passed it on its day.
    private static IEnumerable<(Change Change, List<int> Episodes)> EpisodesByRaise(List<Change> changes)
    {
        var raiseOf = new Dictionary<(int Watch, int Episode), Change>();

        // Day by day in log order, which GroupBy keeps.
        foreach (var day in changes.GroupBy(c => (c.Watch, c.Day)))
        {
            // A day begins at the count its first record changed from and ends at the one its
            // last record set, whatever it did in between.
            var start = day.First().From;
            var end = day.Last().To;

            // What already counts above either of them has been taken back.
            var floor = Math.Min(start, end);
            foreach (var key in raiseOf.Keys.Where(k => k.Watch == day.Key.Watch && k.Episode > floor).ToList())
                raiseOf.Remove(key);

            // Between them an episode counts only if a raise passed it, so that one the log
            // doesn't have stays missing.
            foreach (var change in day)
            {
                for (var episode = Math.Max(change.From, start) + 1; episode <= Math.Min(change.To, end); episode++)
                    raiseOf[(day.Key.Watch, episode)] = change;
            }
        }

        return raiseOf
            .GroupBy(r => r.Value, r => r.Key.Episode)
            .Select(g => (g.Key, g.ToList()));
    }

    // Which date each episode counts for, and whether it is on that day.
    private List<CountedEpisode> Place(List<Raise> raises)
    {
        var counted = new List<CountedEpisode>();
        var onDays = new Dictionary<DateOnly, int>();

        // All anime together, in the log's order, since they share the day.
        foreach (var (animeId, change, finishDate, episodes) in raises.OrderBy(r => r.Change.Position))
        {
            // A first count says where I already was. It isn't needed for the figure of an anime
            // it completes, which then counts whole on its finish date.
            var isFirstCount = change.From == 0 && !_rewatchWatches.Contains((animeId, change.Watch));

            if (change.Dated)
            {
                // Corrected later, the finish date moves them. Cleared, nobody knows when.
                if (!isFirstCount && finishDate is { } finished)
                    counted.AddRange(episodes.Select(e => new CountedEpisode(animeId, change.Watch, e, finished, OnDay: false)));
                continue;
            }

            var total = onDays.GetValueOrDefault(change.Day);
            var fits = episodes.Count == 1 || total + episodes.Count <= DailyLimit;
            if (!fits && isFirstCount)
                continue;

            // Held back, only the episode that completed the anime is on the day.
            var placed = episodes
                .Select(e => new CountedEpisode(
                    animeId, change.Watch, e, change.Day, OnDay: fits || (change.Completes && e == change.To)))
                .ToList();
            onDays[change.Day] = total + placed.Count(e => e.OnDay);
            counted.AddRange(placed);
        }

        return counted;
    }

    private static bool PicksUp(ActivityLog record) =>
        record.ChangeType == ActivityChangeType.StatusChanged
        && (record.ChangeDetail == ActivityDetail.StatusChange(WatchStatus.OnHold, WatchStatus.Rewatching)
            || record.ChangeDetail == ActivityDetail.StatusChange(WatchStatus.Dropped, WatchStatus.Rewatching));

    // A completion that ended a rewatch says so itself, also where the log doesn't have the
    // beginning. Without a new rewatch count beside it, it was left unfinished.
    private static bool EndsRewatch(ActivityLog completion, List<ActivityLog> edit) =>
        completion.ChangeDetail == ActivityDetail.CompletedFrom(WatchStatus.Rewatching)
        && edit.Any(r => r.ChangeType == ActivityChangeType.RewatchCountChanged);

    private static bool AddsAsCompleted(ActivityLog record) =>
        record.ChangeType == ActivityChangeType.Added && record.ChangeDetail == ActivityDetail.Added(WatchStatus.Completed);
}
