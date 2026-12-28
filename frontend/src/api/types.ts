export type WatchStatus = 'Watching' | 'OnHold' | 'PlanToWatch' | 'Completed' | 'Dropped' | 'Rewatching'

// The MyAnimeList connection's three states (report-jobs-and-lost-mal-connection
// design.md D14): Lost means MyAnimeList itself refused this app's login,
// distinct from an outage. App.tsx shows the first-run connect screen only
// for NotConnected — a lost connection keeps the app open.
export type MalConnectionState = 'Connected' | 'Lost' | 'NotConnected'

export type MalAuthStatus = {
  state: MalConnectionState
  lostAt: string | null
}

export type HealthStatus = {
  status: string
}

// GET api/setup/status (first-run-setup design.md D17), mirroring backend
// Services/Setup/SetupStatusDto.cs: what the setup screen and Settings' Library
// data entry both read. Enums arrive as strings.
export type SetupStepPhase = 'Waiting' | 'Running' | 'Paused' | 'Done'

export type SetupWaitingRetryDto = {
  count: number
  nextAt: string
}

// total is null while the step doesn't know it yet (the list read, before
// MyAnimeList has said how long the list is). etaSeconds is null until the step
// has made enough progress to estimate from, and while it is paused or throttled.
export type SetupStepDto = {
  phase: SetupStepPhase
  done: number
  total: number | null
  etaSeconds: number | null
  waitingRetry: SetupWaitingRetryDto | null
}

export type SetupStepsDto = {
  list: SetupStepDto
  details: SetupStepDto
  series: SetupStepDto
  airing: SetupStepDto
}

export type SetupServiceDto = {
  name: 'MyAnimeList' | 'AniList'
  down: boolean
  nextTryAt: string | null
  throttledUntil: string | null
}

export type SetupSkipReason = 'NotOnMal' | 'UnrecognizedStatus'

export type SetupSkippedDto = {
  animeId: number
  title: string
  reason: SetupSkipReason
  malStatus: string | null
}

// The app's time zone and today in it (add-time-zone-setting-and-fix-dates design.md D6),
// mirroring backend Services/Scheduling/AppTimeDto.cs: carried by both status reads, and the
// answer of both time zone saves. zones is in the order they apply, the current one last and the
// first from null. While saved is false it holds the one the app works by until a zone is saved.
export type AppTimeDto = {
  saved: boolean
  zones: AppTimeZoneDto[]
  today: string
}

export type AppTimeZoneDto = {
  zone: string
  from: string | null
}

export type SetupStatusDto = {
  finished: boolean
  // The .env names (MAL_CLIENT_ID, MAL_CLIENT_SECRET) with no value.
  missingCredentials: string[]
  connection: MalAuthStatus
  waitingForReconnect: boolean
  steps: SetupStepsDto
  // The airing priority set (airing now, this and next season, last season):
  // Home opens once it is done, and the rest of the step carries on after.
  airingPriority: { done: number; total: number }
  airingDraining: boolean
  services: SetupServiceDto[]
  skipped: SetupSkippedDto[]
  time: AppTimeDto
}

// The failure the OAuth callback carries back in ?connectError= (backend
// MalAuthController.ReturnToApp): a short code, never MyAnimeList's own text.
export type ConnectError = 'denied' | 'expired' | 'failed'

export type UserAnimeEntryDto = {
  animeId: number
  status: WatchStatus
  episodesWatched: number
  myScore: number | null
  startedAt: string | null
  completedAt: string | null
  rewatchCount: number
  pendingSync: boolean
  lastSyncedAt: string | null
}

export type UserAnimeEntryEditRequest = {
  status?: WatchStatus
  episodesWatched?: number
  myScore?: number | null
  rewatchCount?: number
  // Nullable-of-optional: omit entirely to leave the date untouched, or send
  // `null` to explicitly clear it — `undefined` already means "not being
  // edited" for every other field here, so it can't also mean "clear".
  startedAt?: string | null
  completedAt?: string | null
  // The answer to "Did you finish this rewatch?", with the edit that was asked about
  // (api/client.ts RewatchFinishedQuestion), and when it was asked
  // (fix-log-records-rewatches-and-undo design D10).
  rewatchFinished?: boolean
  askedAt?: string
  // Sent by the completion score prompt alone: the score is logged even when
  // the anime already has it, so the log shows that I pressed Save
  // (fix-log-records-rewatches-and-undo design D13).
  scoresCompletion?: boolean
  // Sent by "Add to watching" alone, instead of a status: the server picks the
  // anime up at the count it has, as Rewatching or Watching, whichever it is
  // (fix-log-records-rewatches-and-undo design D8).
  picksUpWatching?: boolean
}

// The 409 of PATCH /api/anime/{id}/entry, for an edit that takes a rewatch to its last
// episode in a rush. Nothing of it is saved. askedAt goes back with the answer, so
// that a No takes back what led there however long I took to answer.
export type RewatchFinishedQuestionDto = {
  error: string
  question: 'rewatchFinished'
  rewatchCount: number
  askedAt: string
}

// What raising an entry's count would make it: the answer of
// GET /api/anime/{id}/entry/resume, asked where only the log knows whether it is
// a rewatch (utils/anime.ts onlyLogKnowsRewatch).
export type EntryResumeDto = {
  status: 'Watching' | 'Rewatching'
}

// The dropdown's "series" row (design.md decision 5) — id is the root
// entry's MAL id and so is itself the navigation target (key-series-by-root-
// anime-id design.md D1/D7), entryCount covers every member. Backend
// AnimeSearchResultDto carries one shared `id` field for both kinds (see
// its own doc comment), so this is `id`, not `seriesId`, unlike the separate
// SeriesSearchResultDto below.
export type SeriesSearchResult = {
  kind: 'series'
  id: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  entryCount: number
}

// The dropdown's "studio" row (add-studio-pages design.md D9), sent only to a
// search that asks for studios: a stored studio whose name matches, with how many
// stored anime credit it. `name` is the studio's name exactly as MyAnimeList
// credits it, the studio page's key. At most one, and it comes first.
export type StudioSearchResult = {
  kind: 'studio'
  name: string
  animeCount: number
}

// Type-ahead dropdown row: discriminated on `kind` so the studio row (first,
// at most one), series rows (pinned next, capped at 2) and anime rows share one
// flat list — mirrors backend AnimeSearchResultDto.
export type AnimeSearchResult =
  | {
      kind: 'anime'
      id: number
      title: string
      englishTitle: string | null
      pictureUrl: string | null
    }
  | SeriesSearchResult
  | StudioSearchResult

// Everything the reusable entry editor overlay needs to render for one anime.
// `entry` is null when the anime isn't in my list yet (add-to-list mode).
export type EntryEditorTarget = {
  animeId: number
  animeTitle: string
  totalEpisodes: number | null
  // The anime's raw airing status (`finished_airing`/`currently_airing`/
  // `not_yet_aired`, or null when unrecorded) — needed to decide whether
  // Rewatching is offered (design.md D0). null also covers callers that
  // don't have this data plumbed through yet (tasks.md 2.9).
  airingStatus: string | null
  // Aired-so-far episode count, null-means-unknown — paired with
  // airingStatus so the overlay can compute hasAiredEpisodes() itself
  // (gate-editing-on-aired-episodes design.md D7).
  episodesAired: number | null
  // The anime's raw media type — needed to decide whether the Rank action is
  // offered (anime-ranking capability: short-form entries are never
  // hand-orderable). null covers callers that don't have this plumbed
  // through (add-anime-ranking tasks.md 6.3), same convention as
  // airingStatus above.
  mediaType: string | null
  entry: UserAnimeEntryDto | null
  onSaved?: (entry: UserAnimeEntryDto) => void
  onDeleted?: () => void
}

// Everything the shared episode-increment hook needs to perform the edit and,
// on a completion transition, open the completion score prompt.
export type IncrementTarget = {
  animeId: number
  animeTitle: string
  pictureUrl: string | null
  episodesWatched: number
  previousStatus: WatchStatus
  // The entry's finish date and the anime's airing facts, which decide whether a
  // count typed to the end asks when I finished it (utils/anime.ts asksWhenFinished).
  completedAt: string | null
  totalEpisodes: number | null
  airingStatus: string | null
  episodesAired: number | null
  currentScore: number | null
  // The rewatch count before the save, where the row knows it. One that the save
  // raised says that it finished a rewatch, also one I had set aside.
  rewatchCount: number | null
  // The anime's raw media type — carried into the completion prompt so it
  // can decide whether save-and-rank is offered for the chosen score
  // (anime-ranking capability: short-form entries are never hand-orderable;
  // add-anime-ranking tasks.md 6.5).
  mediaType: string | null
  onSaved: (entry: UserAnimeEntryDto) => void
  // Called only when the completion prompt closes with a saved score, so a
  // caller showing only that one anime can patch its state instead of
  // re-reading.
  onCompleted?: (entry: UserAnimeEntryDto) => void
  // Called at the two places a completion happens without onCompleted: a
  // silent scored rewatch, or a cancelled prompt.
  onPhantomCompleted?: (completion: PhantomCompletion) => void
  // Extra fields sent in the same edit request, which can never override the
  // count.
  extraEdit?: Omit<UserAnimeEntryEditRequest, 'episodesWatched'>
}

export type NextEpisodeEtaDto = {
  days: number
  hours: number
}

export type CurrentlyWatchingItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  episodesWatched: number
  totalEpisodes: number | null
  episodesAired: number | null
  currentlyAiring: boolean
  nextEpisode: NextEpisodeEtaDto | null
  status: WatchStatus
  // gate-editing-on-aired-episodes: the raw airing status — currentlyAiring
  // alone can't distinguish finished_airing from not_yet_aired once
  // episodesAired is unknown, and the frontend gate needs that distinction.
  airingStatus: string | null
  // main-dashboard: decides whether a finished rewatch opens the completion
  // prompt.
  myScore: number | null
  // main-dashboard: what the Home undo restores.
  completedAt: string | null
}

