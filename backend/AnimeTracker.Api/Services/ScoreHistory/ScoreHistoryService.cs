using AnimeTracker.Api.Data;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.ScoreHistory;

public class ScoreHistoryService(
    AnimeTrackerDbContext db,
    IBroadcastLocalTimeConverter localTime,
    IEpisodeScheduleService scheduleService) : IScoreHistoryService
{
    public async Task<ScoreHistoryDto> GetAnimeHistoryAsync(int animeId, CancellationToken ct = default)
    {
        var records = await AnimeRecordsAsync(animeId, ct);
        if (records.Count == 0)
            return ScoreHistoryDto.Empty; // nothing recorded, or no such anime

        var stored = await db.AnimeMetadata.AsNoTracking()
            .Where(a => a.Id == animeId)
            .Select(a => new
            {
                a.MediaType,
                a.TotalEpisodes,
                a.AiredTo,
                // A row without this mark isn't a fetch: a relations lookup leaves one too.
                EpisodesFetched = db.AnimeAiringSyncs.Any(s => s.AnimeId == a.Id && s.LastFetchedAt != null),
            })
            .FirstAsync(ct);
        var episodes = await db.EpisodeAirings.AsNoTracking()
            .Where(e => e.AnimeId == animeId)
            .Select(e => new EpisodeRow(e.Episode, e.AirsAtUtc))
            .ToListAsync(ct);

        var points = ScoreHistoryBuilder.BuildPoints(records, localTime.GetLocalDate);
        return new ScoreHistoryDto(
            points,
            ScoreHistoryBuilder.BuildAirings(episodes, records, DateTimeOffset.UtcNow, localTime.GetLocalDate),
            [],
            EpisodesPending: !stored.EpisodesFetched
                && ScoreHistoryBuilder.CouldHoldEpisodes(stored.MediaType, stored.TotalEpisodes, stored.AiredTo, points));
    }

    public async Task<ScoreHistoryDto> GetSeriesHistoryAsync(int seriesId, CancellationToken ct = default)
    {
        if (!await db.Series.AnyAsync(s => s.Id == seriesId, ct))
            throw new SeriesIdNotFoundException(seriesId);

        return await BuildSeriesAsync(seriesId, withMarkers: true, ct);
    }

    public async Task<bool> AnimeHasChangedAsync(int animeId, CancellationToken ct = default) =>
        ScoreHistoryBuilder.HasChanged(
            ScoreHistoryBuilder.BuildPoints(await AnimeRecordsAsync(animeId, ct), localTime.GetLocalDate));

    // Markers only repeat a score the line already holds on that date, so they
    // can never add a different one: leaving them out answers the same question
    // without the aired-episode read they need.
    public async Task<bool> SeriesHasChangedAsync(int seriesId, CancellationToken ct = default) =>
        ScoreHistoryBuilder.HasChanged((await BuildSeriesAsync(seriesId, withMarkers: false, ct)).Points);

    private Task<List<ScoreRecordRow>> AnimeRecordsAsync(int animeId, CancellationToken ct) =>
        db.AnimeScoreRecords.AsNoTracking()
            .Where(r => r.AnimeId == animeId)
            .OrderBy(r => r.DetectedAt)
            .Select(r => new ScoreRecordRow(r.DetectedAt, r.Score))
            .ToListAsync(ct);

    /// <summary>The line over the series' main-line members, every alternative
    /// of every version slot included, as <see cref="SeriesAverages.Mal"/>
    /// counts them: the figure is deliberately unaffected by the version
    /// picker. Read from the current main line each time, never stored.</summary>
    private async Task<ScoreHistoryDto> BuildSeriesAsync(int seriesId, bool withMarkers, CancellationToken ct)
    {
        var members = await db.SeriesMembers.AsNoTracking()
            .Where(m => m.SeriesId == seriesId && m.IsMainLine)
            .OrderBy(m => m.Order)
            .Select(m => new
            {
                m.AnimeId,
                m.Anime.Title,
                m.Anime.EnglishTitle,
                m.Anime.PictureUrl,
                m.Anime.MediaType,
                m.Anime.AiringStatus,
                m.Anime.AiredFrom,
                m.Anime.AiredTo,
            })
            .ToListAsync(ct);
        if (members.Count == 0)
            return ScoreHistoryDto.Empty;

        var animeIds = members.Select(m => m.AnimeId).ToList();
        var records = await db.AnimeScoreRecords.AsNoTracking()
            .Where(r => animeIds.Contains(r.AnimeId))
            .OrderBy(r => r.DetectedAt)
            .Select(r => new { r.AnimeId, r.DetectedAt, r.Score })
            .ToListAsync(ct);
        var recordsByAnime = records.ToLookup(r => r.AnimeId);

        // One batched read for the whole main line (design.md D11), and only
        // when markers are wanted: a marker needs its entry's first episode to
        // be known to have aired.
        var now = DateTimeOffset.UtcNow;
        var airedCounts = withMarkers
            ? await scheduleService.EpisodesAiredAsOfAsync(animeIds, now, ct)
            : [];

        var entries = members
            .Select(m => new ScoreHistoryEntry(
                m.AnimeId,
                m.Title,
                m.EnglishTitle,
                m.PictureUrl,
                m.MediaType,
                m.AiredFrom,
                m.AiredTo,
                HasAired: withMarkers && AiredEpisodeGate.HasConfirmedAiring(m.AiringStatus, airedCounts.TryGetValue(m.AnimeId, out var aired) ? aired : null),
                CurrentlyAiring: m.AiringStatus == "currently_airing",
                ScoreHistoryBuilder.BuildPoints(
                    recordsByAnime[m.AnimeId].Select(r => new ScoreRecordRow(r.DetectedAt, r.Score)), localTime.GetLocalDate)))
            .ToList();

        return ScoreHistoryBuilder.BuildSeries(entries, localTime.GetLocalDate(now));
    }
}
