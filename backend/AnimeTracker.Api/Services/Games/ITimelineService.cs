namespace AnimeTracker.Api.Services.Games;

/// <summary>The Timeline game, run on the server so no start date reaches the browser
/// before the check and the rules are tested (add-timeline-game design.md D1). It
/// reads stored data only and never asks MyAnimeList or AniList anything.</summary>
public interface ITimelineService
{
    /// <summary>The game in progress if there is one, with its cards in the order
    /// dealt, the release years the eligible anime cover, and two posters of popular
    /// anime. No start date, year or month of the five is in it, and a card's titles
    /// lose a year in brackets at their end. A game naming an anime no longer stored
    /// is no game. The Hide NSFW setting shapes the years and posters; a game in
    /// progress keeps the setting it started with.</summary>
    Task<TimelineStateDto> GetStateAsync(bool hideHentai, CancellationToken ct = default);

    /// <summary>How many anime these settings leave, and whether they can give a
    /// game: anime from at least five different months. Throws
    /// <see cref="GameSettingsException"/> for settings that can't describe a
    /// game.</summary>
    Task<GamePoolDto> GetPoolAsync(GameSettings settings, CancellationToken ct = default);

    /// <summary>Deals five anime and starts a game with them, replacing any in
    /// progress. Throws <see cref="GameSettingsException"/> for settings that can't
    /// describe a game and <see cref="TimelineNotPlayableException"/> for ones that
    /// can't give five anime under every rule. The deal comes before anything is
    /// changed, so a refused start leaves a game in progress as it was.</summary>
    Task<TimelineGameDto> StartAsync(GameSettings settings, CancellationToken ct = default);

    /// <summary>Judges the order on screen against the real one and ends the game,
    /// answering with the real order, the dates and the full titles. Throws
    /// <see cref="TimelineRunNotFoundException"/> for a game no longer in progress,
    /// including one a second check ended first, and
    /// <see cref="TimelineOrderMismatchException"/> for an order that isn't the
    /// game's five, which leaves the game as it was.</summary>
    Task<TimelineCheckDto> CheckAsync(int runId, IReadOnlyList<int> order, CancellationToken ct = default);

    /// <summary>Ends a game without checking it, revealing nothing. Throws
    /// <see cref="TimelineRunNotFoundException"/> for a game no longer in
    /// progress.</summary>
    Task EndAsync(int runId, CancellationToken ct = default);
}