// A completion that happened without a score being saved: a scored rewatch
// finishing with no prompt, or a prompt closed without saving. FirstCompletion
// means any completion not reached from Rewatching (design D5).
export type PhantomCompletion =
  | { kind: 'FirstCompletion' }
  | { kind: 'RewatchCompletion'; rewatchCountAfter: number }

export type AiringTodayItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  localTime: string
  episodeNumber: number | null
  // Last episode of a merged run; null for a single episode.
  episodeNumberEnd: number | null
}

export type CurrentSeasonItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  episodesWatched: number
  totalEpisodes: number | null
  malScore: number | null
  popularityRank: number | null
  episodesAired: number | null
  finishedAiring: boolean
}

export type AnimeUpdateKind =
  | 'Announced'
  | 'EpisodeCountReleased'
  | 'StartDateReleased'
  | 'StartDateChanged'
  | 'BroadcastSlotChanged'
  | 'EpisodesMoved'

// One card of news about an anime (anime-updates spec) — every kind noticed
// in a single detection pass merged into one row. totalEpisodes/airedFrom are
// the anime's *current* values, read live, so a later correction shows up
// here without the row itself changing. previous*/new* are the opposite:
// both ends of a schedule move, read from the update itself so the pair a
// card reports cannot change because the anime moved again
// (record-both-ends-of-a-schedule-move) — except new* falls back to the
// anime's current value for a row recorded before the moved-to value was
// stored.
export type AnimeUpdateDto = {
  id: number
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  kinds: AnimeUpdateKind[]
  detectedAt: string
  totalEpisodes: number | null
  airedFrom: string | null
  previousStartDate: string | null
  previousBroadcastDayOfWeek: string | null
  previousBroadcastTime: string | null
  newStartDate: string | null
  newBroadcastDayOfWeek: string | null
  newBroadcastTime: string | null
  movedEpisode: number | null
  previousEpisodeDate: string | null
  newEpisodeDate: string | null
  reason: string
  seen: boolean
}

export type MainDashboardDto = {
  currentlyWatching: CurrentlyWatchingItemDto[]
  airingToday: AiringTodayItemDto[]
  currentSeason: CurrentSeasonItemDto[]
}

export type AiringSlotDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  localTime: string
  episodeNumber: number | null
  episodeNumberEnd: number | null
}

export type AiringDayDto = {
  localDate: string
  dayOfWeek: string
  slots: AiringSlotDto[]
}

export type AiringWeekDto = {
  weekStart: string
  weekEnd: string
  days: AiringDayDto[]
}

// An anime's index within each of the season browser's four orderings over
// the whole listing it came from (design D3) — only the season and year
// listing reads populate AnimeBrowseItemDto.sortOrder; search leaves it null.
export type BrowseSortOrderDto = {
  popularity: number
  malScore: number
  alphabetical: number
  myScore: number
}

// Shared shape for a browsable (not-yet-in-my-list-scoped) anime card, used by
// both the season page and the search page.
export type AnimeBrowseItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  totalEpisodes: number | null
  mediaType: string | null
  malScore: number | null
  popularityRank: number | null
  myScore: number | null
  inMyList: boolean
  sortOrder: BrowseSortOrderDto | null
}

export type SeasonPageDto = {
  year: number
  season: string
  items: AnimeBrowseItemDto[]
  totalCount: number
  lastFetchedAt: string | null
  hasListing: boolean
}

export type SeasonRefreshResultDto = {
  outcome: 'fetched' | 'notListed' | 'skipped' | 'failed'
}

export type SeasonBoundsDto = {
  latestYear: number
  latestSeason: string
}

export type YearPageDto = {
  year: number
  items: AnimeBrowseItemDto[]
  totalCount: number
  lastFetchedAt: string | null
  hasListing: boolean
}

export type YearRefreshResultDto = {
  outcome: 'fetched' | 'notListed' | 'skipped' | 'failed'
}

// The results page's series row — separate shape from SeriesSearchResult
// (no `kind`) since it rides in its own `series` array rather than a
// discriminated `items` union (design.md decision 5).
export type SeriesSearchResultDto = {
  seriesId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  entryCount: number
  // The mean of MAL's scores over the series' main-line entries that have one -
  // the figure the series page and the series browser show as the main series'
  // MAL average (improve-search-page design.md D2). null when none has a score.
  malScore: number | null
}

export type SearchPageDto = {
  query: string
  items: AnimeBrowseItemDto[]
  offset: number
  limit: number
  totalCount: number
  series: SeriesSearchResultDto[]
  malSearchFailed: boolean
}

export type MyListItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  totalEpisodes: number | null
  malScore: number | null
  airingStatus: string | null
  episodesAired: number | null
  entry: UserAnimeEntryDto
  // anime-ranking: this entry's overall rank, null when it isn't in the
  // ranking (unscored, Plan to watch, unaired) — feeds the my-score sort's
  // rank tiebreak (utils/anime.ts composeComparator).
  myRank: number | null
  popularityRank: number | null
  // The anime's stored MyAnimeList genres, themes and demographics under
  // MyAnimeList's own names, in its order. Never null — empty for an anime
  // whose details were never fetched in full — so the genre filter needs no
  // null guard.
  genres: string[]
  // The studios MyAnimeList credits the anime with, in its order, under the same
  // rule (never null, empty when none are stored), so the studio filter runs over
  // the loaded list.
  studios: string[]
  // The anime's stored source material as MyAnimeList's key ("manga", "light_novel"),
  // and its air-start date as an ISO day, both null when unknown, so the source and
  // era filters run over the loaded list.
  source: string | null
  airedFrom: string | null
  // The anime's stored episode length in seconds, null when none is stored, so the
  // compare page works out my Days as the profile does (add-compare-stats design.md D4).
  averageEpisodeDurationSeconds: number | null
}

// One stored anime as the compare page shows it, mirroring backend
// Services/Compare/CompareAnimeDto.cs (add-list-comparison design.md D9): what a
// card needs for an anime only the compared list holds, and what the entry editor
// needs once it has been added. `pictureUrl` is the picture the app displays.
// `isHentai` is true only for a stored Rx rating, so an anime whose rating isn't
// known counts as not hentai.
export type CompareAnimeDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  totalEpisodes: number | null
  malScore: number | null
  airingStatus: string | null
  episodesAired: number | null
  isHentai: boolean
  // What the page's stats read (add-compare-stats design.md D4): the stored genres and
  // studios, never null (empty when none are stored); the air-start date as an ISO
  // day and the episode length in seconds, null when unknown; and whether the anime
  // holds its details (a full-detail fetch or stored genres). When it doesn't, the
  // page fetches it for its stats.
  genres: string[]
  studios: string[]
  airedFrom: string | null
  averageEpisodeDurationSeconds: number | null
  hasDetails: boolean
}

// POST api/compare/anime's answer: the stored anime among the ids asked for, and
// the ids with no stored record at all, each in the order asked.
export type CompareAnimeLookupDto = {
  items: CompareAnimeDto[]
  missingIds: number[]
}

// One anime on another MyAnimeList user's list, mirroring backend
// Services/Compare/CompareMalListDto.cs (compare-with-a-mal-user design.md D2): the
// shape the page's own file reader gives a file's entries (utils/compareFile.ts), so
// the page compares the two alike. `score` is null when the anime isn't scored.
export type CompareMalListEntryDto = {
  animeId: number
  title: string
  englishTitle: string | null
  status: WatchStatus
  score: number | null
  episodesWatched: number
  rewatchCount: number
}

// POST api/compare/mal-list's answer: the whole list, each anime once.
export type CompareMalListDto = {
  entries: CompareMalListEntryDto[]
}

export type TopAnimeItemDto = {
  rank: number
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  totalEpisodes: number | null
  malScore: number | null
  entry: UserAnimeEntryDto | null
  // gate-editing-on-aired-episodes: this page opens the entry editor, so it
  // needs the same aired-episode facts as CurrentlyWatchingItemDto to gate
  // the editor's own fields.
  airingStatus: string | null
  episodesAired: number | null
  // The editor offers no Rank action for a music video, CM or PV.
  mediaType: string | null
}

export type TopAnimeRefreshResultDto = {
  outcome: 'fetched' | 'skipped' | 'failed'
}

// MyAnimeList's rankings on the Top anime page. Mirrors the backend's
// TopAnimeRankingType allow-list — ona and music are absent because MAL API
// v2 rejects those ranking_type values with 400 (design.md D1).
export type TopAnimeRankingType = 'all' | 'tv' | 'movie' | 'ova' | 'special' | 'bypopularity' | 'favorite'

export const TOP_ANIME_RANKING_TYPES: { value: TopAnimeRankingType; label: string }[] = [
  { value: 'all', label: 'All' },
  { value: 'tv', label: 'TV' },
  { value: 'movie', label: 'Movie' },
  { value: 'ova', label: 'OVA' },
  { value: 'special', label: 'Special' },
  { value: 'bypopularity', label: 'Popularity' },
  { value: 'favorite', label: 'Favourite' },
]

// The lists the Top anime page shows: MyAnimeList's rankings and my own. Kept
// apart from TopAnimeRankingType, which is what may be asked of MyAnimeList.
export type TopAnimeListType = TopAnimeRankingType | 'mine'

export type ActivityChangeType =
  | 'Added'
  | 'StatusChanged'
  | 'EpisodeIncremented'
  | 'ScoreChanged'
  | 'Completed'
  | 'RewatchCountChanged'
  | 'Removed'
  | 'StartDateChanged'
  | 'FinishDateChanged'

export type ActivityFeedItemDto = {
  id: number
  timestamp: string
  animeId: number
  animeTitle: string
  animeEnglishTitle: string | null
  pictureUrl: string | null
  changeType: ActivityChangeType
  changeDetail: string | null
  summary: string
}

// One row of the full edit history: the feed's fields plus `logIds`, the id of
// every log record the row stands for ("Episodes 1-12" stands for up to
// twelve, "Completed — Rewatch 2 — Score 9" for three). A deletion sends these,
// so it removes exactly what the row showed (delete-edit-history-logs design D3).
export type ActivityHistoryItemDto = ActivityFeedItemDto & {
  logIds: string[]
}

// What a deletion answers (design D4): the history and Latest updates as they
// now stand, so the page applies the answer without reading again.
export type ActivityDeletionResultDto = {
  history: ActivityHistoryItemDto[]
  recentActivity: ActivityFeedItemDto[]
}

