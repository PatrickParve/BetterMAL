using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>What lowering a count takes back of the raises of the last hour
/// (fix-log-records-rewatches-and-undo design D11): the entry as it was before them, their records
/// to delete, and the records to write for a raise that is taken back in part. Pure, and it goes by
/// the log alone, which can nearly always tell what the entry was (design D14).</summary>
public sealed record RaiseTakeBack(EntrySnapshot Entry, IReadOnlyList<ActivityLog> Deleted, IReadOnlyList<ActivityLog> Written)
{
    /// <summary>How long a raise can be taken back.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>Walks back through the anime's edits, newest first, while the count is still above
    /// the new one. Where it has to stop above it, the rest is an ordinary lowering, from the entry
    /// this gives.</summary>
    /// <param name="entry">The entry before the edit that lowers its count.</param>
    /// <param name="log">The anime's records, newest first.</param>
    /// <param name="episodesWatched">The count it is lowered to.</param>
    /// <param name="totalEpisodes">The anime's total, or null when nobody knows it.</param>
    /// <param name="now">When it is lowered.</param>
    /// <param name="localTimeConverter">Gives the local day of an edit, which a date it filled in
    /// has.</param>
    /// <returns>Null where nothing is taken back.</returns>
    public static RaiseTakeBack? Plan(
        EntrySnapshot entry, IEnumerable<ActivityLog> log, int episodesWatched, int? totalEpisodes, DateTimeOffset now,
        IBroadcastLocalTimeConverter localTimeConverter)
    {
        // The records of one edit share one time. Those before a removal are about an entry that
        // is gone.
        var edits = log
            .TakeWhile(l => l.ChangeType != ActivityChangeType.Removed)
            .GroupBy(l => l.Timestamp)
            .Select(e => new Edit(e.Key, e.Reverse().ToList()))
            .ToList();

        var walk = new Walk(entry, episodesWatched, totalEpisodes, localTimeConverter);
        for (var i = 0; i < edits.Count && walk.Entry.EpisodesWatched > episodesWatched && now - edits[i].At <= Window; i++)
            if (!walk.GoesPast(edits[i], edits.Skip(i + 1).SelectMany(e => Enumerable.Reverse(e.Records))))
                break;

        return walk.Entry == entry && walk.Deleted.Count == 0 ? null : new RaiseTakeBack(walk.Entry, walk.Deleted, walk.Written);
    }

    // One edit, with its records in the order they were written.
    private sealed record Edit(DateTimeOffset At, List<ActivityLog> Records)
    {
        public ActivityLog? Count { get; } = Records.Find(l => l.ChangeType == ActivityChangeType.EpisodeIncremented);

        // What made the anime Completed, finished or backed out of.
        public ActivityLog? Completion { get; } = Records.Find(l =>
            l.ChangeType == ActivityChangeType.Completed || ActivityDetail.BacksOutOfRewatch(l) || ActivityDetail.AddsAsCompleted(l));

        public ActivityLog? Of(ActivityChangeType type) => Records.Find(l => l.ChangeType == type);
    }

