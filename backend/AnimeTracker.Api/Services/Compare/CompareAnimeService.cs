using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Metadata;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Compare;

public class CompareAnimeService(
    AnimeTrackerDbContext db,
    IEpisodeScheduleService scheduleService,
    IMalCompareClient malClient,
    RefreshGate refreshGate,
    CompareAnimeStore store,
    ILogger<CompareAnimeService> logger) : ICompareAnimeService
{
    /// <summary>The most distinct anime one lookup answers. A list of 5,000 anime is far below
    /// it; the cap only keeps one request's query bounded (design.md D9).</summary>
    public const int MaxLookupIds = 20_000;

    private const string HentaiRating = "rx";

    public async Task<CompareAnimeLookupDto> LookupAsync(IReadOnlyCollection<int> animeIds, CancellationToken ct = default)
    {
        var ids = animeIds.Distinct().ToList();
        if (ids.Count > MaxLookupIds)
            throw new CompareLookupTooLargeException(MaxLookupIds);

        var stored = await ReadAsync(ids, ct);

        return new CompareAnimeLookupDto(
            ids.Where(stored.ContainsKey).Select(id => stored[id]).ToList(),
            ids.Where(id => !stored.ContainsKey(id)).ToList());
    }

    public async Task<CompareAnimeDto?> FetchAsync(int animeId, CancellationToken ct = default)
    {
        if (await ReadOneAsync(animeId, ct) is { HasDetails: true } stored)
            return stored;

        // The detail page's own key: this fetch and a first visit to the anime's page take
        // turns, and whichever comes second checks again here, so the two never make
        // overlapping MyAnimeList requests for one anime. Two overlapping compare fetches of
        // one anime take turns the same way.
        using (await refreshGate.LockAsync($"anime:{animeId}", ct))
        {
            if (await ReadOneAsync(animeId, ct) is { HasDetails: true } storedMeanwhile)
                return storedMeanwhile;

            var node = await FetchFromMalAsync(animeId, ct);
            if (node is null)
                return null;

            await store.StoreAsync([node], ct);
        }

        return await ReadOneAsync(animeId, ct);
    }

    private async Task<MalAnimeNode?> FetchFromMalAsync(int animeId, CancellationToken ct)
    {
        try
        {
            return await malClient.GetCompareAnimeAsync(animeId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Compare: fetching anime {AnimeId} from MyAnimeList failed.", animeId);
            throw new CompareAnimeFetchFailedException(FailureReason(ex), ex);
        }
    }

    /// <summary>Why a fetch failed, for the notice the page shows. A 404 never gets here: the
    /// client's read answers it with null.</summary>
    private static string FailureReason(Exception ex) => MalCallFailure.Classify(ex) == MalCallFailureKind.Outage
        ? "MyAnimeList couldn't be reached."
        : "MyAnimeList didn't give its details.";

    private async Task<CompareAnimeDto?> ReadOneAsync(int animeId, CancellationToken ct) =>
        (await ReadAsync([animeId], ct)).GetValueOrDefault(animeId);

    /// <summary>One untracked query over the anime, then the batch aired-episodes read My list
    /// makes, keyed by anime id. Writes nothing.</summary>
    private async Task<Dictionary<int, CompareAnimeDto>> ReadAsync(List<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];

        var rows = await db.AnimeMetadata.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                a.Title,
                a.EnglishTitle,
                a.PictureUrl,
                a.MediaType,
                a.TotalEpisodes,
                a.MalScore,
                a.AiringStatus,
                IsHentai = a.Rating == HentaiRating,
                a.Genres,
                a.Studios,
                a.AiredFrom,
                a.AverageEpisodeDurationSeconds,
                a.LastSyncedAt,
            })
            .ToListAsync(ct);

        // The whole-anime read, with what it looks at: it counts a finished show as fully
        // aired, which the read by ids can't.
        var airedByAnimeId = await scheduleService.EpisodesAiredAsOfAsync(
            rows.Select(r => new AnimeMetadata
            {
                Id = r.Id,
                Title = r.Title,
                AiringStatus = r.AiringStatus,
                TotalEpisodes = r.TotalEpisodes,
            }).ToList(),
            DateTimeOffset.UtcNow, ct);

        return rows.ToDictionary(r => r.Id, r => new CompareAnimeDto(
            r.Id,
            r.Title,
            r.EnglishTitle,
            r.PictureUrl,
            r.MediaType,
            r.TotalEpisodes,
            r.MalScore,
            r.AiringStatus,
            airedByAnimeId.TryGetValue(r.Id, out var episodesAired) ? episodesAired : null,
            r.IsHentai,
            r.Genres ?? [],
            r.Studios ?? [],
            r.AiredFrom,
            r.AverageEpisodeDurationSeconds,
            CompareAnimeStore.HasDetails(r.LastSyncedAt, r.Genres)));
    }
}
