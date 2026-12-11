using AnimeTracker.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Games;

/// <summary>Deals a game of Timeline (add-timeline-game design.md D4/D5, spec
/// `timeline-game-selection`): five anime from five different start months and five
/// different franchises, so the month and year the check shows always settle the
/// order and no sequel gives itself away; drawn one at a time on Guess the Anime's
/// curve, with this game's own recent deals held back; then put in a random order
/// that is never the order they aired in. Stored data only, so it never asks
/// MyAnimeList or AniList anything.</summary>
public class TimelineDeal(AnimeTrackerDbContext db, Random random)
{
    /// <summary>How many anime a game deals. The one place the number lives.</summary>
    public const int Cards = 5;

    /// <summary>How many times a deal that runs out of anime before the fifth is
    /// tried again from the start before the settings count as unplayable.</summary>
    public const int MaxAttempts = 10;

    /// <summary>The five anime of a new game, in the order dealt, or null when the
    /// pool can't give five that meet every rule: it spans fewer than five months, or
    /// <see cref="MaxAttempts"/> deals in a row ran out first. Each pick is
    /// <see cref="GamePicker.Pick"/>'s weighted draw, and after it the pick, every
    /// anime of its month and every anime of its franchise are out of the rest of
    /// the deal. <paramref name="pool"/> is the whole pool, since the hold-back's
    /// length follows its size.</summary>
    public async Task<List<int>?> DealAsync(IReadOnlyList<TimelineCandidate> pool, CancellationToken ct = default)
    {
        var monthOf = pool.ToDictionary(c => c.Pick.AnimeId, c => c.Month);
        var sameMonth = pool.ToLookup(c => c.Month, c => c.Pick.AnimeId);
        if (sameMonth.Count < Cards)
            return null;

        var candidates = pool.Select(c => c.Pick).ToList();
        var recent = await RecentAsync(pool.Count, ct);
        // An anime's franchise is read once a Start, however many deals it takes.
        var franchises = new Dictionary<int, List<int>>();

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var excluded = new HashSet<int>();
            var dealt = new List<int>(Cards);
            while (dealt.Count < Cards)
            {
                var pick = GamePicker.Pick(
                    candidates, excluded, avoidScore: null, recent, GuessTheAnimeWeights.Popularity, random);
                if (pick is null)
                    break;

                dealt.Add(pick.AnimeId);
                excluded.Add(pick.AnimeId);
                excluded.UnionWith(sameMonth[monthOf[pick.AnimeId]]);
                if (!franchises.TryGetValue(pick.AnimeId, out var franchise))
                    franchises[pick.AnimeId] = franchise = await Related(db, pick.AnimeId).ToListAsync(ct);
                excluded.UnionWith(franchise);
            }

            if (dealt.Count == Cards)
                return DealtOrder([.. dealt.OrderBy(id => monthOf[id])], random);
        }

        return null;
    }

    /// <summary>Every anime of the same franchise as <paramref name="animeId"/>, as
    /// far as the stored data says: any anime MyAnimeList lists among its related
    /// anime, or that lists it, whatever the kind of relation, and every member of a
    /// series it's a member of. The two sources are used together, as either can
    /// know a pair the other doesn't. Stored rows only: a relation never stored keeps
    /// nobody apart.</summary>
    public static IQueryable<int> Related(AnimeTrackerDbContext db, int animeId) =>
        db.AnimeRelatedAnime.Where(r => r.AnimeId == animeId).Select(r => r.RelatedAnimeId)
            .Union(db.AnimeRelatedAnime.Where(r => r.RelatedAnimeId == animeId).Select(r => r.AnimeId))
            .Union(db.SeriesMembers
                .Where(m => db.SeriesMembers.Any(own => own.AnimeId == animeId && own.SeriesId == m.SeriesId))
                .Select(m => m.AnimeId));

    /// <summary>The dealt order of five anime given in the order they aired: a
    /// Fisher–Yates shuffle on <paramref name="random"/>, shuffled again while it
    /// comes out as the real order, so a game can never be won without moving a
    /// card. Every other order is equally likely.</summary>
    public static List<int> DealtOrder(IReadOnlyList<int> realOrder, Random random)
    {
        var order = realOrder.ToList();
        // With fewer than two different anime, every order is the real one.
        if (order.Distinct().Count() < 2)
            return order;

        do
        {
            for (var i = order.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
        }
        while (order.SequenceEqual(realOrder));

        return order;
    }

    /// <summary>How many anime ago each anime of the hold-back window was dealt, 0
    /// for the latest. The window follows the pool's size (design D5). This game's own
    /// list: the other games' have no effect.</summary>
    private async Task<Dictionary<int, int>> RecentAsync(int poolSize, CancellationToken ct)
    {
        var recentIds = await db.TimelineAppearances.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Take(GameWeights.Cooldown(poolSize))
            .Select(a => a.AnimeId)
            .ToListAsync(ct);

        return GameWeights.RoundsAgo(recentIds);
    }
}
