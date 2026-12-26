using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>What the read of a user's list came to (compare-with-a-mal-user design.md D3). A
/// closed set, so the caller has to say what each outcome means. Every other failure throws.</summary>
public abstract record MalPublicListResult
{
    private MalPublicListResult() { }

    /// <summary>The whole list, every page of it, in MyAnimeList's order. As MyAnimeList gave it:
    /// a list that changes between two pages can hold an anime twice.</summary>
    public sealed record Listed(IReadOnlyList<MalPublicListEdge> Entries) : MalPublicListResult;

    /// <summary>MyAnimeList has no user of that name (404).</summary>
    public sealed record NoSuchUser : MalPublicListResult;

    /// <summary>The list's owner keeps it private.</summary>
    public sealed record Private : MalPublicListResult;
}

/// <summary>The read of another user's public anime list, for the compare page
/// (compare-with-a-mal-user design.md D3). Kept apart from <see cref="IMalClient"/>, as
/// <see cref="IMalCompareClient"/> is, and registered without request logging
/// (<see cref="MalPublicListClientRegistration"/>), because the address of its requests holds the
/// user's name.</summary>
public interface IMalPublicListClient
{
    /// <summary>The list of <paramref name="userName"/>, which must pass
    /// <see cref="MalUserName.IsValid"/>: whole or not at all, up to 1,000 anime a page, NSFW-rated
    /// ones included. Each entry carries its list status and the anime fields
    /// <see cref="IMalCompareClient"/> asks for. Client-id authenticated, so it needs no
    /// MyAnimeList login. No exception it throws holds the name.</summary>
    Task<MalPublicListResult> GetPublicListAsync(string userName, CancellationToken ct = default);
}