export type AnimeStatsDto = {
  days: number
  watching: number
  completed: number
  onHold: number
  dropped: number
  planToWatch: number
  totalEntries: number
  rewatched: number
  rewatchedEpisodes: number
  episodes: number
  movies: number
  rewatching: number
}

export type TopAnimeEntryDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number
  // anime-ranking: this anime's overall rank — always present, since every
  // member of a TopAnimeTierDto is in the ranking by construction.
  myRank: number
}

export type TopAnimeMediaType = 'all' | 'tv' | 'movie' | 'ova' | 'ona' | 'special'

// One score tier: every scored member for the current scope, in tier order,
// with includedCount of them making the resolved top list. A cut line
// belongs after includedCount whenever it's less than members.length.
export type TopAnimeTierDto = {
  score: number
  members: TopAnimeEntryDto[]
  includedCount: number
}

// items is the resolved "My top anime" list for mediaType's scope; tiers
// carries only the tiers that contribute to it, each in full — that's what
// the tier order overlay is built from.
export type TopAnimeSectionDto = {
  items: TopAnimeEntryDto[]
  tiers: TopAnimeTierDto[]
  mediaType: string
}

export type RewatchedEntryDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  rewatchCount: number
  myScore: number | null
}

// items is every rewatched entry (rewatchCount > 0) for mediaType's scope,
// ordered by rewatch count descending, with no tiers and no cap.
export type RewatchedSectionDto = {
  items: RewatchedEntryDto[]
  mediaType: string
}

export type ScoreDistributionBucketDto = {
  score: number
  count: number
}

// One scored anime on the profile's all-time score board (add-profile-score-board
// design.md D2). myRank is my whole-list rank, the same one a recap row carries, and
// is null for an anime the ranking leaves out, such as a scored Plan to watch entry.
export type ScoreBoardItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number
  myRank: number | null
}

// items are the anime behind the buckets' counts: every entry with a score, whatever
// its status, in anime-id order (add-profile-score-board design.md D1).
export type ScoreDistributionDto = {
  buckets: ScoreDistributionBucketDto[]
  meanScore: number | null
  items: ScoreBoardItemDto[]
}

export type OpinionDivergenceItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number
  malScore: number
  isCompleted: boolean
}

export type UnresolvedEpisodeEntryDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  episodesWatched: number
}

// All-list episode progress (profile-stats "All-list episode progress").
// Dropped entries are excluded outright; every other entry's total resolves
// to its published total episode count, else its aired-so-far count when
// known and non-zero, else it's unresolved — counted in unresolvedEntries and
// excluded from episodesWatched/episodesTotal alike. unresolvedAnime lists
// those same entries in full, alphabetical by title.
export type EpisodeProgressDto = {
  episodesWatched: number
  episodesTotal: number
  unresolvedEntries: number
  totalEntries: number
  unresolvedAnime: UnresolvedEpisodeEntryDto[]
}

// Per box, the media-type scopes holding at least one entry that box would
// list, in tab order (add-time-spent-and-trim-empty-scopes design.md D1).
// `all` and `series` are deliberately absent from both lists: the client
// offers those two unconditionally rather than reading them here (design.md D3).
export type ScopeOptionsDto = {
  topAnime: TopAnimeMediaType[]
  rewatched: TopAnimeMediaType[]
}

export type ProfileDto = {
  stats: AnimeStatsDto
  episodeProgress: EpisodeProgressDto
  scopeOptions: ScopeOptionsDto
  recentActivity: ActivityFeedItemDto[]
  topAnime: TopAnimeSectionDto
  rewatched: RewatchedSectionDto
  scoreDistribution: ScoreDistributionDto
  theyLikedItIDidnt: OpinionDivergenceItemDto[]
  iLikedItTheyDidnt: OpinionDivergenceItemDto[]
  favouriteSeasons: RecapSeasonRankingDto[]
  favouriteYears: RecapYearRankingDto[]
}

// One franchise ranked by Top series: display fields from its root anime,
// its total member count, and its two main-series averages (SeriesAverageDto,
// defined below) — identical in shape and computation to the series page's
// `MAL · main series`/`Mine · main series` chips (design.md decision 1).
// malRevealed is the server-computed "may this be shown under 'always show
// completed scores'" boolean (design.md decision 5) — pass it straight into
// ScoreValue's `completed` prop.
// mainLineAiredEpisodes and mainLineAverageRank are the same figures
// SeriesListItemDto carries: aired-episode count over the main line's
// default combination of version alternatives, and the mean ranking
// position over main-line members my rankings cover (null when they cover
// none). Both are what the my-score basis's tie-break chain sorts on.
export type TopSeriesItemDto = {
  seriesId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  entryCount: number
  mainLineAiredCount: number
  mainLineAiredEpisodes: number
  mainLineAverageRank: number | null
  malMain: SeriesAverageDto
  mineMain: SeriesAverageDto
  malRevealed: boolean
}

// Every series with at least one member in my list (design.md decision 2),
// pre-ordered by the full my-score chain — my main-series average
// descending, then average ranking position ascending (nulls last), then
// main-line episodes aired descending, then raw title case-insensitively —
// the client re-sorts and re-filters this same array locally when the
// ranking basis is switched (design.md decision 4).
export type TopSeriesSectionDto = {
  items: TopSeriesItemDto[]
}

// One franchise ranked by "Most rewatched"'s Series scope: display fields
// from its root anime and its total rewatch time in seconds, summed across
// every member — main line and extras alike (design.md D9).
export type RewatchedSeriesItemDto = {
  seriesId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  rewatchSeconds: number
}

// Every series with above-zero total rewatch time (design.md D9), ordered by
// that total descending then title case-insensitively, with no cap.
export type RewatchedSeriesSectionDto = {
  items: RewatchedSeriesItemDto[]
}

// One franchise ranked by "Most time spent": display fields from its root
// anime and its total watch time in seconds — first viewings plus rewatches,
// summed across every member, main line and extras alike
// (add-time-spent-and-trim-empty-scopes design.md D7) — the same per-entry
// arithmetic the profile's own Days stat uses, so the two can never disagree.
export type TimeSpentSeriesItemDto = {
  seriesId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  watchedSeconds: number
}

// Every franchise with at least one main-line member watched
// (time-spent-sort-and-main-line-gate design.md D1/D2), ordered by total
// watch time descending then title case-insensitively, with no cap.
export type TimeSpentSeriesSectionDto = {
  items: TimeSpentSeriesItemDto[]
}

// A change held for review since a previous process start — an unsent edit
// or a queued removal (design.md D1-D8a). Kind distinguishes the two;
// localValues is null for a removal, which has no field values to show.
export type HeldChangeKind = 'Entry' | 'Removal'

export type HeldChangeValuesDto = {
  status: WatchStatus
  episodesWatched: number
  myScore: number | null
  startedAt: string | null
  completedAt: string | null
  rewatchCount: number
}

export type HeldChangeRecentChangeDto = {
  changeType: ActivityChangeType
  changeDetail: string | null
  timestamp: string
}

export type HeldChangeDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  kind: HeldChangeKind
  heldAt: string
  localValues: HeldChangeValuesDto | null
  recentChanges: HeldChangeRecentChangeDto[]
  additionalChangeCount: number
  remoteValues: HeldChangeValuesDto | null
  remoteUnavailable: boolean
}

// Response of a per-item accept/decline. A 404 (nothing held for that anime)
// is surfaced by the client call throwing rather than via this shape.
export type HeldChangeDecisionDto = {
  applied: boolean
  error?: string
}

// Shared background-job lifecycle (background-jobs capability, design.md
// D1/D15) — every trigger POST and the combined api/app-status read serve
// this same shape, mirroring backend JobDto. total is null while the job
// doesn't yet know how much work there is — never zero, which means a run
// that really has nothing to do. outcomeSeen is only meaningful once phase is
// Complete or Failed (navbar-settings-status-indicator design.md D2) — it is
// what the navbar's indicator and the Settings page's report both read.
export type JobPhase = 'NotStarted' | 'Running' | 'Complete' | 'Failed'

export type JobStatusDto = {
  phase: JobPhase
  done: number
  total: number | null
  error: string | null
  startedAt: string | null
  finishedAt: string | null
  retryAt: string | null
  outcomeSeen: boolean
}

// Accept all and decline all share one job (design.md D18): whichever is
// pressed second gets the running job's state back and starts nothing.
// action names which of the two is running or most recently ran.
export type HeldDecisionAction = 'Accept' | 'Decline'

export type HeldDecisionJobDto = JobStatusDto & {
  action: HeldDecisionAction | null
}

export type WeeklyCheckDto = {
  lastRunAt: string
  failed: boolean | null
  error: string | null
  outcomeSeen: boolean
}

export type AppStatusJobsDto = {
  listImport: JobStatusDto
  syncNow: JobStatusDto
  reconcile: JobStatusDto
  heldDecision: HeldDecisionJobDto
  airingRefresh: JobStatusDto
  seriesBuild: JobStatusDto
  fileImport: JobStatusDto
}

// The navbar-and-Settings-page sync readout (navbar-settings-status-indicator
// design.md D1) — pendingCount/heldCount/lastSyncedAt come from the same
// GetSyncStatusAsync read GET api/sync/status used before that endpoint was
// folded into this one; diffPending is a plain yes/no, never the diff itself.
export type AppStatusSyncDto = {
  pendingCount: number
  heldCount: number
  lastSyncedAt: string | null
  diffPending: boolean
}

// A newer BetterMAL (add-update-notice design D7, D8): its version, the link to
// its release page, which the server builds from the release's tag rather than
// taking it from GitHub's answer, and whether its notice has been reported as
// seen.
export type NewerVersionDto = {
  version: string
  releaseUrl: string
  seen: boolean
}

// The version state the app-status read carries (add-update-notice design D7):
// the running version, and the newer one while one is out. current is null
// when the server can't read its own version, and newer is then null too.
// Both come from what the server stored; no read reaches GitHub.
export type AppVersionDto = {
  current: string | null
  newer: NewerVersionDto | null
}

