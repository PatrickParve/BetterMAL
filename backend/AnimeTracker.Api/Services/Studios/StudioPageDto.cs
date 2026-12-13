using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;

namespace AnimeTracker.Api.Services.Studios;

/// <summary>What a studio page draws (add-studio-pages design.md D3): every stored anime
/// crediting the name, mine marked, and my figures for the studio. Read from Postgres alone;
/// the page derives its sections from <see cref="Anime"/> itself (design.md D4), after its own
/// Hide NSFW filter.</summary>
public record StudioPageDto(string Name, List<StudioAnimeDto> Anime, StudioMineDto Mine);

/// <summary>One stored anime whose MyAnimeList credits name the studio, in no particular order
/// (the page sorts). <see cref="Studios"/> is every studio it credits, for Works often with.
/// <see cref="IsHentai"/> is true only for a stored Rx rating. <see cref="Entry"/> is null for an
/// anime outside my list.</summary>
public record StudioAnimeDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    string? AiringStatus,
    DateOnly? AiredFrom,
    int? TotalEpisodes,
    double? MalScore,
    int? PopularityRank,
    bool IsHentai,
    List<string> Studios,
    StudioEntryDto? Entry);

/// <summary>My entry for the anime. <see cref="MyRank"/> is its place in my ranking
/// (anime-ranking), for the My score sort's ties; null when the ranking doesn't hold it.</summary>
public record StudioEntryDto(WatchStatus Status, int? MyScore, int EpisodesWatched, int RewatchCount, int? MyRank);

/// <summary>My figures for the studio, over the profile's counted set (every entry but Plan to
/// watch), so they are its row in the profile's Top studios:
/// <list type="bullet">
/// <item><see cref="WatchedCount"/> and <see cref="ScoredCount"/>: the counted entries crediting
/// it, and those I scored.</item>
/// <item><see cref="MeanScore"/>: the plain mean of those scores, to two decimals; null with none
/// scored. <see cref="MalMean"/>: MyAnimeList's mean over the same scored anime that have a
/// score; <see cref="MalMeanSettled"/> is whether every one of those is Completed, Dropped or
/// Rewatching, for the always-show rule.</item>
/// <item><see cref="CountRank"/> and <see cref="ScoreRank"/>: its places in the Most watched and
/// Highest rated orders, out of <see cref="StudioCount"/> and <see cref="RatedStudioCount"/>
/// studios; null when it has no counted anime (and no score rank when none is scored).
/// <see cref="WeightedScore"/>: the score its Highest rated place is ranked on, its Top studios
/// row's (my mean weighted by how many I scored, to two decimals); null with none scored.</item>
/// <item><see cref="WatchedSeconds"/>: every entry crediting it, whatever its status, valued as
/// the profile's Days values an entry. <see cref="TimeRank"/>: its place in the Time spent order
/// (design.md D12), out of <see cref="TimedStudioCount"/> studios; null when it has no counted
/// anime or no time.</item>
/// </list></summary>
public record StudioMineDto(
    int WatchedCount,
    int ScoredCount,
    double? MeanScore,
    double? MalMean,
    bool MalMeanSettled,
    int? CountRank,
    int? ScoreRank,
    double? WeightedScore,
    int StudioCount,
    int RatedStudioCount,
    long WatchedSeconds,
    int? TimeRank,
    int TimedStudioCount);

/// <summary>The studio page's Top studios overlay (add-studio-pages design.md D12): every studio
/// of the profile's Top studios, in its Most watched order, so the overlay lists what the
/// profile's lists. Read only when the overlay is about to open.</summary>
public record StudioRankingDto(List<StudioRankingRowDto> Studios);

/// <summary>One studio of Top studios, on the profile (its taste read's <c>Studios</c>) and in a
/// studio page's overlay alike, both built by <see cref="StudioRanking.Rows"/>: the
/// <c>TasteStatsBuilder</c> figures (<see cref="AnimeCount"/>, <see cref="ScoredCount"/>,
/// <see cref="WeightedScore"/>, <see cref="CountRank"/>, <see cref="ScoreRank"/>,
/// <see cref="Posters"/>), plus the time I spent on its anime, as its studio page's Time spent
/// counts it, and its place in the Time spent order (null with no time).</summary>
public record StudioRankingRowDto(
    string Name,
    int AnimeCount,
    int ScoredCount,
    double? WeightedScore,
    int CountRank,
    int? ScoreRank,
    long WatchedSeconds,
    int? TimeRank,
    List<RecapRankingPosterDto> Posters);