    // The entry on its way back. Since holds the newer records that stay: what one of them names, I
    // have changed again, so it isn't put back.
    private sealed class Walk(
        EntrySnapshot entry, int episodesWatched, int? totalEpisodes, IBroadcastLocalTimeConverter localTimeConverter)
    {
        private readonly List<ActivityLog> _since = [];

        public EntrySnapshot Entry { get; private set; } = entry;
        public List<ActivityLog> Deleted { get; } = [];
        public List<ActivityLog> Written { get; } = [];

        /// <summary>Takes a raise or a completion back and passes over any other edit. False where it
        /// has to stop.</summary>
        /// <param name="older">The records before the edit, newest first.</param>
        public bool GoesPast(Edit edit, IEnumerable<ActivityLog> older)
        {
            var completion = edit.Completion;
            var raise = edit.Count is { } count && RaisedTo(count) > count.PreviousEpisodesWatched ? count : null;
            if ((edit.Count is not null && raise is null) || StartsOver(edit, raise))
                return false;
            if (raise is null && completion is null)
            {
                _since.AddRange(edit.Records);
                return true;
            }

            // A completion that filled in episodes without a record of them holds the count before
            // it, and an addition began at 0. Any other filled in none.
            var adds = completion is not null && ActivityDetail.AddsAsCompleted(completion);
            var held = adds ? 0 : completion?.PreviousEpisodesWatched;
            var (from, to) = raise is not null ? (raise.PreviousEpisodesWatched!.Value, RaisedTo(raise))
                : held is { } before ? (before, totalEpisodes)
                : (Entry.EpisodesWatched, Entry.EpisodesWatched);

            // A sync has changed the count since, or I deleted a record in between.
            if (to != Entry.EpisodesWatched)
                return false;

            // A saved score settles a completion, and so does a count that still reaches the end.
            // An addition doesn't log the score it was given.
            if (completion is not null
                && ((adds && Entry.MyScore > 0) || episodesWatched >= totalEpisodes || _since.Concat(edit.Records).Any(GivesScore)))
                return false;

            var statuses = edit.Records.FindAll(l => l == completion || l.ChangeType == ActivityChangeType.StatusChanged);
            var completedFrom = completion is null ? (WatchStatus?)null : CompletedFrom(completion, older);
            var statusBefore = ActivityDetail.ParseStatusChange(statuses.FirstOrDefault()?.ChangeDetail)?.From ?? completedFrom;
            var statusAfter = completion is not null
                ? WatchStatus.Completed
                : ActivityDetail.ParseStatusChange(statuses.LastOrDefault()?.ChangeDetail)?.To;
            var statusStands = Entry.Status == statusAfter && !_since.Exists(l => ActivityDetail.StatusAfter(l) is not null);

            // Completed at its full count, but the log doesn't have the completion any more. It
            // can't say what the status was, and Completed is over once the count is lower.
            if (!statusStands && Entry.Status == WatchStatus.Completed && Entry.EpisodesWatched >= totalEpisodes)
                return false;

            // The smaller raise, as if I had typed it in that edit. Without a completion everything
            // else of it stays as it is. The records are written anew, to stay in their order.
            if (from < episodesWatched && completion is null)
            {
                Write(edit, ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(episodesWatched), from);
                foreach (var status in statuses)
                    Write(edit, status.ChangeType, status.ChangeDetail!);
                Deleted.AddRange([raise!, .. statuses]);
                Entry = Entry with { EpisodesWatched = episodesWatched };
                return true;
            }

            var undone = new List<ActivityLog>();
            if (raise is not null)
                undone.Add(raise);
            if (statusStands)
            {
                Entry = Entry with { Status = statusBefore!.Value };
                undone.AddRange(statuses);
                if (adds)
                    Write(edit, ActivityChangeType.Added, ActivityDetail.Added(WatchStatus.Watching));
            }

            var endsRewatch = completedFrom == WatchStatus.Rewatching || (completion is not null && ActivityDetail.BacksOutOfRewatch(completion));
            if (endsRewatch)
                PutRewatchCountBack(edit, older, undone);
            else if (completion is not null)
                PutFinishDateBack(edit, older, adds, undone);
            if (raise?.PreviousEpisodesWatched == 0)
                PutStartDateBack(edit, older);

            Entry = Entry with { EpisodesWatched = from };
            if (from < episodesWatched)
                RaiseLess(edit, from, statusStands, endsRewatch);

            Deleted.AddRange(undone);
            _since.AddRange(edit.Records.Except(undone));
            return true;
        }

        // One lower, or the log's count before where that is lower still, since the editor can raise
        // it by more. Only one that finished a rewatch: typed at any other time it is a correction.
        private void PutRewatchCountBack(Edit edit, IEnumerable<ActivityLog> older, List<ActivityLog> undone)
        {
            if (edit.Of(ActivityChangeType.RewatchCountChanged) is not { } record
                || edit.Completion!.ChangeType != ActivityChangeType.Completed
                || ActivityDetail.ParseRewatchCount(record.ChangeDetail) != Entry.RewatchCount
                || ChangedSince(ActivityChangeType.RewatchCountChanged))
                return;

            var logged = older.FirstOrDefault(l => l.ChangeType == ActivityChangeType.RewatchCountChanged)?.ChangeDetail;
            Entry = Entry with
            {
                RewatchCount = Math.Min(Entry.RewatchCount - 1, ActivityDetail.ParseRewatchCount(logged) ?? int.MaxValue),
            };
            undone.Add(record);
        }

        // Empty, where a first watch's completion gave it: its record says so, or it is the edit's own
        // day and wasn't there before. An addition gave the anime whatever date it has.
        private void PutFinishDateBack(Edit edit, IEnumerable<ActivityLog> older, bool adds, List<ActivityLog> undone)
        {
            if (Entry.CompletedAt is not { } date || ChangedSince(ActivityChangeType.FinishDateChanged))
                return;

            var record = edit.Of(ActivityChangeType.FinishDateChanged);
            var given = record is not null
                ? record.ChangeDetail == ActivityDetail.FinishDate(date)
                : adds || (date == DayOf(edit.At)
                    && !WasThere(older, date, ActivityChangeType.FinishDateChanged, ActivityDetail.FinishDate(date), l =>
                        l.ChangeType == ActivityChangeType.Completed
                        && ActivityDetail.ParseCompletedFrom(l.ChangeDetail) != WatchStatus.Rewatching));
            if (!given)
                return;

            Entry = Entry with { CompletedAt = null };
            if (record is not null)
                undone.Add(record);
        }

        // Empty, where the first episodes filled it in. One that I typed has a record.
        private void PutStartDateBack(Edit edit, IEnumerable<ActivityLog> older)
        {
            if (Entry.StartedAt is { } date && date == DayOf(edit.At)
                && edit.Of(ActivityChangeType.StartDateChanged) is null && !ChangedSince(ActivityChangeType.StartDateChanged)
                && !WasThere(older, date, ActivityChangeType.StartDateChanged, ActivityDetail.StartDate(date), l =>
                    l.ChangeType == ActivityChangeType.EpisodeIncremented && l.PreviousEpisodesWatched == 0))
                Entry = Entry with { StartedAt = null };
        }

        // Whether the anime had the date before an edit that could have filled it in: I had entered it,
        // or an earlier edit of that day filled it in.
        private bool WasThere(
            IEnumerable<ActivityLog> older, DateOnly date, ActivityChangeType entered, string detail, Func<ActivityLog, bool> fillsIn) =>
            older.FirstOrDefault(l => l.ChangeType == entered || (fillsIn(l) && DayOf(l.Timestamp) == date)) is { } last
            && (last.ChangeType != entered || last.ChangeDetail == detail);

        // The smaller raise in place of a completion, by the rules for a raise short of the end
        // (UserAnimeEntryEditService's ApplyEpisodesWatched): it picks the anime up, and one from 0
        // fills in the start date. The anime has aired in full, or it couldn't have been completed.
        private void RaiseLess(Edit edit, int from, bool statusStands, bool endsRewatch)
        {
            Write(edit, ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(episodesWatched), from);

            var status = Entry.Status switch
            {
                WatchStatus.PlanToWatch => WatchStatus.Watching,
                WatchStatus.OnHold or WatchStatus.Dropped =>
                    endsRewatch || Entry.CompletedAt is not null ? WatchStatus.Rewatching : WatchStatus.Watching,
                var stays => stays,
            };
            if (statusStands && status != Entry.Status)
            {
                Write(edit, ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(Entry.Status, status));
                Entry = Entry with { Status = status };
            }

            var fillsInStart = from == 0 && Entry is { StartedAt: null, CompletedAt: null }
                && edit.Of(ActivityChangeType.StartDateChanged) is null && !ChangedSince(ActivityChangeType.StartDateChanged);
            Entry = Entry with { EpisodesWatched = episodesWatched, StartedAt = fillsInStart ? DayOf(edit.At) : Entry.StartedAt };
        }

        private void Write(Edit edit, ActivityChangeType type, string detail, int? previousEpisodesWatched = null) =>
            Written.Add(new ActivityLog
            {
                AnimeId = edit.Records[0].AnimeId,
                Timestamp = edit.At,
                ChangeType = type,
                ChangeDetail = detail,
                PreviousEpisodesWatched = previousEpisodesWatched,
            });

        private bool ChangedSince(ActivityChangeType type) => _since.Exists(l => l.ChangeType == type);

        private DateOnly DayOf(DateTimeOffset at) => localTimeConverter.GetLocalDate(at);
    }

