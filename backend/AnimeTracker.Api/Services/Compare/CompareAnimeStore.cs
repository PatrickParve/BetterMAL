using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Search;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Compare;

/// <summary>Stores the anime the compare page asked MyAnimeList about, read with
/// <see cref="IMalCompareClient"/>'s anime fields: the one its own fetch brought
/// (<see cref="CompareAnimeService"/>), or all that came with a user's list
/// (<see cref="CompareMalListService"/>). One way for both, so an anime is stored the same
/// whichever brought it (compare-with-a-mal-user design.md D7).
/// <para>It writes no listing row and no relations, runs no change detection (so no series build
/// is queued), and leaves <c>LastSyncedAt</c> alone (add-compare-stats design.md D5): the anime
/// still counts as never fully fetched, and its detail page still makes its first full
/// fetch.</para></summary>
public class CompareAnimeStore(AnimeTrackerDbContext db, IAnimeSearchIndex searchIndex)
{
    /// <summary>Stores what is new in <paramref name="nodes"/>, all in one save: an anime the app
    /// has never stored gets a row, one stored without its details gains those, and one that has
    /// them stays as it is. The search index is marked stale once, and only when something was
    /// saved, since both writes bring studios, which the type-ahead looks through
    /// (add-studio-pages design.md D9).</summary>
    public async Task StoreAsync(IReadOnlyCollection<MalAnimeNode> nodes, CancellationToken ct = default)
    {
        // MyAnimeList may give an anime twice when the list changes between two pages.
        var byId = nodes.DistinctBy(node => node.Id).ToDictionary(node => node.Id);

        // Another writer (a visit to the anime's page, a season's listing) may store one of
        // these between the read and the write. The second attempt reads what is there now,
        // keeps it by the same rules, and saves the rest.
        for (var attempt = 1; ; attempt++)
        {
            var written = await ApplyAsync(byId, ct);
            if (written.Count == 0)
                return;

            try
            {
                await db.SaveChangesAsync(ct);
                searchIndex.Invalidate();
                return;
            }
            catch (DbUpdateException) when (attempt == 1 && !ct.IsCancellationRequested)
            {
                LetGoOf(written);
            }
            catch
            {
                // The context is the request's, and its next save would carry these along.
                LetGoOf(written);
                throw;
            }
        }
    }

    /// <summary>Puts what <paramref name="byId"/> brings on the context, unsaved, and returns the
    /// rows it changed or added.</summary>
    private async Task<List<AnimeMetadata>> ApplyAsync(Dictionary<int, MalAnimeNode> byId, CancellationToken ct)
    {
        var ids = byId.Keys.ToList();
        var stored = await db.AnimeMetadata.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.LastSyncedAt, a.Genres })
            .ToListAsync(ct);

        // Only the rows without their details are loaded whole. They are all such a row gains:
        // its titles, picture, scores, total and rating stay as stored.
        var bareIds = stored.Where(a => !HasDetails(a.LastSyncedAt, a.Genres)).Select(a => a.Id).ToList();
        var written = bareIds.Count == 0
            ? []
            : await db.AnimeMetadata.Where(a => bareIds.Contains(a.Id)).ToListAsync(ct);
        foreach (var bare in written)
            byId[bare.Id].ApplyCompareDetailsTo(bare);

        // Never stored: the lean row a listing would give it, and the details, its premiere
        // date among them.
        var now = DateTimeOffset.UtcNow;
        foreach (var node in byId.Values.ExceptBy(stored.Select(a => a.Id), node => node.Id))
        {
            var created = node.ToLeanAnimeMetadata(now);
            node.ApplyCompareDetailsTo(created);
            db.AnimeMetadata.Add(created);
            written.Add(created);
        }

        return written;
    }

    private void LetGoOf(List<AnimeMetadata> written)
    {
        foreach (var anime in written)
            db.Entry(anime).State = EntityState.Detached;
    }

    /// <summary>Whether the anime holds what the page's stats read (add-compare-stats design.md
    /// D4): it has had a full-detail fetch, or it holds its genres, which only a read that asked
    /// MyAnimeList for them writes. It decides whether the compare page asks MyAnimeList about the
    /// anime and what a store gives it, and nothing about when a detail page fetches.</summary>
    internal static bool HasDetails(DateTimeOffset lastSyncedAt, List<string>? genres) =>
        lastSyncedAt != default || genres is not null;
}
