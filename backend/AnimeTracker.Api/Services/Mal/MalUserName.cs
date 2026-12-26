namespace AnimeTracker.Api.Services.Mal;

/// <summary>Which names MyAnimeList is asked about (compare-with-a-mal-user design.md D5).
/// MyAnimeList publishes no rule, so this one is loose on length (its own names have 2 to 16
/// characters): refusing a real user is worse than one request answered with a 404. The name
/// becomes part of a request's address, and the rule keeps <c>@me</c>, my own signed-in list, and
/// <c>..</c> out of it.</summary>
public static class MalUserName
{
    public const int MaxLength = 64;

    /// <summary>Letters a to z in either case, digits, <c>_</c> and <c>-</c>, at least one and at
    /// most <see cref="MaxLength"/>. Spaces around a name are the caller's to take off.</summary>
    public static bool IsValid(string name) =>
        name.Length is > 0 and <= MaxLength && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