    private static int? RaisedTo(ActivityLog count) => ProfileService.ParseNewEpisodesWatched(count);

    private static bool GivesScore(ActivityLog record) =>
        record.ChangeType == ActivityChangeType.ScoreChanged && record.ChangeDetail != ActivityDetail.Score(null);

    // Choosing Rewatching, which starts over at 0. From On hold, Dropped or Plan to watch it can also be
    // "Add to watching", which reads the same and keeps the count. Only that can leave one above 0, so
    // it is passed over, as any status I chose.
    private static bool StartsOver(Edit edit, ActivityLog? raise) =>
        raise is null && edit.Records.Exists(l =>
            ActivityDetail.MovesToRewatching(l)
            && ActivityDetail.ParseStatusChange(l.ChangeDetail)?.From is WatchStatus.Completed or WatchStatus.Watching);

    // The status a completion was reached from. An earlier version's doesn't name it, so there it is
    // the last one in the log, or Watching.
    private static WatchStatus CompletedFrom(ActivityLog completion, IEnumerable<ActivityLog> older)
    {
        if (ActivityDetail.AddsAsCompleted(completion))
            return WatchStatus.Watching;
        if ((ActivityDetail.ParseCompletedFrom(completion.ChangeDetail)
                ?? ActivityDetail.ParseStatusChange(completion.ChangeDetail)?.From) is { } named)
            return named;

        return older.Select(ActivityDetail.StatusAfter).FirstOrDefault(s => s is not null) is { } last and not WatchStatus.Completed
            ? last
            : WatchStatus.Watching;
    }
}