// GET api/app-status: one cheap read of every job's state, the MyAnimeList
// connection state, the weekly check's last outcome, the sync group's
// figures (design.md D1/D15, extended by navbar-settings-status-indicator
// design.md D1), and the version state (add-update-notice design D7).
export type AppStatusDto = {
  malConnection: MalAuthStatus
  weeklyCheck: WeeklyCheckDto | null
  sync: AppStatusSyncDto
  appVersion: AppVersionDto
  time: AppTimeDto
  jobs: AppStatusJobsDto
}

// POST api/app-status/seen's body (navbar-settings-status-indicator design.md
// D5) — every part optional. finishedAt/weeklyCheckLastRunAt are the exact
// timestamp strings the app-status read gave the reporter, echoed back
// unchanged so no formatting question arises. updateVersion is the newer
// version whose notice the page showed (add-update-notice design D7), recorded
// only while it is still the newest the server knows of.
export type AppStatusSeenRequest = {
  jobs?: { name: keyof AppStatusJobsDto; finishedAt: string }[]
  weeklyCheckLastRunAt?: string
  updateVersion?: string
}

export type ReconciliationDiffChangeType = 'Added' | 'Updated' | 'RemovedOnMal'

export type PendingReconciliationDiffEntryDto = {
  animeId: number
  title: string
  pictureUrl: string | null
  changeType: ReconciliationDiffChangeType
  status: WatchStatus
  episodesWatched: number
  myScore: number | null
  startedAt: string | null
  completedAt: string | null
  rewatchCount: number
}

export type PendingReconciliationDiffDto = {
  id: number
  computedAt: string
  entries: PendingReconciliationDiffEntryDto[]
}

export type RelatedAnimeDto = {
  animeId: number
  title: string
  pictureUrl: string | null
  mediaType: string | null
  relationType: string
  englishTitle: string | null
}

// Mirrors backend Services/Relations/RelationConfidence.cs.
export type RelationConfidence = 'Confirmed' | 'Corroborated' | 'Unconfirmed' | 'Contradicted' | 'Unknown'

// Mirrors backend Services/Detail/ResolvedRelationDto.cs — the server-ranked
// pick for a prequel/sequel/parent-story button, replacing the old
// first-by-array-order pick over relatedAnime.
export type ResolvedRelationDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  confidence: RelationConfidence
  isReverseDerived: boolean
}

// Mirrors backend Services/Series/SeriesDto.cs (tasks 3.1-3.3, extended by
// split-series-by-version tasks 7.5/10.1 and rebuild-series-by-story-component
// task 8.1). airedEpisodes is null-means-unknown
// (design.md decision 1 of redesign-series-page): finished -> total, airing ->
// schedule reader clamped to total (null when unknown), not yet aired -> 0,
// unknown airing status -> null. relationGroup is this entry's relationship
// to the main line (split-series-by-version design.md decision 4) — the raw
// PascalCase enum name (e.g. "AlternativeVersion", "SideStory"), null for a
// main-line entry. isRelatedEntry is true for an entry shown from a relation
// the series traversal doesn't follow rather than stored as a member (design
// D5) — it's shown, not counted, and (for the Alternative version/setting
// groups specifically) never carries a stored series id of its own: its tile
// links by this entry's own animeId (design D10). opensOwnSeries decides a
// More tile's link target (rebuild-series-by-story-component design.md D7):
// true only for a version-neighbour member that carries story relations of
// its own, whose tile opens that anime's own series page; false — including
// every related entry — opens the anime's detail page instead. versionSlotKey/
// branchHeadAnimeId mirror the stored SeriesMember columns (design.md D4):
// both null outside the main line and for a trunk entry; a version slot's own
// alternatives carry both, the rest of that alternative's branch carries only
// branchHeadAnimeId. globalRank is this anime's 1-based rank in the
// anime-ranking capability's whole-library ranking — null when it doesn't
// carry one (unscored, plan-to-watch, not yet aired, or a related entry,
// which never enters that ranking).
export type SeriesEntryDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  airingStatus: string | null
  totalEpisodes: number | null
  averageEpisodeDurationSeconds: number | null
  airedFrom: string | null
  airedTo: string | null
  malScore: number | null
  relationType: string | null
  order: number
  airedEpisodes: number | null
  entry: UserAnimeEntryDto | null
  relationGroup: string | null
  isRelatedEntry: boolean
  opensOwnSeries: boolean
  versionSlotKey: number | null
  branchHeadAnimeId: number | null
  globalRank: number | null
}

// value is null exactly when scoredCount is 0; otherwise unrounded — render
// to two decimals at the point of display.
export type SeriesAverageDto = {
  value: number | null
  scoredCount: number
  totalCount: number
}

export type SeriesScoresDto = {
  malMain: SeriesAverageDto
  malAll: SeriesAverageDto
  mineMain: SeriesAverageDto
  mineAll: SeriesAverageDto
}

export type SeriesStatsDto = {
  mainLineEpisodeTotal: number
  mainLineRuntimeSeconds: number
  hasUnknownEpisodeCounts: boolean
  mainLineAiredEpisodes: number
  extrasEpisodeTotal: number
  extrasRuntimeSeconds: number
  myWatchedEpisodes: number
  myWatchedSeconds: number
  // Orthogonal to myWatchedSeconds (design D10, add-artwork-and-title-selection):
  // the completed-rewatch-runs-plus-in-progress-run figure. "Time watched"
  // sums the two for display; myWatchedSeconds alone still feeds "time left".
  myRewatchedSeconds: number
  entriesCompleted: number
  extrasCompleted: number
  mainLineCompletedByMe: boolean
  mainLineCount: number
  extrasCount: number
  longestGapDays: number | null
  longestGapFromAnimeId: number | null
  longestGapToAnimeId: number | null
  highestMalScoreAnimeIds: number[]
  myHighestScoreAnimeIds: number[]
  mostRewatchedAnimeIds: number[]
  studios: string[]
  genres: string[]
}

export type SeriesStatus = 'Airing' | 'Ongoing' | 'Finished'

// One version slot on the main line (rebuild-series-by-story-component
// design.md D4): alternativeAnimeIds is every alternative the slot holds, in
// watch-order tie-break order; defaultBranchHeadAnimeId is the alternative
// the slot opens on absent a reader's own pick (design.md D5) — always one of
// alternativeAnimeIds. slotKey is the lowest MAL id among the alternatives,
// the same value carried on each alternative's own SeriesEntryDto.versionSlotKey.
export type SeriesSlotDto = {
  slotKey: number
  alternativeAnimeIds: number[]
  defaultBranchHeadAnimeId: number
}

// One admissible combination of slot picks and the SeriesStatsDto it produces
// (design.md D6, task 7.3). branchHeadAnimeIds names one alternative per slot,
// positionally aligned with SeriesDto.slots — index i here is the pick for
// slots[i]. Combinations are capped at 24; beyond the cap, every slot past the
// first keeps its default pick in every combination.
export type SeriesStatsByPickDto = {
  branchHeadAnimeIds: number[]
  stats: SeriesStatsDto
}

// Mirrors backend Services/Tmdb/TmdbPictureDtos.cs (tmdb-artwork, design D11).
// Enums arrive by name; a group is never empty and neither is a scope, so
// whatever is present is worth showing. url is the full `original` URL — also
// exactly what choosing it stores as the picture (design D9) — and
// width/height are TMDB's own, so a backdrop can reserve its landscape
// footprint before it decodes. language is 'none' for an image with no
// language; within a group posters come before backdrops.
export type TmdbImageKind = 'Poster' | 'Backdrop'
export type TmdbLanguage = 'none' | 'ja' | 'en'
export type TmdbScope = 'Series' | 'Season' | 'Movie'

export type TmdbPictureDto = {
  url: string
  kind: TmdbImageKind
  width: number
  height: number
}

export type TmdbLanguageGroupDto = {
  language: TmdbLanguage
  pictures: TmdbPictureDto[]
}

// seasonNumber is TMDB's own season number (set for a Season scope only) and
// can differ from MAL's split, so the picker names it as TMDB numbers it.
export type TmdbScopeDto = {
  scope: TmdbScope
  seasonNumber: number | null
  languages: TmdbLanguageGroupDto[]
}

// configured is whether a TMDB API key is set. Cached images are sent with or
// without one, so it is the only thing that tells the picker's "TMDB has no
// match" note (TMDB on, nothing mapped) apart from "TMDB is off", which the
// picker says nothing about. hasMapping is whether the anime's mapping names a
// TMDB id at all. On a series both this and pendingCount describe the whole
// franchise (pendingCount: how many of its sets are due; 0 without a key).
export type AnimeTmdbPicturesDto = {
  configured: boolean
  hasMapping: boolean
  scopes: TmdbScopeDto[]
}

export type SeriesTmdbPicturesDto = {
  configured: boolean
  hasMapping: boolean
  languages: TmdbLanguageGroupDto[]
  pendingCount: number
}

// Openings and endings (add-anime-themes-and-guess-the-theme design.md D5): mirrors
// the backend's AnimeThemesDtos. They come from the stored catalogue with the
// page's own read, so no page ever asks AnimeThemes for them. A field that
// AnimeThemes doesn't know is null (or an empty list), and the row leaves it out.
export type AnimeThemeKind = 'Opening' | 'Ending'

export type AnimeThemeDto = {
  // AnimeThemes' own id for the theme; it names a row within an anime.
  id: number
  kind: AnimeThemeKind
  // Their slug: OP1, ED2, OP1-BD.
  label: string
  songTitle: string | null
  artists: string[]
  // Where the theme plays, as AnimeThemes writes it ("1-12, 13-24"); null for a film.
  episodes: string | null
  // The flags of the version that plays, and whether its video has no credits over it.
  nsfw: boolean
  spoiler: boolean
  clean: boolean
  // https links on AnimeThemes' two media hosts, played by the browser from there.
  videoUrl: string | null
  audioUrl: string | null
}

// `ready` is whether a catalogue refresh has ever finished: it tells "the songs
// aren't here yet" from "this anime has none".
export type AnimeThemesDto = {
  ready: boolean
  themes: AnimeThemeDto[]
}

