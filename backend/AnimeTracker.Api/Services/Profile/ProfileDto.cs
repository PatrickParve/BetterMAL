using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Series;

namespace AnimeTracker.Api.Services.Profile;

public record AnimeStatsDto(
    double Days,
    int Watching,
    int Completed,
    int OnHold,
    int Dropped,
    int PlanToWatch,
    int TotalEntries,
    int Rewatched,
    int RewatchedEpisodes,
    int Episodes,
    int Movies,
    int Rewatching);

public record ActivityFeedItemDto(
    long Id,
    DateTimeOffset Timestamp,
    int AnimeId,
    string AnimeTitle,
    string? AnimeEnglishTitle,
    string? PictureUrl,
    ActivityChangeType ChangeType,
    string? ChangeDetail,
    string Summary);

/// <summary>One row of the full edit history: <see cref="ActivityFeedItemDto"/>'s fields
/// plus <see cref="LogIds"/>, the <see cref="ActivityLog.EventId"/> of every log record
/// the row stands for (delete-edit-history-logs design D3). "Episodes 1-12" stands for
/// twelve, "Completed — Score 8" for two, any other row for one. The overlay deletes a row
/// by these, so a deletion removes exactly what the row showed, even when the log has
/// grown since. Latest updates keeps <see cref="ActivityFeedItemDto"/>: nothing is deleted
/// from there.</summary>
public record ActivityHistoryItemDto(
    long Id,
    DateTimeOffset Timestamp,
    int AnimeId,
    string AnimeTitle,
    string? AnimeEnglishTitle,
    string? PictureUrl,
    ActivityChangeType ChangeType,
    string? ChangeDetail,
    string Summary,
    List<Guid> LogIds);

/// <summary>What a deletion answers (design D4): the history and Latest updates as they
/// now stand, so the page can apply the answer without reading again.</summary>
public record ActivityDeletionResultDto(
    List<ActivityHistoryItemDto> History,
    List<ActivityFeedItemDto> RecentActivity);

public record TopAnimeEntryDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int MyScore,
    int MyRank);

/// <summary>One score tier of the ordered preference list. Members is this
/// tier's hand-orderable anime only, in ranking order (explicitly ordered
/// members first, then alphabetical) — short-form and dropped members are
/// never listed, since the anime-ranking capability places them by band and
/// title alone (design.md D8). IncludedCount is how many of the listed
/// members made it into the resolved top list; once the tier's cut falls
/// among its unlisted (short-form/dropped) members, IncludedCount equals
/// Members.Count, signalling that every listed row is included and no cut
/// line should be drawn.</summary>
public record TopAnimeTierDto(int Score, List<TopAnimeEntryDto> Members, int IncludedCount);

/// <summary>Items is the resolved "My top anime" list (score-10s plus the
/// filled remainder) for MediaType's scope. Tiers carries only the tiers that
/// contribute to Items, each in full (including members below the cut line),
/// and backs the tier order editor overlay.</summary>
public record TopAnimeSectionDto(
    List<TopAnimeEntryDto> Items,
    List<TopAnimeTierDto> Tiers,
    string MediaType);

public record RewatchedEntryDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int RewatchCount,
    int? MyScore);

/// <summary>Every rewatched entry (RewatchCount > 0) for MediaType's scope,
/// ordered by rewatch count descending with no tiers and no cap.</summary>
public record RewatchedSectionDto(List<RewatchedEntryDto> Items, string MediaType);

