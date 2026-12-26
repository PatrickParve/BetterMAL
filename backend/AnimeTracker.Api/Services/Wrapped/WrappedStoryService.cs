using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Tmdb;

namespace AnimeTracker.Api.Services.Wrapped;

/// <summary>The app's two score-visibility settings, which the browser keeps and sends:
/// whether MyAnimeList's scores are hidden, and whether those of the shows I completed or
/// dropped are shown all the same.</summary>
public sealed record WrappedScoreVisibility(bool Hidden, bool CompletedShown)
{
    /// <summary>Whether a take may be told, MyAnimeList's score with it.</summary>
    public bool Shows(RecapHotTakeDto take) => !Hidden || (CompletedShown && take.MalRevealed);
}

public interface IWrappedStoryService
{
    /// <summary>What the year's Wrapped tells, worked out from my list, the activity log and
    /// the stored pictures and songs as they stand now.</summary>
    Task<WrappedStoryDto> GetStoryAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default);

    /// <summary>Asks TMDB for the sets that story could use and that were never fetched, those
    /// it needs most first and at most <see cref="TmdbArtworkService.WrappedFetchBudget"/>
    /// (design.md D10). Returns how many remain. The story read after it gives their
    /// pictures.</summary>
    Task<int> FetchPicturesAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default);
}

/// <summary>Reads a year's story (redesign-wrapped-data design.md D3, D4) and has its three
/// builders work it out: the facts, then the picks, then the pictures. Stored data alone:
/// no request to MyAnimeList, TMDB or AnimeThemes, and nothing written. Only
/// <see cref="FetchPicturesAsync"/> asks TMDB for anything, so that a story never waits on
/// it.</summary>
public class WrappedStoryService(
    RecapPeriodReader periodReader,
    IActivityLogRepository activityLogRepository,
    ISeasonRepository seasonRepository,
    IAnimeMetadataRepository animeMetadataRepository,
    SeriesRankingLookup seriesRankingLookup,
    ITmdbArtworkService tmdbArtworkService,
    IAnimeThemesReads themesReads,
    IBroadcastLocalTimeConverter localTimeConverter) : IWrappedStoryService
{
    public async Task<WrappedStoryDto> GetStoryAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default) =>
        (await WorkOutAsync(year, scores, ct)).Story;

    public async Task<int> FetchPicturesAsync(int year, WrappedScoreVisibility scores, CancellationToken ct = default)
    {
        var (_, setsToFetch) = await WorkOutAsync(year, scores, ct);
        return await tmdbArtworkService.FetchNeverFetchedAsync(setsToFetch, TmdbArtworkService.WrappedFetchBudget, ct);
    }

    private async Task<(WrappedStoryDto Story, List<TmdbSetKey> SetsToFetch)> WorkOutAsync(
        int year, WrappedScoreVisibility scores, CancellationToken ct)
    {
        var data = await periodReader.ReadAsync(RecapPeriod.Wrapped(year), RecapTimeFilter.Watched, ct);
        var (start, end) = data.Period.DateRange;
        if (data.Included.Count == 0)
        {
            var nothing = new WrappedStoryDto(
                year, start, end, AnimeCount: 0, Anime: [], ByTime: [], Hours: null, Months: null, TopSeries: null,
                WatchingDays: null, BusiestDay: null, Streak: null, Genre: null, Studio: null, Take: null, Seasons: [],
                GenreFavourites: [], Rewatched: null, Movie: null, TopShow: null, TopFive: [], PicturesToFetch: 0);
            return (nothing, []);
        }

        var logStart = await activityLogRepository.GetFirstTimestampAsync(ct);
        var facts = WrappedStoryFacts.Build(data, await seriesRankingLookup.LoadAsync(ct), localTimeConverter, logStart);

        var finishedIds = WrappedStoryFacts.FinishedIn(data).Select(e => e.AnimeId).ToList();
        var rewatchRecords = await activityLogRepository.GetRewatchRecordsAsync(finishedIds, ct);
        var filedSeasons = await seasonRepository.GetSeasonsOfAsync(
            data.RankingSnapshot.RankedEntries.Select(e => e.AnimeId).ToList(), ct);
        var seasons = WrappedStoryPicks.SeasonFavourites(data, filedSeasons);

        // The period's anime, then those only a part names: a season's favourite, and one I
        // finished in the period and am watching again now. Found before the picks are made,
        // because these need to know which anime have a song and all songs are read at once.
        var animeIds = facts.ByTime.Select(t => t.AnimeId).ToList();
        var namedBesides = finishedIds
            .Concat(seasons.Select(s => s.AnimeId))
            .Except(animeIds)
            .ToHashSet();
        animeIds.AddRange(WrappedPeriodFigures
            .InRankOrder(data.WholeList.Where(e => namedBesides.Contains(e.AnimeId)), data.RankingSnapshot)
            .Select(e => e.AnimeId));

        var songs = await ReadSongsAsync(animeIds, ct);
        var picks = WrappedStoryPicks.Build(
            data, facts, seasons, rewatchRecords, logStart, songs.Keys.ToHashSet(), scores, localTimeConverter);

        var pictures = WrappedStoryPictures.Build(
            animeIds, data, picks,
            await tmdbArtworkService.GetStoredPicturesAsync(animeIds, ct),
            await animeMetadataRepository.GetPictureUrlsAsync(WrappedStoryPictures.ShownInOthers(picks), ct));

        var entries = data.WholeList.ToDictionary(e => e.AnimeId);
        var anime = animeIds
            .Select(id => (Entry: entries[id], Pictures: pictures.ByAnime[id]))
            .Select(a => new WrappedStoryAnimeDto(
                a.Entry.AnimeId, a.Entry.Anime.Title, a.Entry.Anime.EnglishTitle, a.Entry.Anime.PictureUrl, a.Entry.MyScore,
                data.RankingSnapshot.RankOf(a.Entry.AnimeId), a.Pictures.IsAnswer, a.Pictures.OtherPictures, a.Pictures.Show,
                a.Pictures.Landscapes, songs.GetValueOrDefault(a.Entry.AnimeId) ?? []))
            .ToList();

        var story = new WrappedStoryDto(
            year, start, end, data.Included.Count, anime, facts.ByTime, facts.Hours, picks.Months, picks.TopSeries,
            facts.WatchingDays, picks.BusiestDay, picks.Streak, picks.Genre, picks.Studio, picks.Take, picks.Seasons,
            picks.GenreFavourites, picks.Rewatched, picks.Movie, picks.TopShow, picks.TopFive, pictures.SetsToFetch.Count);
        return (story, pictures.SetsToFetch);
    }

    // The stored openings and endings that have audio, of every anime at once and in the
    // catalogue's own order: openings before endings, each by number. An anime with none is
    // absent.
    private async Task<Dictionary<int, List<WrappedStorySongDto>>> ReadSongsAsync(List<int> animeIds, CancellationToken ct) =>
        (await themesReads.GetForSeriesAsync(animeIds, ct)).Groups
            .Select(group => (group.AnimeId, Songs: group.Themes
                .Where(theme => theme.AudioUrl is not null)
                .Select(theme => new WrappedStorySongDto(
                    theme.Id, theme.Kind, theme.Label, theme.SongTitle, theme.Artists, theme.AudioUrl!))
                .ToList()))
            .Where(group => group.Songs.Count > 0)
            .ToDictionary(group => group.AnimeId, group => group.Songs);
}