export type SeriesThemeGroupDto = {
  animeId: number
  themes: AnimeThemeDto[]
}

// One group for every main-line member that has themes, each alternative of a
// version slot included, in main-line order. The page picks the groups its route
// shows, so switching route costs no request.
export type SeriesThemesDto = {
  ready: boolean
  groups: SeriesThemeGroupDto[]
}

// One song in the search page's OP/ED mode (improve-search-page, theme-search):
// mirrors the backend's ThemeSearchResultDto. The anime is named as the rest of
// the app names it where the app has saved it (its title, English title and the
// picture it displays, a chosen one included); where it hasn't, `title` is
// AnimeThemes' name for it and there is no English title or picture. `theme` is
// exactly what the anime and series pages show for the same row.
export type ThemeSearchResultDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  theme: AnimeThemeDto
}

// `ready` is whether a catalogue refresh has ever finished: it tells "the songs
// aren't here yet" from "nothing matches", which are both an empty list.
export type ThemeSearchResponseDto = {
  ready: boolean
  results: ThemeSearchResultDto[]
}

// One studio in the search page's Studios mode (studio-search): its name as
// MyAnimeList credits it (the studio page's key), how many stored anime credit it,
// and up to three pictures of its most popular ones.
export type StudioSearchResultDto = {
  name: string
  animeCount: number
  pictureUrls: string[]
}

export type SeriesDto = {
  seriesId: number
  rootAniListId: number | null
  // The root's own mapped IMDb ids, [] when it has none (no fallback to
  // another member) — the IMDb link needs no TMDB key.
  imdbIds: string[]
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  status: SeriesStatus
  firstYear: number | null
  lastYear: number | null
  builtAt: string
  isPartial: boolean
  isTruncated: boolean
  scores: SeriesScoresDto
  // The default combination's stats — every alternative picked at its
  // default — so a first paint needs no lookup into statsByPick. Every other
  // admissible combination, this one included, is also in statsByPick.
  stats: SeriesStatsDto
  // Empty when the main line holds no version slot at all (design.md D4).
  slots: SeriesSlotDto[]
  statsByPick: SeriesStatsByPickDto[]
  mainLine: SeriesEntryDto[]
  extras: SeriesEntryDto[]
  // The series' own overrides (null when unset) and the picker inputs
  // derived from them (artwork-selection/series-identity capabilities).
  selectedTitle: string | null
  selectedPictureUrl: string | null
  pictureOptions: string[]
  titleOptions: string[]
  picturesPendingCount: number
  // The franchise's cached TMDB pictures for the picker, grouped by language
  // only. Cache only: the series page's own follow-up request fetches what is
  // due (refreshSeriesTmdbPictures).
  tmdb: SeriesTmdbPicturesDto
  // True once the main line's score history holds a change — what the Score
  // history control is shown for (add-score-history-graph design.md D6). The
  // points are a separate read (getSeriesScoreHistory).
  hasScoreHistory: boolean
  // The main line's openings and endings, every alternative of a version slot
  // included and nothing from the extras.
  themes: SeriesThemesDto
  // This series' place in my series ranking — the Series page's My average
  // order — and how many series hold one (add-my-rank-badges): what the badge
  // beside the title draws. myRank is null for a series with no my-average and
  // for one the Series page does not list.
  myRank: number | null
  myRankedCount: number
}

// One point of a score history: a local calendar date as yyyy-MM-dd, which is
// split rather than handed to Date so a viewer's timezone can never move it
// (add-score-history-graph design.md D6, D9).
export type ScoreHistoryPointDto = {
  date: string
  score: number
}

// What aired on one local calendar date of an anime's history: episodes first
// to last, the same number twice for a single episode. score is the one the
// history held when the earliest of them aired, so a change later that day comes
// after it (redesign-score-history design.md D2, D3).
export type ScoreHistoryAiringDto = {
  date: string
  first: number
  last: number
  score: number
}

// A main-line entry that came out while the series' line was recorded, or was
// already on air when it began. date is where it stands on the line, always one
// of the points'; airedFrom is its own first-episode date, earlier than date
// only for an entry already on air when the line began. mediaType is
// MyAnimeList's own value (mediaTypeLabel names it). score is what the line held
// before that date or, on the line's first date, the score there.
export type ScoreHistoryMarkerDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  airedFrom: string
  date: string
  score: number
}

// Mirrors backend Services/ScoreHistory/ScoreHistoryDto.cs: every list oldest
// first. An anime's history carries airings and no markers, a series' the other
// way round, so one overlay draws both. episodesPending is true for an anime
// whose episode dates were never fetched and could belong in its history.
export type ScoreHistoryDto = {
  points: ScoreHistoryPointDto[]
  airings: ScoreHistoryAiringDto[]
  markers: ScoreHistoryMarkerDto[]
  episodesPending: boolean
}

// getSeries resolves to this rather than throwing on a 404 — "not part of a
// series" is a normal, renderable outcome, distinct from a transport failure
// (which still rejects the promise, letting the page fall back to its
// generic "couldn't load" treatment).
export type SeriesLookupResult = { found: true; series: SeriesDto } | { found: false }

// The Series page card's progress badge (design.md D5 of add-series-browser;
// six-state precedence widened by polish-series-badges-and-filters design.md
// D1) — mirrors SeriesPage.tsx's own completionBadge precedence; the two
// must be changed together. behindEpisodes is populated only when badge is
// 'Behind'.
export type SeriesProgressBadge = 'None' | 'Completed' | 'CaughtUp' | 'Behind' | 'Dropped' | 'Unwatched'

// Mirrors backend Services/Series/SeriesListDto.cs (add-series-browser
// design.md D2/D7). mainLineEpisodeTotal/hasUnknownEpisodeCounts are scoped
// to the main line only, matching the series page's own episode-total stat
// and this card's main-line averages, so every episode figure on the card
// describes the same member set; entryCount is the opposite scope on
// purpose — every member, extras included, matching SeriesBadge everywhere
// else in the app. mainLineWatchedEpisodes/mainLineAiredEpisodes are the two
// figures the My progress sort divides. mainLineAiredCount is main-line
// members that have started airing (polish-search-sort-and-titles design.md
// D7/D8) — the same figure the profile's Top series filter uses — and
// mainLineAverageRank is the mean ranking position of the main-line members
// my rankings cover, null when they cover none. watchedSeconds is the
// franchise total "Most time spent" ranks by, ungated and summed over every
// member (time-spent-sort-and-main-line-gate design.md D3/D5) — used only by
// the Time spent sort.
export type SeriesListItemDto = {
  seriesId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  status: SeriesStatus
  progressBadge: SeriesProgressBadge
  behindEpisodes: number | null
  malMain: SeriesAverageDto
  mineMain: SeriesAverageDto
  malRevealed: boolean
  firstYear: number | null
  lastYear: number | null
  mainLineEpisodeTotal: number
  hasUnknownEpisodeCounts: boolean
  entryCount: number
  mainLineWatchedEpisodes: number
  mainLineAiredEpisodes: number
  mainLineAiredCount: number
  mainLineAverageRank: number | null
  watchedSeconds: number
}

// Every series eligible for the Series page (add-series-browser design.md
// D1), in the endpoint's deterministic default order — my main-line average
// descending, nulls last, then raw title case-insensitively. The client
// re-sorts this same array locally when the sort control changes.
export type SeriesListDto = {
  items: SeriesListItemDto[]
}

export type AnimeDetailDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  // MAL's own main picture (artwork-selection) — feeds the picker and is
  // what "Reset" restores; pictureUrl is the picture actually displayed.
  malPictureUrl: string | null
  // The stored choice, null when there is none — the client's only signal
  // that a clear control should render.
  selectedPictureUrl: string | null
  // Every picture MAL publishes for this anime, my-list only; null/empty
  // when never fetched or MAL reports none.
  pictureUrls: string[] | null
  malScore: number | null
  rank: number | null
  popularityRank: number | null
  mediaType: string | null
  airingStatus: string | null
  totalEpisodes: number | null
  episodesAired: number | null
  airedFrom: string | null
  airedTo: string | null
  studios: string[]
  source: string | null
  averageEpisodeDurationSeconds: number | null
  genres: string[] | null
  synopsis: string | null
  background: string | null
  rating: string | null
  seasonYear: number | null
  season: string | null
  nextEpisode: NextEpisodeEtaDto | null
  aniListId: number | null
  // Mapped IMDb ids in the mapping's order, [] when there are none. Sent for
  // every anime, in my list or not: the IMDb link needs no TMDB key.
  imdbIds: string[]
  relatedAnime: RelatedAnimeDto[]
  entry: UserAnimeEntryDto | null
  inSeries: boolean
  // True when this is a my-list anime that has never had a picture set
  // fetched — the client's cue to call refreshAnimePictures (design D4b).
  picturesFetchPending: boolean
  // The anime's cached TMDB pictures for the picker, grouped by scope and
  // language; null unless the anime is in my list. Cache only.
  tmdb: AnimeTmdbPicturesDto | null
  // The TMDB twin of picturesFetchPending: true only when a key is
  // configured, the anime is in my list and one of its TMDB sets is due — the
  // client's cue to call refreshAnimeTmdbPictures. Never true without a key.
  tmdbFetchPending: boolean
  // True when a visit-triggered live fetch was attempted and failed — the
  // rest of this record is served from cache, not confirmed fresh.
  refreshFailed: boolean
  // Server-resolved ranked pick for each button (relation-confidence spec) —
  // includes edges MAL stored only on the other side. relatedAnime above is
  // unaffected by this and still drives the More overlay.
  prequel: ResolvedRelationDto | null
  sequel: ResolvedRelationDto | null
  parentStory: ResolvedRelationDto | null
  // True once this anime's score history holds a change — what the Score
  // history control is shown for, in my list or not (add-score-history-graph
  // design.md D6). The points are a separate read (getAnimeScoreHistory).
  hasScoreHistory: boolean
  // The anime's openings and endings, for every anime whether or not it is on
  // my list.
  themes: AnimeThemesDto
  // Where this anime stands in my ranking, and how many anime the ranking
  // holds (add-my-rank-badges): what the rank tile beside my box draws. null
  // when the anime holds no rank — not in my list, unscored, at Plan to watch
  // or not yet aired. myRankedCount is 0 when the anime carries no score of
  // mine (the read did not build the ranking for it).
  myRank: number | null
  myRankedCount: number
}

