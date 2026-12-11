namespace AnimeTracker.Api.Models;

/// <summary>The one Timeline game in progress, and nothing else about it
/// (add-timeline-game design.md D2). Deleted when the game is checked or ended, so
/// "in progress" is simply "a row exists" and no result, best order or history
/// lives anywhere. How the player has arranged the cards isn't here: that stays
/// in the browser until the check (design D3). The settings are the ones the game
/// started with, so a later Hide NSFW change doesn't alter a game under way.
///
/// No concurrency token: nothing ever updates a run. Start replaces it, and Check
/// and End delete it, so the only race is two deletes, which the second loses
/// because it finds no row.</summary>
public class TimelineRun
{
    public int Id { get; set; }

    /// <summary>The five anime, in the order they were dealt, which is never the
    /// order they aired. No foreign key (an array can't have one): a run naming an
    /// anime that is no longer stored is no game, and the next Start replaces
    /// it.</summary>
    public List<int> AnimeIds { get; set; } = [];

    public int? YearFrom { get; set; }
    public int? YearTo { get; set; }

    /// <summary>Null means every type.</summary>
    public List<string>? MediaTypes { get; set; }

    public GameListScope ListScope { get; set; }
    public bool HideHentai { get; set; }
}
