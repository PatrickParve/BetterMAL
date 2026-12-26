namespace AnimeTracker.Api.Services.Compare;

/// <summary>Why there is no list to compare with (design.md D2).</summary>
public enum CompareMalListRefusal
{
    /// <summary>The name can't be a MyAnimeList user's, so MyAnimeList wasn't asked.</summary>
    NotAName,
    NoSuchUser,
    Private,
    /// <summary>MyAnimeList failed, took too long, or answered with something the app can't use.</summary>
    Unreadable,
}

/// <summary>What reading a user's list came to. A refusal is a result and not an exception,
/// because its sentence holds the user's name and an exception's text can end up in a log
/// (design.md D6).</summary>
public abstract record CompareMalListResult
{
    private CompareMalListResult() { }

    public sealed record Listed(CompareMalListDto List) : CompareMalListResult;

    /// <param name="Error">The sentence the page shows (design.md D12).</param>
    public sealed record Refused(CompareMalListRefusal Why, string Error) : CompareMalListResult;
}