// Where one anime or one series stands in my ranking, and how many the ranking
// holds (add-my-rank-badges): the answer of the two my-rank endpoints, which a
// page asks for after a change that can move the rank instead of reading the
// anime or the series again. rank is null when it holds none.
export type MyRankDto = {
  rank: number | null
  rankedCount: number
}

// Mirrors backend Services/Recap/RecapPeriod.cs / RecapEntrySelector.cs.
export type RecapMode = 'multiYear' | 'yearly' | 'season'
export type RecapTimeFilter = 'watched' | 'aired'

export const RECAP_SEASONS = ['winter', 'spring', 'summer', 'fall'] as const
export type RecapSeasonName = (typeof RECAP_SEASONS)[number]

// getRecap's request shape — mirrors RecapDto's own period fields (startYear
// doubling as "the year" for yearly/season) so a response can be echoed
// straight back into the next request. `season`/`filter` are read only for
// the modes that use them.
export type RecapQuery = {
  mode: RecapMode
  startYear: number
  endYear: number
  season?: RecapSeasonName | null
  filter?: RecapTimeFilter
}

export type RecapHotTakeDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number
  malScore: number
  // > 0: MAL liked it more than I did. < 0: the reverse.
  divergence: number
  malRevealed: boolean
}

export type RecapStatsDto = {
  meanScore: number | null
  animeCounted: number
  completed: number
  dropped: number
  currentlyWatching: number
  episodesWatched: number
  moviesWatched: number
  timeSpentSeconds: number
  hotTakes: RecapHotTakeDto[]
}

// One row of the recap's full included set — the client does the top-10
// slice, the basis switch, and the media-type narrowing locally (design.md
// decision 1 of add-list-recaps).
export type RecapRowDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  myScore: number | null
  malScore: number | null
  malRevealed: boolean
  // anime-ranking: this entry's overall rank, null when it isn't in the
  // ranking — breaks ties in the recap's top 10 and score board when the
  // ranking basis is my score.
  myRank: number | null
}

// The ranking editor's one score's full hand-orderable membership, in
// ranking order — mirrors backend Services/Ranking/IAnimeRankingService.cs
// AnimeRankingMemberDto/AnimeRankingTierDto (add-anime-ranking design.md D7).
export type AnimeRankingMemberDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  rank: number
}

export type AnimeRankingTierDto = {
  score: number
  members: AnimeRankingMemberDto[]
}

// One entry of the ranking editor's score selector — every non-empty score
// under the current scope, highest first, with its hand-orderable count.
export type AnimeRankingScoreDto = {
  score: number
  count: number
}

// getRanking's response: the score selector's contents plus the selected
// tier's full membership (null when the scope has nothing hand-orderable at
// all, or — passing an explicit score — that score has nothing).
export type AnimeRankingResponseDto = {
  scores: AnimeRankingScoreDto[]
  tier: AnimeRankingTierDto | null
}

export type RecapRankingPosterDto = {
  animeId: number
  title: string
  pictureUrl: string | null
}

// One score's best three anime of a group, in my ranking's order.
export type RecapRankingScorePostersDto = {
  score: number
  posters: RecapRankingPosterDto[]
}

// postersByScore is sparse — one entry per score the group actually holds,
// ordered from 10 down, each carrying that score's best three anime in my
// ranking's order. The All posters are not shipped separately: they are the
// first three read from the top of this list, which is the group's best
// three overall because the buckets are already score-ordered and each
// holds its own score's best (refine-ranking-posters-and-score-filters
// design.md D2). scoreCounts is the ranking's own tie-break histogram, ten
// counts in ascending score order — index 0 is score 1, index 9 is score 10.
export type RecapSeasonRankingDto = {
  year: number
  season: string
  scoredCount: number
  weightedScore: number
  postersByScore: RecapRankingScorePostersDto[]
  scoreCounts: number[]
}

export type RecapYearRankingDto = {
  year: number
  scoredCount: number
  weightedScore: number
  postersByScore: RecapRankingScorePostersDto[]
  scoreCounts: number[]
}

// One ranked season or year, largest time watched first — `season` is null
// at the year level (design.md decision 7). Unlike the score rankings, a
// group need not hold any scored anime to appear here, only watched ones.
// topPosters is always empty at the season level; at the year level it
// carries the leader's posters and is empty below rank one.
export type RecapTimeRankingDto = {
  year: number
  season: string | null
  timeSpentSeconds: number
  episodesWatched: number
  topPosters: RecapRankingPosterDto[]
}

// One genre or studio of a counted set (taste-stats, add-genre-and-studio-stats
// design.md D9). countRank is its 1-based place in the most-watched order, which
// holds every one; scoreRank its place in the highest-rated order, which holds
// only those with a scored anime, so it is null for the rest. Both lists are
// shipped once with both ranks, and a tab orders them by sorting on the rank
// alone: the client never re-derives a tie-break. weightedScore is the server's
// Bayesian score rounded for display, null when nothing in it is scored. Posters
// are up to three of its anime in my ranking's order.
export type TasteGenreDto = {
  name: string
  animeCount: number
  scoredCount: number
  weightedScore: number | null
  countRank: number
  scoreRank: number | null
  posters: RecapRankingPosterDto[]
}

export type TasteStudioDto = TasteGenreDto

// A hidden gem: an anime I scored 8 or higher outside MyAnimeList's 1,000 most
// popular. popularityRank is MyAnimeList's own rank for it, shown in full.
export type TasteGemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number
  popularityRank: number
}

// A pair or trio of genres carried together, named alphabetically.
export type TasteComboDto = {
  genres: string[]
  animeCount: number
}

// One category of a split: a demographic's name, a source key as MyAnimeList
// stores it, a decade like "2010s", or "other" for the categories merged after
// the fourth. values are the raw keys it covers, in the form the matching my-list
// filter takes: a named category its own key, "other" every key it merged.
export type TasteSplitDto = {
  label: string
  count: number
  values: string[]
}

// An anime a profile watching day names: what its row is titled and pictured with.
// RecapRowDto has these fields too, so the watching days overlay takes either.
export type WatchingDayItemDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
}

// One local calendar year's watching days across the whole list (taste-stats "A
// year's watching days across my whole list").
export type ProfileWatchingYearDto = {
  year: number
  watchingDays: RecapWatchingDaysDto
}

// GET /api/profile/watching-days: every year holding a watching day, oldest first,
// and each anime those days name, once. Both lists are empty when no year holds one.
export type ProfileWatchingDaysDto = {
  years: ProfileWatchingYearDto[]
  items: WatchingDayItemDto[]
}

// GET /api/profile/taste (add-genre-and-studio-stats design.md D9): everything
// the profile's Hidden gems, Top genres, Top studios, Favourite combos and the
// three split boxes draw. A separate read, like Top series, so the profile's
// first paint does not wait on it. Its studios are the rows a studio page's Top
// studios overlay reads, my time on each included (add-studio-pages design.md D12).
export type TasteSectionDto = {
  genres: TasteGenreDto[]
  studios: StudioRankingRowDto[]
  pairs: TasteComboDto[]
  trios: TasteComboDto[]
  demographics: TasteSplitDto[]
  sources: TasteSplitDto[]
  eras: TasteSplitDto[]
  hiddenGems: TasteGemDto[]
}

// GET /api/studios/page?name= (add-studio-pages design.md D3), mirroring backend
// Services/Studios/StudioPageDto.cs: every stored anime crediting the studio, in no
// particular order (the page sorts and derives its sections itself, after its Hide
// NSFW filter), and my figures for the studio, read over the profile's counted set
// so they are its row in the profile's Top studios.
export type StudioPageDto = {
  name: string
  anime: StudioAnimeDto[]
  mine: StudioMineDto
}

// One stored anime the studio is credited on. `studios` is every studio it credits
// (for Works often with); `isHentai` is true only for a stored Rx rating; `airedFrom`
// is an ISO day; `entry` is null for an anime outside my list.
export type StudioAnimeDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  airingStatus: string | null
  airedFrom: string | null
  totalEpisodes: number | null
  malScore: number | null
  popularityRank: number | null
  isHentai: boolean
  studios: string[]
  entry: StudioEntryDto | null
}

// My entry for the anime. `myRank` is its place in my ranking, for the My score
// sort's ties; null when the ranking doesn't hold it.
export type StudioEntryDto = {
  status: WatchStatus
  myScore: number | null
  episodesWatched: number
  rewatchCount: number
  myRank: number | null
}

// My figures for the studio: how many of its anime I watched (not Plan to watch) and
// scored, my mean and MyAnimeList's mean over the same scored anime (`malMeanSettled`:
// every one of those is Completed, Dropped or Rewatching), its places in Top studios'
// two orders out of how many studios each holds (null when none of its anime is
// counted), the seconds I spent on its anime, as the profile's Days counts them, and
// its place in the Time spent order out of `timedStudioCount` (null with no time).
export type StudioMineDto = {
  watchedCount: number
  scoredCount: number
  meanScore: number | null
  malMean: number | null
  malMeanSettled: boolean
  countRank: number | null
  scoreRank: number | null
  weightedScore: number | null
  studioCount: number
  ratedStudioCount: number
  watchedSeconds: number
  timeRank: number | null
  timedStudioCount: number
}

// GET /api/studios/ranking (add-studio-pages design.md D12), mirroring backend
// StudioRankingDto: every studio of the profile's Top studios in its Most watched order,
// each with the profile's row figures and posters, the seconds I spent on its anime and
// its place in the Time spent order (null with no time). Read when a studio page's Top
// studios overlay is about to open; the profile's taste read ships the same rows.
export type StudioRankingDto = {
  studios: StudioRankingRowDto[]
}

export type StudioRankingRowDto = TasteStudioDto & {
  watchedSeconds: number
  timeRank: number | null
}

// One run of consecutive episodes of an anime watched on one day: from..to.
export type RecapEpisodeRunDto = {
  from: number
  to: number
}