/// <summary>One franchise ranked by Top series: display fields from its root
/// anime, its total member count, and its two main-series averages —
/// identical in shape and computation to the series page's own
/// <c>MAL · main series</c>/<c>Mine · main series</c> chips (design.md
/// decision 1), so the two surfaces can never disagree. <c>MalRevealed</c> is
/// the server-computed "may this be shown under 'always show completed
/// scores'" boolean (design.md decision 5) — the client passes it straight
/// into ScoreValue's <c>completed</c> prop. <c>MainLineAiredCount</c> is the
/// main-line member count excluding entries that are announced but haven't
/// started airing — a main-line sequel with zero episodes out doesn't make
/// the franchise multi-entry yet, so the client's multi-entry filter reads
/// this instead of <c>MalMain.TotalCount</c>/<c>MineMain.TotalCount</c>.
/// <c>MainLineAiredEpisodes</c> and <c>MainLineAverageRank</c>
/// (tier-season-refresh-and-top-series-order design.md D1) are the two
/// figures the my-score ranking's tie-break chain reads: the former over the
/// main line's default combination of version alternatives, the latter — the
/// mean ranking position over main-line entries that hold a rank, null when
/// none does — over the whole, unfiltered main line, matching
/// <c>MineMain</c>'s own scope.</summary>
// SeriesId is the root entry's MAL id (key-series-by-root-anime-id
// design.md D1/D7), so a link built from it reaches the root anime.
public record TopSeriesItemDto(
    int SeriesId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int EntryCount,
    int MainLineAiredCount,
    SeriesAverageDto MalMain,
    SeriesAverageDto MineMain,
    bool MalRevealed,
    int MainLineAiredEpisodes,
    double? MainLineAverageRank);

/// <summary>Every series with at least one member in my list (design.md
/// decision 2), ordered by the full my-score chain (tier-season-refresh-and-
/// top-series-order design.md D4): my main-series average descending, then
/// average ranking position ascending (nulls last), then main-line episodes
/// aired descending, then raw title case-insensitively — a sensible default
/// for a client that does nothing with the ranking-basis control. The client
/// re-sorts this same array locally when the basis is switched, using the
/// identical chain for the my-score basis (design.md decision 4/D5).</summary>
public record TopSeriesSectionDto(List<TopSeriesItemDto> Items);

/// <summary>One franchise ranked by "Most rewatched"'s Series scope: display
/// fields from its root anime and its total rewatch time in seconds, summed
/// across every member — main line and extras alike (design.md D9) — the
/// same arithmetic <c>WatchMath</c> uses for the profile's own rewatch
/// stats, so the two can never disagree about what a rewatch is worth.</summary>
// SeriesId is the root entry's MAL id (key-series-by-root-anime-id
// design.md D1/D7), so a link built from it reaches the root anime.
public record RewatchedSeriesItemDto(
    int SeriesId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    long RewatchSeconds);

/// <summary>Every series with above-zero total rewatch time (design.md D9),
/// ordered by that total descending then title case-insensitively, with no
/// cap — mirrors <see cref="RewatchedSectionDto"/>'s shape for the
/// media-type scopes.</summary>
public record RewatchedSeriesSectionDto(List<RewatchedSeriesItemDto> Items);

/// <summary>One franchise ranked by "Most time spent": display fields from
/// its root anime and its total watch time in seconds — first viewings plus
/// rewatches, summed across every member, main line and extras alike
/// (design.md D7) — the same per-entry arithmetic the profile's own
/// <c>Days</c> stat uses, so the two can never disagree.</summary>
// SeriesId is the root entry's MAL id (key-series-by-root-anime-id
// design.md D1/D7), so a link built from it reaches the root anime.
public record TimeSpentSeriesItemDto(
    int SeriesId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    long WatchedSeconds);

/// <summary>Every franchise with at least one main-line member watched
/// (time-spent-sort-and-main-line-gate design.md D1/D2), ordered by total
/// watch time descending then title case-insensitively, with no cap —
/// mirrors <see cref="RewatchedSeriesSectionDto"/>'s shape.</summary>
public record TimeSpentSeriesSectionDto(List<TimeSpentSeriesItemDto> Items);

/// <summary>One entry the progress bar can't resolve a total for — neither a
/// published episode count nor a known non-zero aired count, despite the
/// anime having actually started airing — identifying enough to let the
/// unresolved-entries overlay open its detail page.</summary>
public record UnresolvedEpisodeEntryDto(int AnimeId, string Title, string? EnglishTitle, string? PictureUrl, int EpisodesWatched);

