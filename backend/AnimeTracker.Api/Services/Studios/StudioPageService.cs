using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Watching;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Services.Studios;

/// <summary>A studio page's one read (add-studio-pages design.md D3): every stored anime
/// crediting the name, left-joined to my entries, and my figures for the studio. It reads
/// Postgres and nothing else, writes nothing, and asks neither MyAnimeList nor AniList, so a
/// studio page never waits on either.</summary>
public class StudioPageService(
    AnimeTrackerDbContext db,
    IUserAnimeEntryRepository entryRepository,
    ITopAnimeSelectionRepository topAnimeSelectionRepository)
{
    private const string HentaiRating = "rx";

    /// <summary>The page for <paramref name="name"/>, matched exactly and case-sensitively as
    /// every studio feature matches it. A name no stored anime credits answers an empty list
    /// and figures of nothing.</summary>
    public async Task<StudioPageDto> GetAsync(string name, CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var orderedAnimeIds = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(entries, orderedAnimeIds);

        // The resolver's translation, `@name = ANY("Studios")` on Npgsql. A row stored
        // without its studios (null) is on no studio page.
        var rows = await db.AnimeMetadata.AsNoTracking()
            .Where(a => a.Studios != null && a.Studios.Contains(name))
            .Select(a => new
            {
                a.Id,
                a.Title,
                a.EnglishTitle,
                a.PictureUrl,
                a.MediaType,
                a.AiringStatus,
                a.AiredFrom,
                a.TotalEpisodes,
                a.MalScore,
                a.PopularityRank,
                IsHentai = a.Rating == HentaiRating,
                Studios = a.Studios!,
                Entry = a.UserEntry == null
                    ? null
                    : new
                    {
                        a.UserEntry.Status,
                        a.UserEntry.MyScore,
                        a.UserEntry.EpisodesWatched,
                        a.UserEntry.RewatchCount,
                    },
            })
            .ToListAsync(ct);

        var anime = rows.Select(r => new StudioAnimeDto(
                r.Id,
                r.Title,
                r.EnglishTitle,
                r.PictureUrl,
                r.MediaType,
                r.AiringStatus,
                r.AiredFrom,
                r.TotalEpisodes,
                r.MalScore,
                r.PopularityRank,
                r.IsHentai,
                r.Studios,
                r.Entry is { } entry
                    ? new StudioEntryDto(entry.Status, entry.MyScore, entry.EpisodesWatched, entry.RewatchCount, rankingSnapshot.RankOf(r.Id))
                    : null))
            .ToList();

        return new StudioPageDto(name, anime, BuildMine(name, entries, rankingSnapshot));
    }

    /// <summary>The studio page's Top studios overlay (design.md D12): the profile's Top studios
    /// row for row, from the very list the profile's taste read ships (<see cref="StudioRanking"/>),
    /// my time on each and its place in the Time spent order included. Like the page's read, from
    /// Postgres alone.</summary>
    public async Task<StudioRankingDto> GetRankingAsync(CancellationToken ct = default)
    {
        var entries = await entryRepository.GetAllForListViewAsync(ct);
        var orderedAnimeIds = await topAnimeSelectionRepository.GetOrderedAnimeIdsAsync(ct);
        var rankingSnapshot = AnimeRankingSnapshot.Build(entries, orderedAnimeIds);

        return new StudioRankingDto(StudioRanking.Rows(entries, rankingSnapshot));
    }

    /// <summary>My figures for the studio (design.md D3). The ranks and the weighted score come
    /// from the very builder and counted set the profile's Top studios uses, so the two can't
    /// disagree; the time rank from the order Top studios' Time spent tab shows (D12).</summary>
    internal static StudioMineDto BuildMine(string name, List<UserAnimeEntry> entries, AnimeRankingSnapshot rankingSnapshot)
    {
        var counted = entries.Where(e => e.Status != WatchStatus.PlanToWatch).ToList();
        var studios = StudioRanking.TopStudios(entries, rankingSnapshot);
        var row = studios.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        var timeRanks = StudioRanking.TimeRanks(studios, StudioRanking.SecondsByStudio(entries));

        var scored = counted.Where(e => Credits(e, name) && e.MyScore is not null).ToList();
        var malScored = scored.Where(e => e.Anime.MalScore is not null).ToList();

        return new StudioMineDto(
            WatchedCount: row?.AnimeCount ?? 0,
            ScoredCount: row?.ScoredCount ?? 0,
            MeanScore: scored.Count > 0 ? Math.Round(scored.Average(e => e.MyScore!.Value), 2) : null,
            MalMean: malScored.Count > 0 ? Math.Round(malScored.Average(e => e.Anime.MalScore!.Value), 2) : null,
            MalMeanSettled: malScored.Count > 0 && malScored.All(e => IsSettled(e.Status)),
            CountRank: row?.CountRank,
            ScoreRank: row?.ScoreRank,
            WeightedScore: row?.WeightedScore,
            StudioCount: studios.Count,
            RatedStudioCount: studios.Count(s => s.ScoreRank is not null),
            WatchedSeconds: entries.Where(e => Credits(e, name)).Sum(e => WatchMath.EntrySeconds(e)),
            TimeRank: timeRanks.TryGetValue(name, out var timeRank) ? timeRank : null,
            TimedStudioCount: timeRanks.Count);
    }

    private static bool Credits(UserAnimeEntry entry, string name) =>
        entry.Anime.Studios is { } studios && studios.Contains(name, StringComparer.Ordinal);

    // The statuses whose MyAnimeList score the always-show setting may show while scores are
    // hidden (score-visibility; the client's isScoreRevealableStatus).
    private static bool IsSettled(WatchStatus status) =>
        status is WatchStatus.Completed or WatchStatus.Dropped or WatchStatus.Rewatching;
}
