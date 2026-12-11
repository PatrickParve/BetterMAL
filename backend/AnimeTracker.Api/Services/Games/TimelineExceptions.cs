namespace AnimeTracker.Api.Services.Games;

/// <summary>The settings are valid but can't give a game: their anime started in
/// fewer than five different months, or no five of them come from five different
/// franchises. The controller answers 409, which the setup screen shows as there
/// not being enough anime for these settings.</summary>
public class TimelineNotPlayableException()
    : Exception("There aren't enough anime for these settings.");

/// <summary>No game in progress has this id: it was checked or ended, or another
/// tab's Start replaced it. The controller answers 404, and the client reads the
/// state again with no notice.</summary>
public class TimelineRunNotFoundException(int runId)
    : Exception($"Game {runId} is not in progress.");

/// <summary>A check whose order isn't the game's five anime, each once. Nothing is
/// checked and the game carries on. The controller answers 400.</summary>
public class TimelineOrderMismatchException(int runId)
    : Exception($"The order must hold game {runId}'s five anime, each once.");