// One anime of a watching day. Titles and pictures are not repeated here: every
// anime belongs to the recap's counted set, so the client looks it up in
// RecapDto.items by animeId.
export type RecapDayAnimeDto = {
  animeId: number
  episodes: number
  runs: RecapEpisodeRunDto[]
  finished: boolean
}

// A local day with at least one positive episode increase. date is an ISO day;
// anime is in the day's order.
export type RecapWatchingDayDto = {
  date: string
  episodes: number
  anime: RecapDayAnimeDto[]
}

export type RecapStreakDto = {
  days: number
  start: string
  end: string
}

// isoWeekday is 1 (Monday) to 7 (Sunday).
export type RecapWeekdayDto = {
  isoWeekday: number
  episodes: number
  sharePercent: number
}

export type RecapBingeDto = {
  animeId: number
  episodes: number
  date: string
}

// A period's watching days and the figures read from them (taste-stats "A period's
// watching days"). days is every watching day in date order; topDays the dates of
// up to ten, biggest first, whose first is the biggest day.
export type RecapWatchingDaysDto = {
  days: RecapWatchingDayDto[]
  topDays: string[]
  daysWatched: number
  episodesPerDay: number
  longestStreak: RecapStreakDto
  busiestWeekday: RecapWeekdayDto
  biggestBinge: RecapBingeDto
}

// The recap's biggest day: the local calendar day with the most episodes watched
// across the period's anime. date is an ISO day ("2026-09-15").
export type RecapBiggestDayDto = {
  date: string
  episodes: number
  posters: RecapRankingPosterDto[]
}

// The recap's highlights row (list-recaps "Recap highlights row"). genres is
// every genre of the period in most-watched order and studios every studio with
// a scored anime in highest-rated order: the cards read the first of each, and
// the lists they open read the lot. hiddenGem, biggestDay and watchingDays are null
// when the period has none.
export type RecapHighlightsDto = {
  genres: TasteGenreDto[]
  studios: TasteStudioDto[]
  hiddenGem: TasteGemDto | null
  biggestDay: RecapBiggestDayDto | null
  watchingDays: RecapWatchingDaysDto | null
}

// filter echoes what the server actually used — always 'aired' for a season
// recap. watchedCount/airedCount are this period's counts under *both*
// filters, letting the recap page render/disable the toggle without a
// second call (design.md decision 2).
export type RecapDto = {
  mode: RecapMode
  startYear: number
  endYear: number
  season: string | null
  filter: RecapTimeFilter
  watchedCount: number
  airedCount: number
  stats: RecapStatsDto
  items: RecapRowDto[]
  seasonRanking: RecapSeasonRankingDto[]
  yearRanking: RecapYearRankingDto[]
  seasonTimeRanking: RecapTimeRankingDto[]
  yearTimeRanking: RecapTimeRankingDto[]
  highlights: RecapHighlightsDto
}

export type RecapYearAvailabilityDto = {
  year: number
  watchedCount: number
  airedCount: number
}

export type RecapSeasonAvailabilityDto = {
  year: number
  season: string
  count: number
}

// Whole-list summary backing the recap picker (design.md decision 2) — the
// picker sums Years across a candidate range itself rather than asking the
// server to.
export type RecapAvailabilityDto = {
  years: RecapYearAvailabilityDto[]
  seasons: RecapSeasonAvailabilityDto[]
}

// device-transfer import (04): mirrors backend TransferImportStatusSnapshot
// and TransferImportReport (design.md D1/D13). deviceName/exportedAt name the
// file the current or most recent run is for; report/error are that run's
// outcome, whichever phase it ended in. finishedAt is when the run ended (null
// until it has) and names the run for a close; dismissed is true once the
// outcome has been closed, for every browser (simplify-settings-and-first-
// fetch-states D3).
export type TransferImportPhase = 'NotStarted' | 'Running' | 'Complete' | 'Failed'

export type TransferReportAnimeDto = {
  animeId: number
  title: string
  englishTitle: string | null
}

export type TransferImportFailureSubject = 'Anime' | 'Series'

// What could not be applied, as a category to group by; `what` keeps the
// human wording (simplify-settings-and-first-fetch-states D4).
export type TransferImportFailureKind =
  | 'ChosenPicture'
  | 'SeriesTitle'
  | 'SeriesPicture'
  | 'EditHistory'
  | 'Ranking'

// title is null when this device never learned it (design.md D13 "Neither
// stored: no title").
export type TransferImportFailureDto = {
  subject: TransferImportFailureSubject
  id: number
  title: string | null
  englishTitle: string | null
  what: string
  kind: TransferImportFailureKind
  reason: string
}

export type TransferImportReportDto = {
  rankingAdded: TransferReportAnimeDto[]
  rankingRemoved: TransferReportAnimeDto[]
  fetched: TransferReportAnimeDto[]
  failures: TransferImportFailureDto[]
}

export type TransferImportStatusDto = {
  phase: TransferImportPhase
  done: number
  total: number
  deviceName: string | null
  exportedAt: string | null
  report: TransferImportReportDto | null
  error: string | null
  finishedAt: string | null
  dismissed: boolean
}

// The games (add-games-higher-or-lower design.md D3): mirrors the backend's
// GameSettings, GamePoolDto and HigherOrLowerDtos. Enums travel by name, like
// every enum here.
export type GameListScope = 'All' | 'OnlyMyList' | 'NotOnMyList'

// What a game plays with. `mediaTypes` null means every type; the same shape is
// the body of Start and, spread into query parameters, the pool count's query.
export type GameSettings = {
  yearFrom: number | null
  yearTo: number | null
  mediaTypes: string[] | null
  list: GameListScope
  hideHentai: boolean
}

// One anime on the table. `score` is null until a pick has revealed it: always
// for the right card, and for the left card in round 1. A hidden score is never
// in a response at all.
export type HigherOrLowerCardDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  year: number | null
  inMyList: boolean
  score: number | null
}

export type HigherOrLowerGameDto = {
  id: number
  round: number
  streak: number
  left: HigherOrLowerCardDto
  right: HigherOrLowerCardDto
}

export type HigherOrLowerStateDto = {
  game: HigherOrLowerGameDto | null
  // The years the eligible anime cover; null when there are none.
  years: { min: number; max: number } | null
  // Two posters of popular anime for the Games tile and the setup screen. They
  // carry no score. Fewer than two on a nearly empty database.
  pictures: string[]
}

// How many anime some settings leave, and whether that is enough to play; each
// game says what is enough.
export type GamePoolDto = {
  count: number
  playable: boolean
}

export type HigherOrLowerEnd = 'Wrong' | 'Cleared'

// The verdict on one pick and, unless the game ended, the whole next round.
// The scores are those the pick was judged on. `milestoneLevel` is the streak's
// place in the milestone sequence when it has just reached one.
export type HigherOrLowerPickDto = {
  correct: boolean
  leftScore: number
  rightScore: number
  streak: number
  milestoneLevel: number | null
  end: HigherOrLowerEnd | null
  next: HigherOrLowerGameDto | null
}

export type HigherOrLowerEndDto = {
  streak: number
}

// This or That (add-this-or-that-ranking design.md D5): mirrors the backend's
// ThisOrThatDtos. A ranking of one score runs on the server, so each call returns
// the score's state as it now stands.

// One tab: a score with at least two hand-orderable anime, how many, the most
// picks a ranking of them can take, and whether one is in progress.
export type ThisOrThatScoreSummaryDto = {
  score: number
  count: number
  maxPicks: number
  inProgress: boolean
}

export type ThisOrThatScoresDto = {
  scores: ThisOrThatScoreSummaryDto[]
}

// One anime on a card. It carries no score of any kind.
export type ThisOrThatCardDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  year: number | null
}

// The two cards as laid out: the anime being placed is on the same side for every
// pick of its placement.
export type ThisOrThatPairDto = {
  left: ThisOrThatCardDto
  right: ThisOrThatCardDto
}

// Positions are 1-based; previousPosition is the anime's place in the score's
// hand-ordered order when the result was read.
export type ThisOrThatResultRowDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  position: number
  previousPosition: number
}

// A ranking in progress. Exactly one of `pair` and `result` is set. The upcoming
// pictures are those the next pair could hold whichever way the pick goes.
export type ThisOrThatRunStateDto = {
  version: number
  placed: number
  total: number
  picksMade: number
  picksLeftAtMost: number
  canUndo: boolean
  pair: ThisOrThatPairDto | null
  result: ThisOrThatResultRowDto[] | null
  upcomingPictureUrls: string[]
}

export type ThisOrThatScoreStateDto = {
  score: number
  count: number
  maxPicks: number
  run: ThisOrThatRunStateDto | null
}

// Guess the Anime (add-guess-the-anime design.md D3): mirrors the backend's
// GuessTheAnimeDtos. The answer is in no response until the game has ended.

// From the answer's side: `AnswerHigher` means the answer's number is higher than
// the guess's, so the arrow points up.
export type GuessCompared = 'Same' | 'AnswerHigher' | 'AnswerLower'

// A numeric stat of a guess: year, episode count or MAL score. `value` is null
// when it isn't known, and `compared` is null whenever the two numbers can't be
// compared (unknown on the guess or on the answer), so an unknown is never green
// and never has an arrow.
export type GuessNumberDto = {
  value: number | null
  compared: GuessCompared | null
}

// A one-valued text stat: season (lower case, as the Season page's) or type.
export type GuessTextDto = {
  value: string | null
  same: boolean
}

// One genre or studio, and whether the answer has it too.
export type GuessTagDto = {
  name: string
  same: boolean
}

export type GuessTheAnimeRowDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  year: GuessNumberDto
  season: GuessTextDto
  genres: GuessTagDto[]
  episodes: GuessNumberDto
  studios: GuessTagDto[]
  mediaType: GuessTextDto
  score: GuessNumberDto
}

// The answer once a game has ended: its row, every stat the same, and whether it
// is on my list.
export type GuessTheAnimeAnswerDto = {
  row: GuessTheAnimeRowDto
  inMyList: boolean
}

export type GuessTheAnimeGameDto = {
  id: number
  maxGuesses: number
  rows: GuessTheAnimeRowDto[]
}

