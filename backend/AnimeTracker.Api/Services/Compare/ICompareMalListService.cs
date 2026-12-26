namespace AnimeTracker.Api.Services.Compare;

/// <summary>The compare page's read of a MyAnimeList user's public list by user name
/// (compare-with-a-mal-user design.md D1). The list passes through on its way to the tab: neither
/// the name nor any entry, status, score or count of it is written anywhere. What stays is the
/// records of the anime on it, which say nothing of whose list they came with.</summary>
public interface ICompareMalListService
{
    /// <summary>The list of <paramref name="userName"/>, spaces around it aside. Whole or refused:
    /// a page of it that fails, or one entry the app can't read, refuses all of it. Gives up after
    /// <see cref="CompareMalListService.ReadLimit"/>. The anime on it that the app has never stored,
    /// or has stored without the details the page's stats read, are stored from the same answer
    /// (<see cref="CompareAnimeStore"/>), and a list whose anime can't be stored is still
    /// answered.</summary>
    Task<CompareMalListResult> ReadAsync(string userName, CancellationToken ct = default);
}
