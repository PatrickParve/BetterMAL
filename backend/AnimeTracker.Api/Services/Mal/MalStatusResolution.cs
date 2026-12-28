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
    /// other is Rewatching when it has a finish date on MAL and its anime has aired
    /// in full, for which <see cref="MalAiredInFull"/> gives the answer.</summary>
    /// <param name="local">The entry's status here, or null when the anime isn't on my
    /// list here. A new <see cref="UserAnimeEntry"/> says Watching, the enum's first
    /// value, so its own status must never be given for one just created.</param>
    public static WatchStatus Resolve(WatchStatus? local, WatchStatus remote, DateOnly? finishDate, bool airedInFull) =>
        ResolveAgainstLocal(
            local, remote == WatchStatus.Watching && finishDate is not null && airedInFull ? WatchStatus.Rewatching : remote);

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