export type GuessTheAnimeStateDto = {
  game: GuessTheAnimeGameDto | null
  // The years the eligible anime cover; null when there are none.
  years: { min: number; max: number } | null
  // Two posters of popular anime for the Games tile and the setup screen, never
  // the answer's.
  pictures: string[]
}

// Why a game ended with a guess: it was the answer, or the tenth and wrong.
export type GuessTheAnimeEnd = 'Guessed' | 'OutOfGuesses'

// The row of one guess and, when it ended the game, how, with the answer. On a win
// the answer's row is the guess's own.
export type GuessTheAnimeGuessDto = {
  row: GuessTheAnimeRowDto
  end: GuessTheAnimeEnd | null
  answer: GuessTheAnimeAnswerDto | null
}

export type GuessTheAnimeEndDto = {
  answer: GuessTheAnimeAnswerDto
}

// Guess the Opening/Ending (add-anime-themes-and-guess-the-theme design.md D7):
// mirrors the backend's GuessTheThemeDtos. Until a song is revealed nothing in a
// response names it or its anime, not even an id: the anime, title, label, picture
// and video exist only in a reveal.
export type GameThemeChoice = 'All' | 'Openings' | 'Endings'

// What the game plays with: the shared settings and which themes are drawn. The
// same shape is the body of Start and, spread into query parameters, the pool
// count's query.
export type GuessTheThemeSettings = GameSettings & { themes: GameThemeChoice }

// Listening: a length is being guessed. Revealed: the song has been guessed and its
// reveal is on screen, waiting for Next song.
export type GuessTheThemePhase = 'Listening' | 'Revealed'

// An anime guessed wrong this round. Only a stored anime has one; a guess of one
// the app hasn't stored keeps just its id (in `guessedIds`).
export type GuessTheThemeCardDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
}

// What a song was. `heardSeconds` is the length it was guessed at, and null when
// it wasn't (a loss, or giving up).
export type GuessTheThemeRevealDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  kind: AnimeThemeKind
  label: string
  songTitle: string | null
  artists: string[]
  videoUrl: string
  inMyList: boolean
  heardSeconds: number | null
  // The app's own address for the video, which starts at once from what has been read
  // ahead; `videoUrl` is the file itself, for when that can't be played.
  playUrl: string
}

// A game in progress. `move` is the number every move sends back. `lengths` is the
// ladder, in seconds, sent so it lives in one place. `round` names the song in the
// clip's address and is shown nowhere. `reveal` is set only in the Revealed phase,
// and `nextRound` is the song already drawn for after the one being played, a number
// to load its audio by and nothing more: null where no further song could be drawn.
export type GuessTheThemeGameDto = {
  id: number
  move: number
  lengths: number[]
  round: number
  step: number
  phase: GuessTheThemePhase
  reveal: GuessTheThemeRevealDto | null
  nextRound: number | null
  guessedIds: number[]
  guessed: GuessTheThemeCardDto[]
}

export type GuessTheThemeStateDto = {
  game: GuessTheThemeGameDto | null
  // The years the eligible anime cover; null when there are none.
  years: { min: number; max: number } | null
  // Two posters of popular anime for the Games tile and the setup screen, never
  // the anime of a song in play.
  pictures: string[]
  // Whether a catalogue refresh has ever finished: before that, the setup screen
  // says the songs are on their way and not that there are too few anime.
  catalogueReady: boolean
}

// Wrong and Skipped go on to the next length. Right goes on to a reveal. Lost is a
// wrong guess or a skip at the last length. Cleared is a right guess, or a
// replacement, with no song left to draw.
export type GuessTheThemeOutcome = 'Wrong' | 'Skipped' | 'Right' | 'Lost' | 'Cleared'

// What a guess or a skip did. `game` is the game after it where it goes on, and
// null where it has ended. `reveal` is set only where the game has ended (Lost,
// Cleared): after a right guess the reveal is inside `game`.
export type GuessTheThemeMoveDto = {
  outcome: GuessTheThemeOutcome
  game: GuessTheThemeGameDto | null
  reveal: GuessTheThemeRevealDto | null
}

// The answer when the game was ended during a round, and null during a reveal,
// where it is already on screen.
export type GuessTheThemeEndDto = {
  reveal: GuessTheThemeRevealDto | null
}

// A replaced song: the game on the new song, or Cleared with no game where no
// other song could be drawn.
export type GuessTheThemeReplaceDto = {
  outcome: 'Cleared' | null
  game: GuessTheThemeGameDto | null
}

// Timeline (add-timeline-game design.md D8): mirrors the backend's TimelineDtos.
// Nothing about when any of the five started is in a response until the check:
// a card in play carries no date, and its titles have lost a year in brackets at
// their end (design.md D6).
export type TimelineCardDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
}

// A game in progress: its five cards in the order they were dealt. How they've been
// arranged since lives in this browser (timelineArrangement.ts).
export type TimelineGameDto = {
  id: number
  cards: TimelineCardDto[]
}

export type TimelineStateDto = {
  game: TimelineGameDto | null
  // The years the eligible anime cover; null when there are none.
  years: { min: number; max: number } | null
  // Two posters of popular anime for the Games tile and the setup screen. They
  // carry no date. Fewer than two on a nearly empty database.
  pictures: string[]
}

// One card of a checked game, with its full titles. `month` is 1 to 12. `year` and
// `month` are null only for an anime whose start date went after it was dealt,
// which sorts last.
export type TimelineCheckedCardDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  mediaType: string | null
  year: number | null
  month: number | null
  inMyList: boolean
  rightPlace: boolean
}

// A checked game (design.md D7): how many cards were in the right place, the order
// that was checked, and the cards in the real order, earliest first.
export type TimelineCheckDto = {
  rightPlaces: number
  placed: number[]
  cards: TimelineCheckedCardDto[]
}

// One year that has a Wrapped, with the number of anime its period holds.
export type WrappedYearDto = {
  year: number
  count: number
}

// What a year's Wrapped tells, apart from how it looks (redesign-wrapped-data design.md D2):
// mirrors the backend's WrappedStoryDto, whose JSON names
// backend/AnimeTracker.Api.Tests/Controllers/WrappedControllerTests pins. `anime` holds every
// anime of the period and every one a part names, each once, and the parts name theirs by id
// alone. A part whose own rule finds nothing is null or empty, never there with a zero.
// Every count is the true one, while the anime beside it leave out the year's top show,
// which only `topShow` and `topFive` name. Days are ISO days.
export type WrappedStoryDto = {
  year: number
  start: string
  end: string
  animeCount: number
  anime: WrappedStoryAnimeDto[]
  // Most time first.
  byTime: { animeId: number; seconds: number }[]
  // Films count in the time and not in the episodes.
  hours: { seconds: number; episodes: number; films: number } | null
  months: WrappedStoryMonthsDto | null
  topSeries: WrappedStorySeriesDto | null
  watchingDays: WrappedStoryWatchingDaysDto | null
  busiestDay: WrappedStoryBusiestDayDto | null
  streak: WrappedStoryStreakDto | null
  // `animeIds` stand in an order that gives nothing away; `frontIds` may stand before them.
  genre: { name: string; count: number; animeIds: number[]; frontIds: number[] } | null
  studio: { name: string; count: number; animeIds: number[] } | null
  take: { animeId: number; myScore: number; malScore: number } | null
  // Winter to fall.
  seasons: { season: RecapSeasonName; animeId: number }[]
  genreFavourites: { genres: string[]; animeId: number }[]
  rewatched: { count: number; anime: { animeId: number; times: number | null }[] } | null
  movie: { animeId: number } | null
  topShow: { animeId: number; won: WrappedStoryWonDto } | null
  topFive: number[]
  // How many TMDB picture sets it could use that were never fetched: `fetchWrappedPictures`
  // gets them, and the story read again has them.
  picturesToFetch: number
}

// `rank` is null for an anime I never scored. `isAnswer` marks one that answers a part of the
// story, so that where it only decorates it can be shown in one of its `otherPictures`.
// `show` is where its landscapes come from, the same for every season of one show.
// `landscapes` come best first, each as TMDB's full-size file. `songs` are its openings, then
// its endings.
export type WrappedStoryAnimeDto = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number | null
  rank: number | null
  isAnswer: boolean
  otherPictures: string[]
  show: string | null
  landscapes: { url: string; width: number }[]
  songs: WrappedStorySongDto[]
}

// Played by the browser straight from AnimeThemes' audio host.
export type WrappedStorySongDto = {
  themeId: number
  kind: AnimeThemeKind
  label: string
  songTitle: string | null
  artists: string[]
  audioUrl: string
}

// The thirteen months the period touches, December to December. `biggestEpisodes` is null
// where the activity log doesn't cover the biggest one. A year with one finished anime has no
// `last`.
export type WrappedStoryMonthsDto = {
  months: { year: number; month: number; animeIds: number[] }[]
  biggestIndex: number
  biggestEpisodes: number | null
  first: { animeId: number; date: string } | null
  last: { animeId: number; date: string } | null
}

// `namesakeId` is the anime the series is named after, or the one with the most time.
export type WrappedStorySeriesDto = {
  title: string
  englishTitle: string | null
  seconds: number
  episodes: number
  count: number
  animeIds: number[]
  namesakeId: number
}

// `isoWeekday` is the busiest one, 1 (Monday) to 7 (Sunday).
export type WrappedStoryWatchingDaysDto = {
  count: number
  episodes: number
  perDay: number
  isoWeekday: number
  weekdayEpisodes: number
  days: { date: string; episodes: number }[]
}

export type WrappedStoryBusiestDayDto = {
  date: string
  episodes: number
  minutes: number
  count: number
  anime: { animeId: number; episodes: number; minutes: number }[]
}

export type WrappedStoryStreakDto = {
  start: string
  end: string
  episodes: number
  days: { date: string; episodes: number }[]
  animeIds: number[]
  binge: { date: string; animeId: number; episodes: number } | null
}

// What else the top show won, named here because no part told before it may.
export type WrappedStoryWonDto = {
  movie: boolean
  genres: string[]
  season: RecapSeasonName | null
  take: boolean
  series: boolean
  times: number | null
}
