using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Services.Airing;

/// <summary>Thin reader over <see cref="IEpisodeAiringRepository"/>'s stored
/// AniList rows. No estimation, no fallback: a value this can't read from a
/// stored row comes back null, meaning "unknown" to every caller. The one
/// exception is the aired count of a finished show with a known total, which is
/// at least that total.</summary>
public class EpisodeScheduleService(
    IEpisodeAiringRepository repository,
    IBroadcastLocalTimeConverter converter) : IEpisodeScheduleService
{
    public async Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default)
    {
        var dayStartUtc = converter.LocalMidnightUtc(localDate);
        var dayEndUtc = converter.LocalMidnightUtc(localDate.AddDays(1));
        var rows = await repository.GetRowsInRangeAsync([anime.Id], dayStartUtc, dayEndUtc, ct);
        if (rows.Count == 0)
            return null;

        var row = rows[0];
        return ToResolved(row);
    }

    public async Task<Dictionary<int, List<ResolvedEpisode>>> ResolveOnLocalDateAsync(IReadOnlyCollection<AnimeMetadata> anime, DateOnly localDate, CancellationToken ct = default)
    {
        var animeIds = anime.Select(a => a.Id).ToList();
        if (animeIds.Count == 0)
            return [];

        var dayStartUtc = converter.LocalMidnightUtc(localDate);
        var dayEndUtc = converter.LocalMidnightUtc(localDate.AddDays(1));
        var rows = await repository.GetRowsInRangeAsync(animeIds, dayStartUtc, dayEndUtc, ct);

        // Rows come back ordered by AirsAtUtc (GetRowsInRangeAsync's contract),
        // so each anime's list is in air order and its first row is the same
        // earliest row the per-anime read takes.
        var result = new Dictionary<int, List<ResolvedEpisode>>();
        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.AnimeId, out var episodes))
                result[row.AnimeId] = episodes = [];
            episodes.Add(ToResolved(row));
        }
        return result;
    }

    private ResolvedEpisode ToResolved(EpisodeAiring row) =>
        new(converter.GetLocalTime(row.AirsAtUtc), row.Episode, row.AirsAtUtc);

    public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
        repository.GetNextAiringInstantAsync(anime.Id, afterUtc, ct);

    public Task<Dictionary<int, DateTimeOffset>> NextAiringInstantAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
        repository.GetNextAiringInstantsAsync(anime.Select(a => a.Id).ToList(), afterUtc, ct);

    public async Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
        AiredSoFar(anime, await repository.GetMaxAiredEpisodeAsync(anime.Id, nowUtc, ct));

    public async Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var result = await EpisodesAiredAsOfAsync(anime.Select(a => a.Id).ToList(), nowUtc, ct);

        // The status and the total are already loaded, so this needs no further read.
        foreach (var a in anime)
            if (AiredSoFar(a, result.TryGetValue(a.Id, out var stored) ? stored : null) is { } aired)
                result[a.Id] = aired;

        return result;
    }

    public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
        repository.GetMaxAiredEpisodesAsync(animeIds, nowUtc, ct);

    // episode-airing-data "A finished show counts as fully aired": AniList can
    // date only the first of several episodes released together, so for a
    // finished show the total says how many are out. Where more episodes than
    // that are stored as aired, the stored figure stands.
    private static int? AiredSoFar(AnimeMetadata anime, int? highestStored) =>
        anime is { AiringStatus: "finished_airing", TotalEpisodes: { } total }
            ? Math.Max(total, highestStored ?? 0)
            : highestStored;
}
