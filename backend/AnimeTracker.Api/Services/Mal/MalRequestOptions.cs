namespace AnimeTracker.Api.Services.Mal;

public enum MalAuthMode
{
    /// <summary>Public/read endpoints — attach X-MAL-Client-ID only.</summary>
    ClientId,

    /// <summary>User-specific endpoints — attach an OAuth2 bearer token.</summary>
    Bearer,
}

/// <summary>Per-request signals read by <see cref="MalAuthPacingHandler"/>. Set by
/// <see cref="MalClient"/> when building each request.</summary>
public static class MalRequestOptions
{
    /// <summary>Which auth header the request needs.</summary>
    public static readonly HttpRequestOptionsKey<MalAuthMode> AuthModeKey = new("MalAuthMode");

    /// <summary>What a log line calls the request instead of giving its address. Set on a request
    /// whose address holds something that belongs in no log: another user's name
    /// (compare-with-a-mal-user design.md D6).</summary>
    public static readonly HttpRequestOptionsKey<string> LogLabelKey = new("MalLogLabel");
}
