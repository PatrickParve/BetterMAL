namespace AnimeTracker.Api.Services.ScoreHistory;

/// <summary>One point of a score history: a score on a local calendar date.
/// A date-only value, so a viewer's timezone can never move a point across
/// midnight (add-score-history-graph design.md D6).</summary>
public record ScoreHistoryPointDto(DateOnly Date, double Score);

/// <summary>What aired on one local calendar date of an anime's history
/// (redesign-score-history design.md D2, D3): episodes <paramref name="First"/>
/// to <paramref name="Last"/>, the same number twice for a single episode.
/// <paramref name="Score"/> is the score the history held when the earliest of
/// them aired, so a change later that day comes after it.</summary>
public record ScoreHistoryAiringDto(DateOnly Date, int First, int Last, double Score);

/// <summary>A main-line entry that came out while its series' line was being
/// recorded, or was already on air when it began (redesign-score-history
/// design.md D3, D6). <paramref name="Date"/> is where it stands on the line,
/// always the date of one of its points; <paramref name="AiredFrom"/> is the
/// entry's own first-episode date, which is earlier only for one already on air
/// when the line began. <paramref name="Score"/> is what the line held before
/// that date or, on the line's first date, the score there. Carries both titles
/// so the client picks the one the user reads, as every other entry does.</summary>
public record ScoreHistoryMarkerDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    DateOnly AiredFrom,
    DateOnly Date,
    double Score);

/// <summary>An anime's or a series' score history, every list oldest first. An
/// anime's carries what aired and no markers, a series' the other way round, so
/// one overlay draws both. <paramref name="EpisodesPending"/> is true for an
/// anime whose episode dates were never fetched and whose history could hold one
/// of them (redesign-score-history design.md D7); a series' is always false.</summary>
public record ScoreHistoryDto(
    List<ScoreHistoryPointDto> Points,
    List<ScoreHistoryAiringDto> Airings,
    List<ScoreHistoryMarkerDto> Markers,
    bool EpisodesPending)
{
    /// <summary>A history with nothing in it: nothing was ever recorded.</summary>
    public static ScoreHistoryDto Empty => new([], [], [], EpisodesPending: false);
}
