using AnimeTracker.Api.Services.AnimeThemes;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>Which songs a Wrapped carries (add-year-wrapped design.md D16). Pure: the
/// service reads the themes of <see cref="SourceAnimeIds"/> in one stored-catalogue
/// read and keeps them through <see cref="From"/>. Every anime a slide may draw its
/// music from is a source, including every hot take, since only the client knows which
/// take it may show, every rewatched favourite and each genre slide's <c>Others</c>.
/// Nothing here, nor in the read, asks AnimeThemes for anything; the browser plays each
/// song straight from AnimeThemes' audio host.</summary>
public static class WrappedSongs
{
    /// <summary>The Busiest day slide lists this many of the day's anime, and draws its
    /// songs from them.</summary>
    public const int BusiestDayListedAnime = 3;

    /// <summary>Every anime any slide may draw songs from, each once, in the order the
    /// slides first name them.</summary>
    public static List<int> SourceAnimeIds(WrappedDto wrapped)
    {
        var ids = new List<int>();

        // Opening and Hours watched.
        ids.AddRange(wrapped.OpeningPictures.Select(a => a.AnimeId));
        if (wrapped.TopSeries is { } topSeries)
            ids.AddRange(topSeries.AnimeIds);
        if (wrapped.BusiestDay is { } busiestDay)
            ids.AddRange(busiestDay.Anime.Take(BusiestDayListedAnime).Select(a => a.AnimeId));
        if (wrapped.LongestStreak is { } streak)
            ids.AddRange(streak.Anime.Select(a => a.AnimeId));
        if (wrapped.FavouriteGenre is { } genre)
            ids.AddRange(genre.Posters.Select(p => p.AnimeId));
        if (wrapped.TopStudio is { } studio)
            ids.AddRange(studio.Posters.Select(p => p.AnimeId));
        ids.AddRange(wrapped.HotTakes.Select(t => t.AnimeId));
        if (wrapped.TopShow is { } topShow)
            ids.Add(topShow.AnimeId);
        ids.AddRange(wrapped.SeasonFavourites.Select(s => s.Anime.AnimeId));
        if (wrapped.FavouriteMovie is { } movie)
            ids.Add(movie.AnimeId);
        foreach (var favourite in wrapped.GenreFavourites)
        {
            ids.Add(favourite.Anime.AnimeId);
            ids.AddRange(favourite.Others.Select(a => a.AnimeId));
        }

        ids.AddRange(wrapped.RewatchedFavourites.Select(a => a.AnimeId));
        // Top 5, and the Summary's Top show and Top 5, already named.
        ids.AddRange(wrapped.TopFive.Select(a => a.AnimeId));

        return ids.Distinct().ToList();
    }

    /// <summary>The songs of a themes read: only those with audio, each anime's in the
    /// catalogue's order (openings before endings, each by number), and no group for an
    /// anime left with none. Empty when the catalogue has never finished a refresh.</summary>
    public static List<WrappedSongGroupDto> From(SeriesThemesDto themes)
    {
        if (!themes.Ready)
            return [];

        return themes.Groups
            .Select(group => new WrappedSongGroupDto(
                group.AnimeId,
                group.Themes
                    .Where(theme => theme.AudioUrl is not null)
                    .Select(theme => new WrappedSongDto(
                        group.AnimeId, theme.Id, theme.Kind, theme.Label, theme.SongTitle, theme.Artists, theme.AudioUrl!))
                    .ToList()))
            .Where(group => group.Songs.Count > 0)
            .ToList();
    }
}
