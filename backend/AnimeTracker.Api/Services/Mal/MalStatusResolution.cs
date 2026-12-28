using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>design.md D1: the single rewatch-preserving rule every path that
/// reads a MAL list status back onto a local entry must apply. MAL has no
/// Rewatching status, so a rewatch is pushed as `watching`
/// (see <see cref="MalMappingExtensions.ToMalStatusString"/>) — without this,
/// reading that `watching` back would demote the rewatch to Watching.</summary>
public static class MalStatusResolution
{
    /// <summary>What a list status read from MAL makes of an entry
    /// (fix-log-records-rewatches-and-undo design D9). Only `watching` needs
    /// reading: an entry that is Watching or Rewatching here keeps that, and any
    /// other is Rewatching when I finished it before and its anime has aired in full,
    /// for which <see cref="MalAiredInFull"/> gives the answer. MAL's finish date says
    /// that I finished it. Where neither side has one, being Completed here says it,
    /// unless that is an edit MAL hasn't been sent. A finish date here alone says that
    /// the completion was taken back on my other computer.</summary>
    /// <param name="local">The entry as it was here before MAL's values, or null when the
    /// anime isn't on my list here. Never one just created for MAL's values: it says
    /// Watching, the enum's first value.</param>
    /// <param name="finishDate">MAL's.</param>
    public static WatchStatus Resolve(UserAnimeEntry? local, WatchStatus remote, DateOnly? finishDate, bool airedInFull)
    {
        var finishedBefore = finishDate is not null
            || local is { Status: WatchStatus.Completed, CompletedAt: null, PendingSync: false };

        return ResolveAgainstLocal(
            local?.Status, remote == WatchStatus.Watching && finishedBefore && airedInFull ? WatchStatus.Rewatching : remote);
    }

    /// <summary>The part of <see cref="Resolve"/> that looks at the local status, for a
    /// status that has been read from MAL before: accepting a reviewed difference.
    /// Watching and Rewatching are both `watching` on MAL, so an entry that is either
    /// here stays what it is.</summary>
    public static WatchStatus ResolveAgainstLocal(WatchStatus? local, WatchStatus remote) =>
        local is WatchStatus.Watching or WatchStatus.Rewatching && remote is WatchStatus.Watching or WatchStatus.Rewatching
            ? local.Value
            : remote;

    /// <summary>design.md D8a: whether a local entry's six pushed fields
    /// already match what MyAnimeList reports back for it — the same
    /// rewatch-preserving rule as <see cref="ResolveAgainstLocal"/> applied to
    /// status, so a local Rewatching pushed to MAL as `watching` reads back as
    /// agreeing rather than as a difference. Lifted out of
    /// ReconciliationService so the read-back rule is stated once for every
    /// caller that needs it.</summary>
    public static bool MatchesRemote(UserAnimeEntry local, UserAnimeEntry remote)
    {
        var statusMatches = local.Status == remote.Status
            || (local.Status == WatchStatus.Rewatching && remote.Status == WatchStatus.Watching);

        return statusMatches
            && local.EpisodesWatched == remote.EpisodesWatched
            && local.MyScore == remote.MyScore
            && local.RewatchCount == remote.RewatchCount
            && local.StartedAt == remote.StartedAt
            && local.CompletedAt == remote.CompletedAt;
    }
}
