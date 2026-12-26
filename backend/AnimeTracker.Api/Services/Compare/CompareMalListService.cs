using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Metadata;

namespace AnimeTracker.Api.Services.Compare;

public class CompareMalListService(
    IMalPublicListClient malClient,
    CompareAnimeStore store,
    ILogger<CompareMalListService> logger,
    TimeSpan? readLimit = null) : ICompareMalListService
{
    /// <summary>How long MyAnimeList gets for the whole list: the wait for its turn, throttle
    /// backoff and every page (design.md D8). Under the 60 seconds after which nginx would answer
    /// in the app's place.</summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(50);

    private readonly TimeSpan _readLimit = readLimit ?? ReadLimit;

    // Nothing here may log the name, or anything of the list (design.md D6).
    public async Task<CompareMalListResult> ReadAsync(string userName, CancellationToken ct = default)
    {
        var name = userName.Trim();
        if (!MalUserName.IsValid(name))
            return Refused(CompareMalListRefusal.NotAName, $"\"{Shortened(name)}\" isn't a MyAnimeList user name.");

        MalPublicListResult answer;
        try
        {
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limited.CancelAfter(_readLimit);
            answer = await malClient.GetPublicListAsync(name, limited.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Compare: reading a user's list from MyAnimeList failed.");
            return MalCallFailure.Classify(ex) == MalCallFailureKind.Outage
                ? Refused(CompareMalListRefusal.Unreadable, "MyAnimeList couldn't be reached. Try again in a moment.")
                : CouldNotBeRead(name);
        }

        switch (answer)
        {
            case MalPublicListResult.NoSuchUser:
                return Refused(CompareMalListRefusal.NoSuchUser, $"MyAnimeList has no user called {name}.");
            case MalPublicListResult.Private:
                return Refused(CompareMalListRefusal.Private,
                    $"{name}'s list is private. If they send you a list file, you can compare that instead.");
        }

        var listed = ((MalPublicListResult.Listed)answer).Entries;
        if (ToEntries(listed) is not { } entries)
        {
            logger.LogWarning("Compare: a user's list from MyAnimeList holds an entry the app can't read.");
            return CouldNotBeRead(name);
        }

        await StoreAnimeAsync(listed, ct);
        return new CompareMalListResult.Listed(new CompareMalListDto(entries));
    }

    /// <summary>The list in the app's own terms, each anime once, or null when an entry holds
    /// something the app doesn't know. The page's file reader refuses a file for the same
    /// things, since a comparison missing some anime would mislead.</summary>
    private static List<CompareMalListEntryDto>? ToEntries(IReadOnlyList<MalPublicListEdge> listed)
    {
        var entries = new List<CompareMalListEntryDto>(listed.Count);
        var seen = new HashSet<int>();
        foreach (var edge in listed)
        {
            if (edge is not { Node: { Id: > 0, Title: not null } anime, ListStatus: { Status: not null, Score: >= 0 and <= 10 } theirs }
                || !theirs.Status.TryToWatchStatus(out var status))
                return null;

            // A list that changes between two pages can give an anime twice.
            if (!seen.Add(anime.Id))
                continue;

            var english = anime.AlternativeTitles?.En;
            entries.Add(new CompareMalListEntryDto(
                anime.Id,
                anime.Title,
                string.IsNullOrWhiteSpace(english) ? null : english,
                theirs.IsRewatching == true ? WatchStatus.Rewatching : status,
                theirs.Score == 0 ? null : theirs.Score,
                Math.Max(theirs.NumEpisodesWatched ?? 0, 0),
                Math.Max(theirs.NumTimesRewatched ?? 0, 0)));
        }

        return entries;
    }

    /// <summary>Keeps the anime that came with the list, which is answered whether or not that
    /// works: the page then fetches what is missing one anime at a time, as it does for a
    /// file.</summary>
    private async Task StoreAnimeAsync(IReadOnlyList<MalPublicListEdge> listed, CancellationToken ct)
    {
        try
        {
            await store.StoreAsync(listed.Select(edge => edge.Node!).ToList(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Compare: storing the anime that came with a user's list failed.");
        }
    }

    private static CompareMalListResult.Refused CouldNotBeRead(string name) =>
        Refused(CompareMalListRefusal.Unreadable, $"{name}'s list couldn't be read.");

    private static CompareMalListResult.Refused Refused(CompareMalListRefusal why, string error) => new(why, error);

    // Something long pasted by mistake is quoted by its start.
    private static string Shortened(string name) =>
        name.Length <= MalUserName.MaxLength ? name : name[..MalUserName.MaxLength] + "…";
}