/// <summary>All-list episode progress (profile-stats "All-list episode
/// progress"). <c>TotalEntries</c> is my whole list, dropped entries
/// included, kept only to contextualise <c>UnresolvedEntries</c> (design.md
/// decision 9) — the figure itself excludes dropped entries outright. Every
/// other entry's total resolves, in order, to its anime's published
/// <c>TotalEpisodes</c>, then its stored aired-so-far count when that's known
/// and non-zero. An entry with neither, whose anime hasn't started airing at
/// all, has nothing to progress against yet and is excluded outright, same as
/// a dropped entry. Anything else reaching that point is genuinely
/// <b>unresolved</b>: counted in <c>UnresolvedEntries</c>, listed in full in
/// <c>UnresolvedAnime</c> (alphabetical by title), and excluded from
/// <c>EpisodesWatched</c>/<c>EpisodesTotal</c> alike, so the gap stays visible
/// rather than silent.</summary>
public record EpisodeProgressDto(
    int EpisodesWatched, int EpisodesTotal, int UnresolvedEntries, int TotalEntries,
    List<UnresolvedEpisodeEntryDto> UnresolvedAnime);

/// <summary>Per box, the media-type scopes holding at least one entry that box
/// would list, in tab order (add-time-spent-and-trim-empty-scopes design.md
/// D1). <c>all</c> and <c>series</c> are deliberately absent from both lists:
/// the client offers those two unconditionally rather than reading them here
/// (design.md D3).</summary>
public record ScopeOptionsDto(List<string> TopAnime, List<string> Rewatched);

public record ScoreDistributionBucketDto(int Score, int Count);

/// <summary>One scored anime on the profile's all-time score board, carrying
/// only what the board draws and orders its slots by (add-profile-score-board
/// design.md D2). <c>MyRank</c> is the anime's place in my whole-list
/// ranking, the same rank a recap row carries, and is null for an anime the
/// ranking leaves out, such as a scored Plan to watch or not-yet-aired
/// entry.</summary>
public record ScoreBoardItemDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int MyScore,
    int? MyRank);

/// <summary><c>Items</c> are the anime behind the buckets' counts: every
/// entry with a score, whatever its status, built from the same list the
/// buckets are counted from, so a score board slot and its distribution row
/// can never disagree (add-profile-score-board design.md D1). They are sent
/// in anime-id order; the client orders each slot.</summary>
public record ScoreDistributionDto(
    List<ScoreDistributionBucketDto> Buckets,
    double? MeanScore,
    List<ScoreBoardItemDto> Items);

/// <summary><c>IsCompleted</c> is the server-computed "may this MAL score be
/// shown under 'always show completed scores'" flag — true for Completed
/// and Dropped entries alike (score-visibility), despite the field's name,
/// which is kept as-is since it's the wire contract for ScoreValue's
/// <c>completed</c> prop.</summary>
public record OpinionDivergenceItemDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int MyScore,
    double MalScore,
    bool IsCompleted);

/// <summary>Rewatched is the "Most rewatched" section for the "all" scope —
/// ordered by rewatch count, with no tiers — for the page's initial render.
/// FavouriteSeasons/FavouriteYears rank my whole list on the same Bayesian
/// basis as a recap's season/year rankings (profile-stats "Favourite seasons
/// and years", design.md decision 6) — sent in full, not truncated to five,
/// since the "See all" overlay needs the tail. ScopeOptions is which
/// media-type scopes TopAnime's and Rewatched's own filters should offer,
/// computed once here from the same data (add-time-spent-and-trim-empty-scopes
/// design.md D1).</summary>
public record ProfileDto(
    AnimeStatsDto Stats,
    EpisodeProgressDto EpisodeProgress,
    ScopeOptionsDto ScopeOptions,
    List<ActivityFeedItemDto> RecentActivity,
    TopAnimeSectionDto TopAnime,
    RewatchedSectionDto Rewatched,
    ScoreDistributionDto ScoreDistribution,
    List<OpinionDivergenceItemDto> TheyLikedItIDidnt,
    List<OpinionDivergenceItemDto> ILikedItTheyDidnt,
    List<RecapSeasonRankingDto> FavouriteSeasons,
    List<RecapYearRankingDto> FavouriteYears);
