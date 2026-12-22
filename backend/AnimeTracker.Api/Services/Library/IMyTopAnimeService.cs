namespace AnimeTracker.Api.Services.Library;

/// <summary>The Top anime page's My list (spec <c>library-views</c>, "The My list is
/// my own ranking"): my one ranking in the shape the page draws every list in. Kept
/// apart from <see cref="ITopAnimeService"/>, whose lists are MyAnimeList's.</summary>
public interface IMyTopAnimeService
{
    /// <summary>Every anime in my ranking, best first, each with the rank it has
    /// everywhere else in the app. Stored data only: nothing is asked of
    /// MyAnimeList and nothing is written.</summary>
    Task<List<TopAnimeItemDto>> GetAsync(CancellationToken ct = default);
}
