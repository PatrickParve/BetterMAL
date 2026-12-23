using AnimeTracker.Api.Services.Artwork;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Tmdb;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>The pictures one anime of a year's story can be shown in beside its own.</summary>
public sealed record WrappedStoryAnimePictures(
    bool IsAnswer, List<string> OtherPictures, string? Show, List<WrappedStoryLandscapeDto> Landscapes);

/// <summary>The pictures of a year's story (redesign-wrapped-data design.md D4): which of its
/// anime are answers, and for each its other pictures (D8), its landscapes (D9) and the show
/// they come from. <c>SetsToFetch</c> are the TMDB sets it could use that were never fetched,
/// the ones it needs most first (D10). Pure, and picked by what TMDB and MyAnimeList say about
/// their pictures alone, so every list and every year goes by the same rules.</summary>
public sealed record WrappedStoryPictures(
    Dictionary<int, WrappedStoryAnimePictures> ByAnime, List<TmdbSetKey> SetsToFetch)
{
    public const int MaxOtherPictures = 12;
    public const int MaxLandscapes = 12;

    /// <param name="animeIds">Every anime of the story, in its order.</param>
    /// <param name="data">The period, for the pictures of my whole list.</param>
    /// <param name="picks">What the story tells.</param>
    /// <param name="tmdbPictures">What is stored of TMDB's pictures of the story's anime, one
    /// with no TMDB id absent.</param>
    /// <param name="malPictures">MyAnimeList's pictures of those <see cref="ShownInOthers"/>
    /// names, one with none stored absent.</param>
    public static WrappedStoryPictures Build(
        IReadOnlyList<int> animeIds, RecapPeriodData data, WrappedStoryPicks picks,
        IReadOnlyDictionary<int, StoredTmdbPictures> tmdbPictures, IReadOnlyDictionary<int, List<string>> malPictures)
    {
        // Of my whole list and not only of the story: a picture stands for the anime whose own
        // it is, wherever in the app that is seen.
        var ownPictures = data.WholeList
            .Select(e => e.Anime.PictureUrl)
            .OfType<string>()
            .Select(PictureIdentity.KeyFor)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsNoOnesOwn(string url) => !ownPictures.Contains(PictureIdentity.KeyFor(url));

        var answers = Answers(picks);
        var shownInOthers = ShownInOthers(picks);

        List<string> OtherPictures(int animeId)
        {
            List<string> Others(IEnumerable<string>? urls) => (urls ?? []).Where(IsNoOnesOwn).Take(MaxOtherPictures).ToList();

            var posters = Others(tmdbPictures.GetValueOrDefault(animeId)?.Posters.Select(poster => poster.Url));
            return posters.Count > 0 ? posters : Others(malPictures.GetValueOrDefault(animeId));
        }

        List<WrappedStoryLandscapeDto> Landscapes(int animeId) =>
            (tmdbPictures.GetValueOrDefault(animeId)?.Backdrops ?? [])
                .Where(backdrop => IsNoOnesOwn(backdrop.Url))
                .Take(MaxLandscapes)
                .Select(backdrop => new WrappedStoryLandscapeDto(backdrop.Url, backdrop.Width))
                .ToList();

        // A season has posters alone, so it is worth fetching only for an anime that is shown
        // in other pictures.
        IEnumerable<TmdbSetKey> NeverFetched(int animeId) =>
            (tmdbPictures.GetValueOrDefault(animeId)?.NeverFetched ?? [])
                .Where(key => key.Scope != TmdbScope.Season || shownInOthers.Contains(animeId));

        int[] neededMost = [.. IdsOf(picks.TopShow?.AnimeId, picks.Take?.AnimeId), .. picks.Seasons.Select(s => s.AnimeId)];
        return new WrappedStoryPictures(
            animeIds.ToDictionary(id => id, id => new WrappedStoryAnimePictures(
                answers.Contains(id),
                shownInOthers.Contains(id) ? OtherPictures(id) : [],
                tmdbPictures.GetValueOrDefault(id)?.Show,
                Landscapes(id))),
            neededMost.Concat(animeIds.Where(answers.Contains)).Concat(animeIds).SelectMany(NeverFetched).Distinct().ToList());
    }

    /// <summary>The anime other pictures are given of: the answers, and the longest streak's
    /// anime.</summary>
    public static HashSet<int> ShownInOthers(WrappedStoryPicks picks) => [.. Answers(picks), .. picks.Streak?.AnimeIds ?? []];

    // Every anime that answers a part of the story. Those of its months, its genre and its
    // streak answer none, nor do the first and the last I finished.
    private static HashSet<int> Answers(WrappedStoryPicks picks) =>
    [
        .. picks.TopSeries?.AnimeIds ?? [],
        .. picks.BusiestDay?.Anime.Select(a => a.AnimeId) ?? [],
        .. picks.Studio?.AnimeIds ?? [],
        .. picks.Seasons.Select(s => s.AnimeId),
        .. picks.GenreFavourites.Select(g => g.AnimeId),
        .. picks.Rewatched?.Anime.Select(a => a.AnimeId) ?? [],
        .. IdsOf(picks.Take?.AnimeId, picks.Movie?.AnimeId, picks.TopShow?.AnimeId),
        .. picks.TopFive,
    ];

    private static IEnumerable<int> IdsOf(params int?[] animeIds) => animeIds.OfType<int>();
}
