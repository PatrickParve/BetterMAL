using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Games;

/// <summary>What a Timeline deal needs to know about one anime it can deal: the four
/// columns every game's draw takes, and the month the anime started in, as
/// <see cref="TimelinePool.MonthKey"/>.</summary>
public record TimelineCandidate(PickCandidate Pick, int Month);

/// <summary>Which stored anime a game of Timeline can deal (add-timeline-game design.md
/// D4, spec `timeline-game-selection`): the other games' pool, less every anime whose
/// start date isn't stored, since a card with no date can't be placed. Every setting
/// means what it means in the other games, because <see cref="Query"/> is
/// <see cref="GamePool.Query"/> with one rule added. What the setup screen counts is
/// what a game deals from.</summary>
public static class TimelinePool
{
    /// <summary><see cref="GamePool.Query"/>'s anime with a start date. Not
    /// tracked.</summary>
    public static IQueryable<AnimeMetadata> Query(
        AnimeTrackerDbContext db, GameSettings settings, DateTimeOffset nowUtc) =>
        GamePool.Query(db, settings, nowUtc).Where(a => a.AiredFrom != null);

    /// <summary>The month a date falls in, as one number: two dates share it exactly
    /// when they fall in the same month of the same year, and the months of later
    /// years are larger, so it sorts as the dates do.</summary>
    public static int MonthKey(DateOnly date) => date.Year * 12 + date.Month;

    /// <summary>The different months the pool's anime started in, one row each.
    /// <see cref="MonthKey"/>, written so the database can work it out.</summary>
    public static IQueryable<int> Months(IQueryable<AnimeMetadata> pool) =>
        pool.Select(a => a.AiredFrom!.Value.Year * 12 + a.AiredFrom!.Value.Month).Distinct();

    /// <summary>Whether the pool can give a game: no two of the five may have
    /// started in the same month, so it needs anime from at least
    /// <see cref="TimelineDeal.Cards"/> different months. Exact for the month rule.
    /// The franchise rule isn't counted: a pool it alone leaves undealable is refused
    /// by Start, not here (design D4).</summary>
    public static async Task<bool> PlayableAsync(IQueryable<AnimeMetadata> pool, CancellationToken ct = default) =>
        await Months(pool).CountAsync(ct) >= TimelineDeal.Cards;

    /// <summary>What a deal draws on, rather than whole rows. The month is worked out
    /// here from the date the query returns.</summary>
    public static IQueryable<TimelineCandidate> ToTimelineCandidates(this IQueryable<AnimeMetadata> pool) =>
        pool.Select(a => new TimelineCandidate(
            new PickCandidate(a.Id, a.MalScore!.Value, a.PopularityRank, a.UserEntry != null),
            MonthKey(a.AiredFrom!.Value)));
}
