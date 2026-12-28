using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Mal.Dto;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>Which anime have aired in full, for <see cref="MalStatusResolution.Resolve"/>
/// (fix-log-records-rewatches-and-undo design D9). Answers only where that makes a
/// difference, which is `watching` with a finish date. The stored episodes are read in one
/// query, for those among them that MyAnimeList still has as airing: few, and mostly none.</summary>
public static class MalAiredInFull
{
    /// <summary>For the anime of a list just read, which says itself how far each is.</summary>
    public static Task<HashSet<int>> ReadAsync(
        AnimeTrackerDbContext db, IEnumerable<MalUserAnimeListEdge> edges, DateTimeOffset now, CancellationToken ct = default) =>
        ReadAsync(
            db,
            edges.Select(e => (e.Node.Id, e.Node.Status, e.Node.NumEpisodes is > 0 ? e.Node.NumEpisodes : null, e.ListStatus)),
            now, ct);

    /// <summary>For list statuses read one by one, of stored anime.</summary>
    public static Task<HashSet<int>> ReadAsync(
        AnimeTrackerDbContext db, IEnumerable<(AnimeMetadata Anime, MalListStatus? Status)> listed, DateTimeOffset now, CancellationToken ct = default) =>
        ReadAsync(db, listed.Select(l => (l.Anime.Id, l.Anime.AiringStatus, l.Anime.TotalEpisodes, l.Status)), now, ct);

    private static async Task<HashSet<int>> ReadAsync(
        AnimeTrackerDbContext db, IEnumerable<(int Id, string? AiringStatus, int? TotalEpisodes, MalListStatus? Status)> listed,
        DateTimeOffset now, CancellationToken ct)
    {
        var finishedOnce = listed.Where(a => IsWatchingWithFinishDate(a.Status)).ToList();
        var airing = finishedOnce.Where(a => a.AiringStatus == "currently_airing").Select(a => a.Id).ToList();
        var aired = airing.Count == 0
            ? []
            : await db.EpisodeAirings.AsNoTracking()
                .Where(e => airing.Contains(e.AnimeId) && e.AirsAtUtc <= now)
                .GroupBy(e => e.AnimeId)
                .Select(g => new { AnimeId = g.Key, Episode = g.Max(e => e.Episode) })
                .ToDictionaryAsync(x => x.AnimeId, x => x.Episode, ct);

        return finishedOnce
            .Where(a => AiredEpisodeGate.HasAiredInFull(
                a.AiringStatus, a.TotalEpisodes, aired.TryGetValue(a.Id, out var episode) ? episode : null))
            .Select(a => a.Id)
            .ToHashSet();
    }

    private static bool IsWatchingWithFinishDate(MalListStatus? status) =>
        status?.Status?.TryToWatchStatus(out var read) == true && read == WatchStatus.Watching
        && MalMappingExtensions.ParseMalDate(status.FinishDate) is not null;
}
