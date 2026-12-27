namespace AnimeTracker.Api.Services.ScoreHistory;

/// <summary>Fetches the episode dates an anime's score history lacks
/// (redesign-score-history design.md D7). Apart from
/// <see cref="IScoreHistoryService"/> so that every read there stays a stored-data
/// read: the graph shows at once, and what AniList's rate limit holds up is a
/// second request.</summary>
public interface IScoreHistoryRefreshService
{
    /// <summary>Fetches the anime's episode dates from AniList if its history is
    /// still waiting for them (<see cref="ScoreHistoryDto.EpisodesPending"/>), and
    /// answers with the whole history as it then stands. Calls at once for one anime
    /// make one fetch. A fetch that fails, or takes longer than
    /// <see cref="ScoreHistoryRefreshService.FetchLimit"/>, is logged, never thrown: the
    /// answer is the stored history, still pending.</summary>
    Task<ScoreHistoryDto> RefreshAnimeAsync(int animeId, CancellationToken ct = default);
}
