using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Games;

/// <summary>Runs Timeline on stored data (add-timeline-game design.md D1-D8). The game
/// in progress is one <see cref="TimelineRun"/> row, deleted when the game is checked
/// or ended, so nothing about a finished game survives; <see cref="TimelineAppearance"/>
/// rows, which hold only which anime were dealt, outlive it to hold them back.
///
/// No start date, year or month of the five is in any response before the check, and
/// a card's titles lose a year in brackets at their end until then
/// (<see cref="TimelineTitles"/>). Nothing here calls MyAnimeList or AniList.</summary>
public class TimelineService(AnimeTrackerDbContext db, TimelineDeal deal, GameLobbyReads lobby) : ITimelineService
{
    public async Task<TimelineStateDto> GetStateAsync(bool hideHentai, CancellationToken ct = default)
    {
        var run = await db.TimelineRuns.AsNoTracking().OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        // A run naming an anime that's no longer stored is no game. This is a read,
        // so it can't delete it; the next Start replaces it.
        var cards = run is null ? null : await CardsAsync(run.AnimeIds, ct);
        var game = run is null || cards is null ? null : new TimelineGameDto(run.Id, cards);

        var years = await lobby.YearsAsync(hideHentai, ct);

        // Nothing to leave out of the tile's art: the five cards of a game in
        // progress are on the board anyway, and a poster carries no date.
        var pictures = await lobby.PopularPostersAsync(hideHentai, ct: ct);

        return new TimelineStateDto(game, years, pictures);
    }

    public async Task<GamePoolDto> GetPoolAsync(GameSettings settings, CancellationToken ct = default)
    {
        settings = settings.Normalized();
        settings.Validate();

        var pool = TimelinePool.Query(db, settings, DateTimeOffset.UtcNow);
        var count = await pool.CountAsync(ct);
        // Fewer anime than cards can't span five months, so that needs no second read.
        var playable = count >= TimelineDeal.Cards && await TimelinePool.PlayableAsync(pool, ct);
        return new GamePoolDto(count, playable);
    }

    public async Task<TimelineGameDto> StartAsync(GameSettings settings, CancellationToken ct = default)
    {
        settings = settings.Normalized();
        settings.Validate();

        // Everything that can refuse comes before anything is deleted, so a refused
        // Start leaves a game in progress as it was.
        var pool = await TimelinePool.Query(db, settings, DateTimeOffset.UtcNow).ToTimelineCandidates().ToListAsync(ct);
        var dealt = await deal.DealAsync(pool, ct) ?? throw new TimelineNotPlayableException();
        var cards = await CardsAsync(dealt, ct) ?? throw new TimelineNotPlayableException();

        TimelineRun run;
        for (var attempt = 1; ; attempt++)
        {
            // Only a second tab can reach Start with a game in progress. If that tab
            // checks or ends it while the old row is being deleted, the delete finds
            // no row: delete what's there now instead.
            db.TimelineRuns.RemoveRange(await db.TimelineRuns.ToListAsync(ct));
            run = new TimelineRun
            {
                AnimeIds = [.. dealt],
                YearFrom = settings.YearFrom,
                YearTo = settings.YearTo,
                MediaTypes = settings.MediaTypes,
                ListScope = settings.List,
                HideHentai = settings.HideHentai,
            };
            db.TimelineRuns.Add(run);
            // One row per card, in the order dealt.
            db.TimelineAppearances.AddRange(dealt.Select(id => new TimelineAppearance { AnimeId = id }));

            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateConcurrencyException) when (attempt == 1)
            {
                db.ChangeTracker.Clear();
            }
        }

        return new TimelineGameDto(run.Id, cards);
    }

    public async Task<TimelineCheckDto> CheckAsync(int runId, IReadOnlyList<int> order, CancellationToken ct = default)
    {
        var run = await db.TimelineRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            ?? throw new TimelineRunNotFoundException(runId);
        if (order.Count != run.AnimeIds.Count || !new HashSet<int>(order).SetEquals(run.AnimeIds))
            throw new TimelineOrderMismatchException(runId);

        var ids = run.AnimeIds.ToArray();
        var anime = await db.AnimeMetadata.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Title, a.EnglishTitle, a.PictureUrl, a.MediaType, a.AiredFrom })
            .ToListAsync(ct);
        var onMyList = (await db.UserAnimeEntries.AsNoTracking()
            .Where(e => ids.Contains(e.AnimeId))
            .Select(e => e.AnimeId)
            .ToListAsync(ct)).ToHashSet();

        // The game ends with the check, whatever it finds. A second check of the same
        // game, from a double press or another tab, finds no row to delete and loses.
        db.TimelineRuns.Remove(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new TimelineRunNotFoundException(runId);
        }

        // An anime of the game is no longer stored, so its card can't be shown: the
        // game is gone, as the state read already says.
        if (anime.Count != ids.Length)
            throw new TimelineRunNotFoundException(runId);

        // Earliest first. The five started in five different months (design D4), so
        // the month settles it; the day and then the id only matter if a date has
        // changed since the deal.
        var real = anime.OrderBy(a => a.AiredFrom ?? DateOnly.MaxValue).ThenBy(a => a.Id).ToList();
        var cards = real.Select((a, place) => new TimelineCheckedCardDto(
            a.Id, a.Title, a.EnglishTitle, a.PictureUrl, a.MediaType,
            a.AiredFrom?.Year, a.AiredFrom?.Month,
            onMyList.Contains(a.Id),
            order[place] == a.Id)).ToList();

        return new TimelineCheckDto(cards.Count(c => c.RightPlace), [.. order], cards);
    }

    public async Task EndAsync(int runId, CancellationToken ct = default)
    {
        var run = await db.TimelineRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            ?? throw new TimelineRunNotFoundException(runId);

        db.TimelineRuns.Remove(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A check or another End got there first: the game is gone either way.
            throw new TimelineRunNotFoundException(runId);
        }
    }

    /// <summary>The cards of these anime, in this order, with each title through
    /// <see cref="TimelineTitles.WithoutYear"/>, or null when one of them is no longer
    /// stored.</summary>
    private async Task<List<TimelineCardDto>?> CardsAsync(IReadOnlyList<int> animeIds, CancellationToken ct)
    {
        var ids = animeIds.ToArray();
        var byId = await db.AnimeMetadata.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Title, a.EnglishTitle, a.PictureUrl, a.MediaType })
            .ToDictionaryAsync(a => a.Id, ct);
        if (ids.Any(id => !byId.ContainsKey(id)))
            return null;

        return ids.Select(id => byId[id])
            .Select(a => new TimelineCardDto(
                a.Id,
                TimelineTitles.WithoutYear(a.Title),
                TimelineTitles.WithoutYear(a.EnglishTitle),
                a.PictureUrl,
                a.MediaType))
            .ToList();
    }
}
