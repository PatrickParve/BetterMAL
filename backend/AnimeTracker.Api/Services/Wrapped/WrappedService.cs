using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;

namespace AnimeTracker.Api.Services.Wrapped;

public interface IWrappedService
{
    /// <summary>The year's Wrapped, worked out from my list and the activity log as they
    /// stand now.</summary>
    Task<WrappedDto> GetWrappedAsync(int year, CancellationToken ct = default);
}

/// <summary>Reads a year's Wrapped (add-year-wrapped design.md D2, D16): its period through
/// the reader the recap shares, under What I watched; my stored series; and the stored
/// songs of every anime a slide may draw its music from, in one catalogue read. Stored
/// data alone: no MyAnimeList, AniList or AnimeThemes request, nothing written, and no
/// series build queued (the profile already backfills them).</summary>
public class WrappedService(
    RecapPeriodReader periodReader,
    SeriesRankingLookup seriesRankingLookup,
    IAnimeThemesReads themesReads,
    IBroadcastLocalTimeConverter localTimeConverter) : IWrappedService
{
    public async Task<WrappedDto> GetWrappedAsync(int year, CancellationToken ct = default)
    {
        var data = await periodReader.ReadAsync(RecapPeriod.Wrapped(year), RecapTimeFilter.Watched, ct);
        var seriesIndex = data.Included.Count > 0 ? await seriesRankingLookup.LoadAsync(ct) : SeriesRankingIndex.Empty;
        var wrapped = WrappedBuilder.Build(data, seriesIndex, localTimeConverter);

        var sourceAnimeIds = WrappedSongs.SourceAnimeIds(wrapped);
        if (sourceAnimeIds.Count == 0)
            return wrapped;

        var themes = await themesReads.GetForSeriesAsync(sourceAnimeIds, ct);
        return wrapped with { Songs = WrappedSongs.From(themes) };
    }
}
