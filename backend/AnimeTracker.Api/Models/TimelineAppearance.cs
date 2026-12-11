namespace AnimeTracker.Api.Models;

/// <summary>One anime dealt in a Timeline game, in the order dealt, five to a game
/// (add-timeline-game design.md D2/D5). It holds only which anime it was: no game
/// id and no result, so it records nothing about how any game went. It outlives
/// the game that dealt it, because holding recently dealt anime back across games
/// is its whole purpose, and is removed with the anime. It is this game's own
/// list, so an anime drawn in another game isn't held back here, and one dealt
/// here isn't held back there.</summary>
public class TimelineAppearance
{
    public long Id { get; set; }
    public int AnimeId { get; set; } // MAL id
}
