using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Ranking;

namespace AnimeTracker.Api.Services.Library;

public class MyTopAnimeService(
    IAnimeRankingService rankingService,
    IEpisodeScheduleService scheduleService) : IMyTopAnimeService
{
    public async Task<List<TopAnimeItemDto>> GetAsync(CancellationToken ct = default)
    {
        var ranking = await rankingService.GetSnapshotAsync(ct);

        // One read for the whole list, as TopAnimeService does.
        var airedSoFarByAnimeId = await scheduleService.EpisodesAiredAsOfAsync(
            ranking.RankedEntries.Select(e => e.Anime).ToList(), DateTimeOffset.UtcNow, ct);

        return ranking.RankedEntries
            .Select(e => TopAnimeItemDto.From(
                ranking.RankOf(e.AnimeId)!.Value,
                e.Anime,
                e,
                airedSoFarByAnimeId.TryGetValue(e.AnimeId, out var aired) ? aired : null))
            .ToList();
    }
}
