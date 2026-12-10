namespace AnimeTracker.Api.Services.Compare;

/// <summary>The lookup was asked about more distinct anime than it answers at once
/// (add-list-comparison design.md D9). The controller answers it with a 400.</summary>
public class CompareLookupTooLargeException(int maxIds)
    : Exception($"At most {maxIds} anime can be looked up at once.");

/// <summary>MyAnimeList couldn't give an anime the compare page asked for, for a reason other
/// than not having it (design.md D8). Nothing was stored. The message is the reason the page
/// shows; the controller answers it with a 502.</summary>
public class CompareAnimeFetchFailedException(string reason, Exception inner)
    : Exception(reason, inner);
