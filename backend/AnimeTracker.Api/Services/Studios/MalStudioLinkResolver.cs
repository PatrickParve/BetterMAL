using AnimeTracker.Api.Data;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Search;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Studios;

/// <summary>Finds a studio's MyAnimeList id for a studio MyAnimeList link that has been followed
/// (add-studio-pages design.md D11; studio-links "A studio's MyAnimeList link opens the studio on
/// MyAnimeList"). Every answer the app stores from MyAnimeList keeps its studios' ids, so a kept
/// id is returned at once, with no request. Only a studio stored before ids were kept, with no
/// write from MyAnimeList since, makes one request: the studios of one stored anime credited to
/// it, capped so the new tab never waits longer than <see cref="RequestCap"/>.</summary>
public class MalStudioLinkResolver(
    AnimeTrackerDbContext db,
    IMalStudioClient mal,
    IAnimeSearchIndex searchIndex,
    ILogger<MalStudioLinkResolver> logger)
{
    /// <summary>The longest a followed link waits on MyAnimeList, pacing included.</summary>
    public static readonly TimeSpan RequestCap = TimeSpan.FromSeconds(5);

    /// <summary>The studio's MyAnimeList id, or null when there is none to give: no stored anime
    /// credits the name, the anime asked about is no longer credited to it, or MyAnimeList
    /// failed, had no such anime, or did not answer in time. Nothing is kept in any of those
    /// cases, so a later click asks again (about another anime, when the one asked about no
    /// longer credits the name).</summary>
    public async Task<int?> ResolveAsync(string name, CancellationToken ct = default)
    {
        var credited = await db.AnimeMetadata.AsNoTracking()
            .Where(a => a.Studios != null && a.Studios.Contains(name))
            .Select(a => new
            {
                a.Id,
                Studios = a.Studios!,
                a.MalStudioIds,
                // Every write from MyAnimeList, full or from a listing, stamps it.
                a.LastScoreSyncedAt,
                InMyList = a.UserEntry != null,
            })
            .ToListAsync(ct);

        // A kept id, from the most recently stored row that holds one.
        var kept = credited
            .OrderByDescending(a => a.LastScoreSyncedAt)
            .ThenBy(a => a.Id)
            .Select(a => MalStudioIdReader.IdOf(a.Studios, a.MalStudioIds, name))
            .FirstOrDefault(id => id is not null);
        if (kept is { } keptId)
            return keptId;

        // None kept: ask about one anime, mine first, then the most recently stored.
        var asked = credited
            .OrderByDescending(a => a.InMyList)
            .ThenByDescending(a => a.LastScoreSyncedAt)
            .ThenBy(a => a.Id)
            .FirstOrDefault();
        if (asked is null)
            return null;

        MalAnimeNode? node;
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cap.CancelAfter(RequestCap);
        try
        {
            node = await mal.GetAnimeStudiosAsync(asked.Id, cap.Token);
        }
        // The caller going away is theirs to see. Anything else, the cap included, just means
        // no answer: the link goes to MyAnimeList's list of studios and nothing is kept.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "MyAnimeList studios read of anime {AnimeId} failed for studio {Studio}; sending the link to the list of studios.", asked.Id, name);
            return null;
        }

        if (node?.Studios is null)
            return null; // no such anime on MyAnimeList, or an answer without studios: nothing to keep

        // The answer rewrites that anime's studios and their ids as a listing would, and
        // nothing else on the row.
        var row = await db.AnimeMetadata.SingleOrDefaultAsync(a => a.Id == asked.Id, ct);
        if (row is null)
            return null;
        node.ApplyStudiosTo(row);
        await db.SaveChangesAsync(ct);
        searchIndex.Invalidate(); // the search index's studio names come from stored studios

        return MalStudioIdReader.IdOf(row.Studios, row.MalStudioIds, name);
    }
}
