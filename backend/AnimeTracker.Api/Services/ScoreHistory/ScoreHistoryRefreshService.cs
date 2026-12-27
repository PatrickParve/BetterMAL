using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;

namespace AnimeTracker.Api.Services.ScoreHistory;

public class ScoreHistoryRefreshService(
    IScoreHistoryService historyService,
    IEpisodeScheduleRefreshService airingRefreshService,
    RefreshGate refreshGate,
    ILogger<ScoreHistoryRefreshService> logger,
    TimeSpan? fetchLimit = null) : IScoreHistoryRefreshService
{
    /// <summary>How long a call waits for the dates: another call's fetch, AniList's rate
    /// limit and its answers together. Under the 60 seconds after which nginx would answer
    /// in the app's place, which the page takes for the app being down.</summary>
    public static readonly TimeSpan FetchLimit = TimeSpan.FromSeconds(50);

    private readonly TimeSpan _fetchLimit = fetchLimit ?? FetchLimit;

    public async Task<ScoreHistoryDto> RefreshAnimeAsync(int animeId, CancellationToken ct = default)
    {
        var stored = await historyService.GetAnimeHistoryAsync(animeId, ct);
        if (!stored.EpisodesPending)
            return stored;

        try
        {
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limited.CancelAfter(_fetchLimit);

            // A key of its own: the detail page's "anime:{id}" guards its MyAnimeList
            // fetch, which must not wait behind AniList's rate limit.
            using (await refreshGate.LockAsync($"score-history-episodes:{animeId}", limited.Token))
            {
                // A call that waited here behind another's fetch finds the dates stored.
                if ((await historyService.GetAnimeHistoryAsync(animeId, limited.Token)).EpisodesPending)
                    await airingRefreshService.RefreshOneAsync(animeId, ct: limited.Token);
            }
        }
        // The caller going away is theirs to see. Anything else, the limit included, just
        // means no dates this time: a failed fetch leaves no airing-fetched mark, so the
        // history stays pending and the next opening tries again.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Fetching episode dates for the score history of anime {AnimeId} failed; will retry when it is next opened.", animeId);
        }

        return await historyService.GetAnimeHistoryAsync(animeId, ct);
    }
}
