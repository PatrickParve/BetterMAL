using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>What the log says of a rewatch that becomes Completed, whether an edit or a declined
/// held change takes it there (fix-log-records-rewatches-and-undo design D4).</summary>
public static class RewatchEnding
{
    /// <summary>Finished: the episodes filled in, the move back to Rewatching for one I had set
    /// aside, and the completion. The new rewatch count is recorded by whoever raises it. Backed
    /// out of: a status change alone, holding the count before, so that nothing says I watched
    /// the rest.</summary>
    /// <param name="before">Rewatching, or the status I had set it aside with.</param>
    /// <param name="finished">Whether I finished it.</param>
    /// <param name="episodesBefore">The count it stood at.</param>
    /// <param name="episodesAfter">The count it is completed with.</param>
    public static IEnumerable<(ActivityChangeType Type, string Detail, int? PreviousEpisodesWatched)> Records(
        WatchStatus before, bool finished, int episodesBefore, int episodesAfter)
    {
        if (!finished)
        {
            yield return (ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(before, WatchStatus.Completed), episodesBefore);
            yield break;
        }

        if (episodesAfter != episodesBefore)
            yield return (ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(episodesAfter), episodesBefore);
        if (before != WatchStatus.Rewatching)
            yield return (ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(before, WatchStatus.Rewatching), null);
        yield return (ActivityChangeType.Completed, ActivityDetail.CompletedFrom(WatchStatus.Rewatching), null);
    }
}
