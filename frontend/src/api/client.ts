import type {
  ActivityDeletionResultDto,
  ActivityHistoryItemDto,
  AiringWeekDto,
  AnimeDetailDto,
  AnimeRankingResponseDto,
  AnimeSearchResult,
  AnimeTmdbPicturesDto,
  AnimeUpdateDto,
  AppStatusDto,
  AppStatusSeenRequest,
  AppTimeDto,
  CompareAnimeDto,
  CompareAnimeLookupDto,
  CompareMalListDto,
  EntryResumeDto,
  GamePoolDto,
  GameSettings,
  GuessTheAnimeEndDto,
  GuessTheAnimeGameDto,
  GuessTheAnimeGuessDto,
  GuessTheAnimeStateDto,
  GuessTheThemeEndDto,
  GuessTheThemeGameDto,
  GuessTheThemeMoveDto,
  GuessTheThemeReplaceDto,
  GuessTheThemeSettings,
  GuessTheThemeStateDto,
  HealthStatus,
  HeldChangeDecisionDto,
  HeldChangeDto,
  HeldDecisionJobDto,
  HigherOrLowerEndDto,
  HigherOrLowerGameDto,
  HigherOrLowerPickDto,
  HigherOrLowerStateDto,
  JobStatusDto,
  MainDashboardDto,
  MyRankDto,
  MyListItemDto,
  PendingReconciliationDiffDto,
  ProfileDto,
  ProfileWatchingDaysDto,
  RecapAvailabilityDto,
  RecapDto,
  RecapQuery,
  RewatchedSectionDto,
  RewatchFinishedQuestionDto,
  RewatchedSeriesSectionDto,
  ScoreHistoryDto,
  SearchPageDto,
  SeasonBoundsDto,
  SeasonPageDto,
  SeasonRefreshResultDto,
  SeriesDto,
  SeriesListDto,
  SeriesLookupResult,
  SeriesTmdbPicturesDto,
  SetupStatusDto,
  StudioPageDto,
  StudioSearchResultDto,
  StudioRankingDto,
  TasteSectionDto,
  ThemeSearchResponseDto,
  ThisOrThatScoresDto,
  ThisOrThatScoreStateDto,
  TimelineCheckDto,
  TimelineGameDto,
  TimelineStateDto,
  TimeSpentSeriesSectionDto,
  TopAnimeItemDto,
  TopAnimeMediaType,
  TopAnimeRankingType,
  TopAnimeRefreshResultDto,
  TopAnimeSectionDto,
  TopSeriesSectionDto,
  TransferImportStatusDto,
  UserAnimeEntryDto,
  UserAnimeEntryEditRequest,
  WrappedStoryDto,
  WrappedYearDto,
  YearPageDto,
  YearRefreshResultDto,
} from './types.ts'
import { reportReachable, reportUnreachable } from './connectionStatus.ts'
import { notifyRankingChanged } from './rankingChanges.ts'

// GETs in flight, keyed by URL: a GET issued while an identical one is still
// outstanding joins it instead of opening a second request (kills React
// StrictMode's double-mount fetch, double-mounts, and rapid re-navigation
// duplicates in one place, for every page). Mutations are never collapsed —
// two identical in-flight PATCHes are two intended edits. The map stores the
// shared *Response* promise, not its parsed body, since fetchRaw is also used
// directly by callers that branch on res.status before parsing; every
// consumer (including the request that started it) reads its own res.clone(),
// since a Response body can only be consumed once. The entry is deleted as
// soon as the request settles, so nothing is cached: a read issued after the
// previous one completed is a fresh request.
const inFlightGets = new Map<string, Promise<Response>>()

// `joinInFlight: false` opts one GET out of the above: it always opens its own request,
// and is not offered to others to join. For a read that follows a write and must see
// it (the rank badges' reads after a save), since joining a read that began before
// the write would hand back an answer from before it.
async function fetchRaw(input: string, init?: RequestInit, joinInFlight = true): Promise<Response> {
  const isGet = !init?.method || init.method.toUpperCase() === 'GET'
  if (!isGet || !joinInFlight) return performFetch(input, init)

  const existing = inFlightGets.get(input)
  if (existing) return (await existing).clone()

  const promise = performFetch(input, init)
  inFlightGets.set(input, promise)
  try {
    return (await promise).clone()
  } finally {
    inFlightGets.delete(input)
  }
}

// A response of any kind below 500 proves the backend answered, so it counts
// as reachable even when it's an error the caller will go on to throw for
// (404, 400, 401, ...) — those are ordinary application outcomes, not an outage.
// Runs at most once per de-duplicated group, so reachability is reported once
// per real network attempt, not once per joined caller.
async function performFetch(input: string, init?: RequestInit): Promise<Response> {
  let res: Response
  try {
    const isGet = !init?.method || init.method.toUpperCase() === 'GET'
    if (isGet) {
      res = await fetch(input, init)
    } else {
      // Added here, not at call sites: performFetch is the single line that
      // actually calls fetch, so this is impossible to bypass by construction
      // (add-csrf-header-middleware design.md D8). new Headers(...) merges
      // rather than overwrites, so a caller's own Content-Type survives. The
      // name must stay hyphenated — nginx drops request headers containing
      // underscores unless `underscores_in_headers on` (design.md D9).
      const headers = new Headers(init?.headers)
      headers.set('X-Requested-With', 'BetterMAL')
      res = await fetch(input, { ...init, headers })
    }
  } catch (err) {
    // A request the page cancelled itself, such as a search the next keystroke
    // superseded, never failed to reach the backend.
    if (!(err instanceof DOMException && err.name === 'AbortError')) reportUnreachable()
    throw err
  }
  if (res.status >= 500 && !answeredByTheApp(res)) reportUnreachable()
  else reportReachable()
  return res
}

// A 502 whose body is the app's own `{ "error": ... }` JSON is the backend
// answering that a call it made to MyAnimeList failed (Guess the Anime's start
// and guess), or to AnimeThemes (Guess the Opening/Ending's clip and replace),
// not the backend being down: a proxy in front of a dead backend answers 502 in
// HTML. Every other 5xx still counts as an outage (connection-status).
function answeredByTheApp(res: Response): boolean {
  return res.status === 502 && (res.headers.get('Content-Type') ?? '').includes('application/json')
}

// Thrown by fetchJson/fetchVoid on a non-ok response, carrying the `{ "error"
// ... }` body's message when the response had one (action-failure-notices
// design D5). `message` falls back to the old "<url> responded with
// <status>" text, so anything that only reads err.message keeps working, and
// every existing `catch` that ignores the value entirely is unaffected.
export class ApiError extends Error {
  status: number
  reason: string | null

  constructor(input: string, status: number, reason: string | null) {
    super(reason ?? `${input} responded with ${status}`)
    this.status = status
    this.reason = reason
  }
}

// What updateEntry throws for an edit that takes a rewatch to its last episode in a
// rush: nothing was saved, and the same edit has to come again with whether I
// finished it (context/CompletionPromptContext.tsx asks me).
export class RewatchFinishedQuestion extends ApiError {
  askedAt: string

  constructor(input: string, body: RewatchFinishedQuestionDto) {
    super(input, 409, body.error)
    this.askedAt = body.askedAt
  }
}

async function readErrorReason(res: Response): Promise<string | null> {
  const text = await res.text()
  if (!text) return null
  try {
    const body = JSON.parse(text) as { error?: unknown }
    return typeof body.error === 'string' && body.error.length > 0 ? body.error : null
  } catch {
    return null
  }
}

async function fetchJson<T>(input: string, init?: RequestInit, joinInFlight = true): Promise<T> {
  const res = await fetchRaw(input, init, joinInFlight)
  if (!res.ok) throw new ApiError(input, res.status, await readErrorReason(res))
  return res.json() as Promise<T>
}

async function fetchVoid(input: string, init?: RequestInit): Promise<void> {
  const res = await fetchRaw(input, init)
  if (!res.ok) throw new ApiError(input, res.status, await readErrorReason(res))
}

// The first-run setup's whole state (first-run-setup design.md D17): the gate
// App.tsx reads, the setup screen's 1 s poll, and Settings' Library data entry.
// Answered while setup runs (the backend's API gate allow-lists it), and cheap:
// it makes no outside call.
export function getSetupStatus(): Promise<SetupStatusDto> {
  return fetchJson<SetupStatusDto>('/api/setup/status')
}

// Retry now (first-run-setup "Retry now"): makes every waiting anime and every
// paused queue due at once. Leaves a throttle wait alone, since the service asked
// for it.
export function retrySetupNow(): Promise<void> {
  return fetchVoid('/api/setup/retry-now', { method: 'POST' })
}

// Saves this browser's time zone while the app has none (add-time-zone-setting-and-fix-dates
// design.md D7). Answers with the time as it now stands, whichever browser saved it, and is let
// through while setup runs.
export function saveFirstTimeZone(zone: string): Promise<AppTimeDto> {
  return fetchJson<AppTimeDto>('/api/time-zone/first', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ zone }),
  })
}

// Sets the app's time zone, from now on or, with `allDays`, for past days too.
export function setTimeZone(zone: string, allDays: boolean): Promise<AppTimeDto> {
  return fetchJson<AppTimeDto>('/api/time-zone', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ zone, allDays }),
  })
}

// One cheap read of every job's state, the MyAnimeList connection state, the
// weekly check's last outcome, the sync group's figures, and the app's time
// (design.md D15 of report-jobs-and-lost-mal-connection, extended by
// navbar-settings-status-indicator design.md D1) — cheap enough for
// AppStatusContext to repeat every second while a job runs.
export function getAppStatus(): Promise<AppStatusDto> {
  return fetchJson<AppStatusDto>('/api/app-status')
}

// Reports one or more job outcomes, and/or the weekly check's, as seen
// (navbar-settings-status-indicator design.md D5) — same fetchVoid POST shape
// as markUpdatesSeen above. Called only from the Settings page (design.md D9).
export function reportOutcomesSeen(body: AppStatusSeenRequest): Promise<void> {
  return fetchVoid('/api/app-status/seen', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
}

// Touches neither the database nor MAL — a true "is the process up" probe.
// Goes through fetchJson like every other call, so its own success/failure
// is what reports recovery to connectionStatus; no separate reporting needed.
export function getHealth(): Promise<HealthStatus> {
  return fetchJson<HealthStatus>('/api/health')
}

// `stage: 'local'` requests the cache-only stage (`&stage=local`); `'full'`
// omits the param so the URL — and the de-duplication in fetchRaw above —
// matches today's merged call byte-for-byte. The options are Guess the Anime's
// (add-guess-the-anime design.md D7) and are off by default for the same reason:
// `series: false` leaves series rows out and `limit` asks for more than the
// navbar's five (the server clamps it to 15). With neither set the URL is the
// navbar's and Settings' exactly. `studios: true` (add-studio-pages design.md D9)
// asks for a matching studio in the first row; only the navbar's bar and the search
// page's bar ask, so Guess the Anime's and Settings' URLs stay as they were.
export function searchAnime(
  query: string,
  stage: 'local' | 'full',
  signal?: AbortSignal,
  options?: { series?: boolean; limit?: number; studios?: boolean },
): Promise<AnimeSearchResult[]> {
  const stageParam = stage === 'local' ? '&stage=local' : ''
  const seriesParam = options?.series === false ? '&series=false' : ''
  const limitParam = options?.limit === undefined ? '' : `&limit=${options.limit}`
  const studiosParam = options?.studios === true ? '&studios=true' : ''
  return fetchJson<AnimeSearchResult[]>(
    `/api/anime/search?q=${encodeURIComponent(query)}${stageParam}${seriesParam}${limitParam}${studiosParam}`,
    { signal },
  )
}

export function getSearchPage(
  query: string,
  params: { sort: string; offset: number; limit: number },
): Promise<SearchPageDto> {
  const search = new URLSearchParams({
    q: query,
    sort: params.sort,
    offset: String(params.offset),
    limit: String(params.limit),
  })
  return fetchJson<SearchPageDto>(`/api/anime/search/page?${search.toString()}`)
}

// The search page's OP/ED mode (improve-search-page, theme-search): songs of the
// stored catalogue matching a song title, an artist or an anime title, best first.
// The type-ahead asks for 5 and the results list for 200 (the server clamps to
// 1-200). It reads only what the app has stored, so it never reaches AnimeThemes or
// MyAnimeList. The signal lets the type-ahead drop a request the next keystroke, or a
// dismissal, supersedes.
export function searchThemes(query: string, limit: number, signal?: AbortSignal): Promise<ThemeSearchResponseDto> {
  return fetchJson<ThemeSearchResponseDto>(`/api/themes/search?q=${encodeURIComponent(query)}&limit=${limit}`, { signal })
}

// The search page's Studios mode (studio-search): stored studios whose name matches, best
// first, 5 for the type-ahead and 200 for the results (the server clamps to 1-200). It
// reads only what the app has stored. `hideHentai` passes over the posters of anime rated
// Rx; it never leaves a studio out or changes a count.
export function searchStudios(
  query: string,
  { limit, hideHentai, signal }: { limit: number; hideHentai: boolean; signal?: AbortSignal },
): Promise<StudioSearchResultDto[]> {
  const search = new URLSearchParams({ q: query, limit: String(limit), hideHentai: String(hideHentai) })
  return fetchJson<StudioSearchResultDto[]>(`/api/studios/search?${search.toString()}`, { signal })
}

// updateEntry, deleteEntry, putTopAnimeOrder, moveFavouriteAdjacent and
// saveThisOrThat each tell the rank badges and the Top anime page's My list that
// the ranking may have moved, once the save has succeeded (add-my-rank-badges
// design.md D6). Done here, in the client layer, so every caller — the app-root
// overlays included — is covered with no prop threading. A failed save changed
// nothing and tells no one.
// The server may ask before it saves, which throws RewatchFinishedQuestion.
export async function updateEntry(animeId: number, request: UserAnimeEntryEditRequest): Promise<UserAnimeEntryDto> {
  const url = `/api/anime/${animeId}/entry`
  const res = await fetchRaw(url, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  })
  if (res.status === 409) throw new RewatchFinishedQuestion(url, (await res.json()) as RewatchFinishedQuestionDto)
  if (!res.ok) throw new ApiError(url, res.status, await readErrorReason(res))
  const entry = (await res.json()) as UserAnimeEntryDto
  notifyRankingChanged()
  return entry
}

// Whether raising an entry's count makes it Watching or Rewatching. A stored-data
// read of the entry and the log: nothing written.
export function getEntryResume(animeId: number): Promise<EntryResumeDto> {
  return fetchJson<EntryResumeDto>(`/api/anime/${animeId}/entry/resume`)
}

export async function deleteEntry(animeId: number): Promise<void> {
  await fetchVoid(`/api/anime/${animeId}/entry`, { method: 'DELETE' })
  notifyRankingChanged()
}

export function getDashboard(): Promise<MainDashboardDto> {
  return fetchJson<MainDashboardDto>('/api/dashboard')
}

export function getUpdatesHistory(): Promise<AnimeUpdateDto[]> {
  return fetchJson<AnimeUpdateDto[]>('/api/updates/history')
}

export function getRecentUpdates(): Promise<AnimeUpdateDto[]> {
  return fetchJson<AnimeUpdateDto[]>('/api/updates/recent')
}

// `week` is any ISO date (yyyy-MM-dd) inside the desired week; omit for the
// current week.
export function getAiringWeek(week?: string): Promise<AiringWeekDto> {
  const query = week ? `?week=${encodeURIComponent(week)}` : ''
  return fetchJson<AiringWeekDto>(`/api/airing${query}`)
}

export function getSeasonPage(
  year: number,
  season: string,
  params: { hideHentai: boolean },
): Promise<SeasonPageDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<SeasonPageDto>(`/api/season/${year}/${season}?${query.toString()}`)
}

export function refreshSeason(year: number, season: string): Promise<SeasonRefreshResultDto> {
  return fetchJson<SeasonRefreshResultDto>(`/api/season/${year}/${season}/refresh`, { method: 'POST' })
}

export function getSeasonBounds(): Promise<SeasonBoundsDto> {
  return fetchJson<SeasonBoundsDto>('/api/season/bounds')
}

// Triggers the horizon probe (current season + 3) and returns the resulting
// bounds either way — never a 400, since it names no season itself.
// `onDemand` is for a URL addressing the probe's own target directly: it
// keeps the once-per-day gate but skips the last-month window (design D10a).
export function probeSeasonHorizon(onDemand: boolean): Promise<SeasonBoundsDto> {
  const query = onDemand ? '?onDemand=true' : ''
  return fetchJson<SeasonBoundsDto>(`/api/season/horizon/probe${query}`, { method: 'POST' })
}

export function getYearPage(
  year: number,
  params: { hideHentai: boolean },
): Promise<YearPageDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<YearPageDto>(`/api/year/${year}?${query.toString()}`)
}

export function refreshYear(year: number): Promise<YearRefreshResultDto> {
  return fetchJson<YearRefreshResultDto>(`/api/year/${year}/refresh`, { method: 'POST' })
}

export function getMyList(): Promise<MyListItemDto[]> {
  return fetchJson<MyListItemDto[]>('/api/my-list')
}

// The compare page's lookup (add-list-comparison design.md D9): which of a compared
// list's anime the app has stored, and what a card shows for each. The list's ids
// are all it sends. A POST although it only reads, since the ids can run past what
// a URL holds; it changes nothing on the server.
export function lookupCompareAnime(animeIds: number[]): Promise<CompareAnimeLookupDto> {
  return fetchJson<CompareAnimeLookupDto>('/api/compare/anime', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ animeIds }),
  })
}

// One anime of a compared list that the app has never stored, fetched from
// MyAnimeList with the fields a season listing stores (design D8), and stored. null
// when MyAnimeList has no such anime. Any other failure throws ApiError; MyAnimeList
// failing is a 502 carrying the reason, which leaves the app reachable.
export async function fetchCompareAnime(animeId: number): Promise<CompareAnimeDto | null> {
  const url = `/api/compare/anime/${animeId}/fetch`
  const res = await fetchRaw(url, { method: 'POST' })
  if (res.status === 404) return null
  if (!res.ok) throw new ApiError(url, res.status, await readErrorReason(res))
  return res.json() as Promise<CompareAnimeDto>
}

// Another MyAnimeList user's public list, which the server reads whole
// (compare-with-a-mal-user design.md D2). The name goes in the body, since an address
// ends up in a server's log. A list that can't be read throws ApiError, its reason the
// sentence the page shows. Cancelling `signal` stops the read on the server too.
export function fetchCompareMalList(userName: string, signal: AbortSignal): Promise<CompareMalListDto> {
  return fetchJson<CompareMalListDto>('/api/compare/mal-list', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ userName }),
    signal,
  })
}

// startYear doubles as "the year" for yearly/season modes; endYear is
// ignored for those. `filter` is sent only when the mode uses it — a season
// recap always selects on what aired regardless of what's passed.
export function getRecap(query: RecapQuery): Promise<RecapDto> {
  const params = new URLSearchParams({ mode: query.mode })
  if (query.mode === 'multiYear') {
    params.set('from', String(query.startYear))
    params.set('to', String(query.endYear))
  } else {
    params.set('year', String(query.startYear))
  }
  if (query.mode === 'season') {
    if (query.season) params.set('season', query.season)
  } else if (query.filter) {
    params.set('filter', query.filter)
  }
  return fetchJson<RecapDto>(`/api/recap?${params.toString()}`)
}

export function getRecapAvailability(): Promise<RecapAvailabilityDto> {
  return fetchJson<RecapAvailabilityDto>('/api/recap/availability')
}

// The app's score-visibility settings, as `useScoreVisibility` gives them: a year's Wrapped tells no
// score they hide.
export interface ScoreSettings {
  hidden: boolean
  alwaysShowCompletedScores: boolean
}

const scoreQuery = ({ hidden, alwaysShowCompletedScores }: ScoreSettings) =>
  `hideScores=${hidden}&showCompletedScores=${alwaysShowCompletedScores}`

// What a year's Wrapped tells (redesign-wrapped-data design.md D1), from my list as it stands and
// stored data alone. The server refuses a year outside the recap's own range, or whose Wrapped isn't
// available yet, with a 400. `afterPictures` is for the read that follows `fetchWrappedPictures`: it
// must see what that stored, so it never joins a read that began before it.
export function getWrappedStory(year: number, scores: ScoreSettings, afterPictures = false): Promise<WrappedStoryDto> {
  return fetchJson<WrappedStoryDto>(`/api/wrapped/${year}/story?${scoreQuery(scores)}`, undefined, !afterPictures)
}

// Fetches the TMDB pictures a year's Wrapped could use that were never fetched, and answers how
// many remain. Cancelling it stops the fetching and keeps what was stored by then.
export function fetchWrappedPictures(year: number, scores: ScoreSettings, signal: AbortSignal): Promise<{ remaining: number }> {
  return fetchJson<{ remaining: number }>(`/api/wrapped/${year}/pictures?${scoreQuery(scores)}`, { method: 'POST', signal })
}

// The years that have a Wrapped, oldest first, each with its anime count (design D3).
export function getWrappedYears(): Promise<WrappedYearDto[]> {
  return fetchJson<WrappedYearDto[]>('/api/wrapped/years')
}

export function getTopAnime(type: TopAnimeRankingType): Promise<TopAnimeItemDto[]> {
  const query = type === 'all' ? '' : `?type=${encodeURIComponent(type)}`
  return fetchJson<TopAnimeItemDto[]>(`/api/top-anime${query}`)
}

// My own ranking, whole, for the Top anime page's My list. Read again after every
// change to the ranking, so it never joins a read that began before the change.
export function getMyTopAnime(): Promise<TopAnimeItemDto[]> {
  return fetchJson<TopAnimeItemDto[]>('/api/top-anime/mine', undefined, false)
}

export function refreshTopAnime(type: TopAnimeRankingType): Promise<TopAnimeRefreshResultDto> {
  const query = type === 'all' ? '' : `?type=${encodeURIComponent(type)}`
  return fetchJson<TopAnimeRefreshResultDto>(`/api/top-anime/refresh${query}`, { method: 'POST' })
}

export function getProfile(): Promise<ProfileDto> {
  return fetchJson<ProfileDto>('/api/profile')
}

export function getActivityHistory(): Promise<ActivityHistoryItemDto[]> {
  return fetchJson<ActivityHistoryItemDto[]>('/api/profile/activity')
}

// Deletes the log records behind the ticked history rows, and answers with the
// history and Latest updates as they now stand (delete-edit-history-logs D4).
// A POST, since a DELETE with a body is handled unevenly.
export function deleteActivityLogs(logIds: string[]): Promise<ActivityDeletionResultDto> {
  return fetchJson<ActivityDeletionResultDto>('/api/profile/activity/delete', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ logIds }),
  })
}

export function getTopAnimeSection(mediaType: TopAnimeMediaType): Promise<TopAnimeSectionDto> {
  return fetchJson<TopAnimeSectionDto>(`/api/profile/top-anime?mediaType=${encodeURIComponent(mediaType)}`)
}

export function getRewatchedSection(mediaType: TopAnimeMediaType): Promise<RewatchedSectionDto> {
  return fetchJson<RewatchedSectionDto>(`/api/profile/rewatched?mediaType=${encodeURIComponent(mediaType)}`)
}

// Every eligible series with both its main-series averages in one payload;
// the basis toggle re-sorts/filters this same array client-side rather than
// refetching (design.md decision 4). Also schedules a bounded batch of
// background series builds server-side — invisible to this call.
export function getTopSeriesSection(): Promise<TopSeriesSectionDto> {
  return fetchJson<TopSeriesSectionDto>('/api/profile/top-series')
}

// Every series with above-zero total rewatch time, pre-ordered by that total
// descending then title (design.md D9) — "Most rewatched"'s Series scope.
// Unlike getTopSeriesSection, this does not trigger background series builds
// server-side; the profile page's Top series read already does.
export function getRewatchedSeriesSection(): Promise<RewatchedSeriesSectionDto> {
  return fetchJson<RewatchedSeriesSectionDto>('/api/profile/rewatched-series')
}

// Every series with above-zero total watch time — first viewings plus
// rewatches — pre-ordered by that total descending then title (design.md
// D8) — the "Most time spent" section. Like getRewatchedSeriesSection, this
// does not trigger background series builds server-side; the profile page's
// Top series read already does.
export function getTimeSpentSeriesSection(): Promise<TimeSpentSeriesSectionDto> {
  return fetchJson<TimeSpentSeriesSectionDto>('/api/profile/time-spent-series')
}

// Everything the profile's genre and studio sections draw (Hidden gems, Top
// genres, Top studios, Favourite combos, Demographic, Source and Era), computed
// server-side from stored data alone. Its own read so the profile's first paint
// does not wait on it (add-genre-and-studio-stats design.md D9).
export function getTasteSection(): Promise<TasteSectionDto> {
  return fetchJson<TasteSectionDto>('/api/profile/taste')
}

// The profile's watching days: every year with a watching day across the whole list,
// in one read, so stepping between years asks the server nothing
// (add-profile-watching-calendar design.md D5). Its own read, like the taste read.
export function getProfileWatchingDays(): Promise<ProfileWatchingDaysDto> {
  return fetchJson<ProfileWatchingDaysDto>('/api/profile/watching-days')
}

// A studio page's one read (add-studio-pages design.md D3): everything the app has
// stored that the studio made, with my figures for it. From stored data alone, so the
// page never waits on MyAnimeList or AniList. The name rides in the query, encoded,
// as the studio redirects' does.
export function getStudioPage(name: string): Promise<StudioPageDto> {
  return fetchJson<StudioPageDto>(`/api/studios/page?name=${encodeURIComponent(name)}`)
}

// The studio page's Top studios overlay (add-studio-pages design.md D12): every studio of
// Top studios with its three places and my time on it, read when the overlay opens.
export function getStudioRanking(): Promise<StudioRankingDto> {
  return fetchJson<StudioRankingDto>('/api/studios/ranking')
}

// The ranking editor's score selector plus one tier (design.md D7).
// Omitting `score` selects the highest non-empty score under the scope.
export function getRanking(mediaType: TopAnimeMediaType, score?: number): Promise<AnimeRankingResponseDto> {
  const params = new URLSearchParams({ mediaType })
  if (score !== undefined) params.set('score', String(score))
  return fetchJson<AnimeRankingResponseDto>(`/api/rankings?${params.toString()}`)
}

// Supersedes the old `/api/top-anime/order` (add-anime-ranking design.md
// D4/D7) — same payload and merge semantics, new home next to getRanking.
export async function putTopAnimeOrder(
  mediaType: TopAnimeMediaType,
  tiers: { score: number; animeIds: number[] }[],
): Promise<void> {
  await fetchVoid('/api/rankings/order', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ mediaType, tiers }),
  })
  notifyRankingChanged()
}

export function getAnimeDetail(animeId: number): Promise<AnimeDetailDto> {
  return fetchJson<AnimeDetailDto>(`/api/anime/${animeId}`)
}

// Where one anime stands in my ranking and how many anime it holds
// (add-my-rank-badges design.md D3). What the detail page's rank tile asks for
// after a change that can move the rank: only the rank, never the anime again.
export function getAnimeMyRank(animeId: number): Promise<MyRankDto> {
  // Never joins a rank read already in flight: when two saves land close together,
  // the later read must be its own request, or it would be handed the earlier read's
  // answer, from before the later save (add-my-rank-badges 7.4).
  return fetchJson<MyRankDto>(`/api/anime/${animeId}/my-rank`, undefined, false)
}

// The series twin: a series' place in the Series page's My average order and how
// many series hold a rank (design.md D4), for the series page's badge.
export function getSeriesMyRank(seriesId: number): Promise<MyRankDto> {
  return fetchJson<MyRankDto>(`/api/series/${seriesId}/my-rank`, undefined, false) // as getAnimeMyRank
}

// Stored-data reads of an anime's or a series' MAL score history: no MAL call,
// nothing written (add-score-history-graph design.md D6). The overlay asks
// only once the history may be shown, so a hidden one is never requested.
export function getAnimeScoreHistory(animeId: number): Promise<ScoreHistoryDto> {
  return fetchJson<ScoreHistoryDto>(`/api/anime/${animeId}/score-history`)
}

export function getSeriesScoreHistory(seriesId: number): Promise<ScoreHistoryDto> {
  return fetchJson<ScoreHistoryDto>(`/api/series/${seriesId}/score-history`)
}

// Fetches the episode dates an anime's history says it lacks (episodesPending), then
// answers with the whole history again (redesign-score-history design.md D7). A fetch
// that fails answers too, with what is stored and episodesPending still true.
export function refreshAnimeScoreHistory(animeId: number): Promise<ScoreHistoryDto> {
  return fetchJson<ScoreHistoryDto>(`/api/anime/${animeId}/score-history/refresh`, { method: 'POST' })
}

export function refreshAnime(animeId: number): Promise<void> {
  return fetchVoid(`/api/anime/${animeId}/refresh`, { method: 'POST' })
}

// keepalive lets the pagehide flush (updatesSeenStore.ts) survive the page
// going away, without fighting the controller's JSON [FromBody] the way
// navigator.sendBeacon's forced text/plain would.
export function markUpdatesSeen(ids: number[], options?: { keepalive?: boolean }): Promise<void> {
  return fetchVoid('/api/updates/seen', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ ids }),
    keepalive: options?.keepalive,
  })
}

// artwork-selection: picking MAL's own picture pins it as a choice; only
// the reset clears one. Both endpoints return the displayed value alongside
// the stored choice so a page can update both from one response.
export function setAnimePicture(
  animeId: number,
  pictureUrl: string,
): Promise<{ pictureUrl: string | null; selectedPictureUrl: string | null }> {
  return fetchJson<{ pictureUrl: string | null; selectedPictureUrl: string | null }>(`/api/anime/${animeId}/picture`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ pictureUrl }),
  })
}

export function resetAnimePicture(animeId: number): Promise<{ pictureUrl: string | null; selectedPictureUrl: string | null }> {
  return fetchJson<{ pictureUrl: string | null; selectedPictureUrl: string | null }>(`/api/anime/${animeId}/picture`, {
    method: 'DELETE',
  })
}

// One-anime picture backfill (design D4b) — always returns the anime's
// current option set and selection, whether or not a fetch actually ran.
export function refreshAnimePictures(
  animeId: number,
): Promise<{ pictureUrl: string | null; selectedPictureUrl: string | null; pictureUrls: string[] }> {
  return fetchJson<{ pictureUrl: string | null; selectedPictureUrl: string | null; pictureUrls: string[] }>(
    `/api/anime/${animeId}/pictures/refresh`,
    { method: 'POST' },
  )
}

// One-anime TMDB follow-up fetch (tmdb-artwork): fetches the anime's due TMDB
// sets, then answers with its TMDB pictures and whether any set is still due.
// `tmdb` is null for an anime not in my list, and TMDB trouble never fails the
// call — a set that couldn't be fetched just stays due, which the flag says.
export function refreshAnimeTmdbPictures(
  animeId: number,
): Promise<{ tmdb: AnimeTmdbPicturesDto | null; tmdbFetchPending: boolean }> {
  return fetchJson<{ tmdb: AnimeTmdbPicturesDto | null; tmdbFetchPending: boolean }>(
    `/api/anime/${animeId}/tmdb-pictures/refresh`,
    { method: 'POST' },
  )
}

// 404 ("this anime isn't part of a series") resolves to { found: false }
// rather than throwing, so the page can tell that apart from a transport
// failure — which still rejects, same as every other fetchJson call.
export async function getSeries(animeId: number): Promise<SeriesLookupResult> {
  const url = `/api/series/by-anime/${animeId}`
  const res = await fetchRaw(url)
  if (res.status === 404) return { found: false }
  if (!res.ok) throw new Error(`${url} responded with ${res.status}`)
  return { found: true, series: (await res.json()) as SeriesDto }
}

// The Series page's whole-list read (design.md D1 of add-series-browser):
// builds nothing, refreshes nothing, and makes no MAL call — the client
// sorts this same array locally on every sort change rather than refetching.
export function getSeriesList(): Promise<SeriesListDto> {
  return fetchJson<SeriesListDto>('/api/series/list')
}

export function rebuildSeries(animeId: number): Promise<SeriesDto> {
  return fetchJson<SeriesDto>(`/api/series/by-anime/${animeId}/rebuild`, { method: 'POST' })
}

// The series page's tied-favourite reorder: moves demotedAnimeId to sit
// immediately after promotedAnimeId in the whole-library ranking's shared
// score tier, so the favourite list a series page shows — sorted by that
// same ranking — agrees with the ranking editor everywhere else it's read.
export async function moveFavouriteAdjacent(promotedAnimeId: number, demotedAnimeId: number): Promise<void> {
  await fetchVoid('/api/rankings/move-adjacent', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ promotedAnimeId, demotedAnimeId }),
  })
  notifyRankingChanged()
}

// series-identity: the D8 contiguous-trim rule is enforced server-side and
// returns 400 on violation — the picker mirrors it only to explain the
// failure before submitting.
export function setSeriesTitle(seriesId: number, title: string): Promise<{ title: string }> {
  return fetchJson<{ title: string }>(`/api/series/${seriesId}/title`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title }),
  })
}

export function resetSeriesTitle(seriesId: number): Promise<{ title: string }> {
  return fetchJson<{ title: string }>(`/api/series/${seriesId}/title`, { method: 'DELETE' })
}

export function setSeriesPicture(
  seriesId: number,
  pictureUrl: string,
): Promise<{ pictureUrl: string | null; selectedPictureUrl: string | null }> {
  return fetchJson<{ pictureUrl: string | null; selectedPictureUrl: string | null }>(`/api/series/${seriesId}/picture`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ pictureUrl }),
  })
}

export function resetSeriesPicture(seriesId: number): Promise<{ pictureUrl: string | null; selectedPictureUrl: string | null }> {
  return fetchJson<{ pictureUrl: string | null; selectedPictureUrl: string | null }>(`/api/series/${seriesId}/picture`, {
    method: 'DELETE',
  })
}

// Bounded pool backfill (design D6) — fetches up to the series build's own
// live-fetch budget of never-fetched, my-list main-line members' picture
// sets, and reports how many eligible members still remain unfetched.
export function refreshSeriesPictures(animeId: number): Promise<{ remaining: number }> {
  return fetchJson<{ remaining: number }>(`/api/series/by-anime/${animeId}/pictures/refresh`, { method: 'POST' })
}

// Bounded TMDB follow-up fetch (tmdb-artwork): fetches up to 20 of the series'
// due TMDB sets and answers with the series' TMDB pictures — the object
// itself, not wrapped — whose pendingCount is how many sets a later visit
// still has to fetch.
export function refreshSeriesTmdbPictures(animeId: number): Promise<SeriesTmdbPicturesDto> {
  return fetchJson<SeriesTmdbPicturesDto>(`/api/series/by-anime/${animeId}/tmdb-pictures/refresh`, { method: 'POST' })
}

// Runs in the background and starts once (background-jobs "A job is started
// once"); the response is already the job's state, and the page reads it
// onward from the combined api/app-status read.
export function syncNow(): Promise<JobStatusDto> {
  return fetchJson<JobStatusDto>('/api/sync/now', { method: 'POST' })
}

export function runReconciliation(): Promise<JobStatusDto> {
  return fetchJson<JobStatusDto>('/api/sync/reconcile', { method: 'POST' })
}

// 204 (no pending diff) resolves to null rather than throwing.
export async function getPendingReconciliationDiff(): Promise<PendingReconciliationDiffDto | null> {
  const res = await fetchRaw('/api/sync/reconcile/pending')
  if (res.status === 204) return null
  if (!res.ok) throw new Error(`/api/sync/reconcile/pending responded with ${res.status}`)
  return res.json() as Promise<PendingReconciliationDiffDto>
}

// 404 (nothing pending to accept/cancel) resolves to false rather than throwing.
export async function acceptReconciliationDiff(): Promise<boolean> {
  const res = await fetchRaw('/api/sync/reconcile/accept', { method: 'POST' })
  if (res.status === 404) return false
  if (!res.ok) throw new Error(`/api/sync/reconcile/accept responded with ${res.status}`)
  return true
}

export async function cancelReconciliationDiff(): Promise<boolean> {
  const res = await fetchRaw('/api/sync/reconcile/cancel', { method: 'POST' })
  if (res.status === 404) return false
  if (!res.ok) throw new Error(`/api/sync/reconcile/cancel responded with ${res.status}`)
  return true
}

// Every change held for review since a previous process start (design.md
// D1-D8a). An item MyAnimeList already agrees with clears itself as a side
// effect of this read and is omitted from the list.
export function getHeldChanges(): Promise<HeldChangeDto[]> {
  return fetchJson<HeldChangeDto[]>('/api/sync/held')
}

// 404 (nothing held for that anime, e.g. it self-cleared under us) and 409
// (accept-all/decline-all is deciding every held change, design.md D18)
// resolve to a reported failure rather than throwing, so the section can say
// so.
async function heldDecisionResponse(res: Response, path: string): Promise<HeldChangeDecisionDto> {
  if (res.status === 404) return { applied: false, error: 'That change is no longer held.' }
  if (res.status === 409) {
    return { applied: false, error: (await readErrorReason(res)) ?? 'Held changes are being decided; try again when that finishes.' }
  }
  if (!res.ok) throw new Error(`${path} responded with ${res.status}`)
  return res.json() as Promise<HeldChangeDecisionDto>
}

export async function acceptHeldChange(animeId: number): Promise<HeldChangeDecisionDto> {
  const path = `/api/sync/held/${animeId}/accept`
  const res = await fetchRaw(path, { method: 'POST' })
  return heldDecisionResponse(res, path)
}

export async function declineHeldChange(animeId: number): Promise<HeldChangeDecisionDto> {
  const path = `/api/sync/held/${animeId}/decline`
  const res = await fetchRaw(path, { method: 'POST' })
  return heldDecisionResponse(res, path)
}

// Accept all and decline all share one job (design.md D18): whichever is
// pressed second gets the running job's state back and starts nothing.
export function acceptAllHeldChanges(): Promise<HeldDecisionJobDto> {
  return fetchJson<HeldDecisionJobDto>('/api/sync/held/accept', { method: 'POST' })
}

export function declineAllHeldChanges(): Promise<HeldDecisionJobDto> {
  return fetchJson<HeldDecisionJobDto>('/api/sync/held/decline', { method: 'POST' })
}

// Manual "refresh all airing data" (settings page): kicks off a background
// run, paced through AniList's rate limit and skipping finished shows whose
// stored episodes already reach their episode count. `force` is Force all: skips
// nothing and looks every anime up again. Both are the one job, so a second
// press of either while it runs gets the running job back.
export function triggerAiringFullRefresh(force = false): Promise<JobStatusDto> {
  return fetchJson<JobStatusDto>(force ? '/api/airing/refresh-all?force=true' : '/api/airing/refresh-all', {
    method: 'POST',
  })
}

// Manual "build all series from my list" (settings page): kicks off a
// background run.
export function triggerSeriesBulkBuild(): Promise<JobStatusDto> {
  return fetchJson<JobStatusDto>('/api/series/build-all', { method: 'POST' })
}

// Shared by exportData and exportListBackup (design.md D8 of
// export-my-list-backup): fetches a file download as a blob rather than
// JSON, reading its name from Content-Disposition and falling back when the
// header is missing. fetchRaw's in-flight de-duplication is harmless here
// since each caller's button is disabled while a request is outstanding.
async function fetchDownload(url: string, fallbackName: string): Promise<{ blob: Blob; fileName: string }> {
  const res = await fetchRaw(url)
  if (!res.ok) throw new ApiError(url, res.status, await readErrorReason(res))
  const blob = await res.blob()
  const disposition = res.headers.get('Content-Disposition')
  const fileName = disposition?.match(/filename="?([^";]+)"?/)?.[1] ?? fallbackName
  return { blob, fileName }
}

// Fetches the device-transfer export as a blob rather than JSON (settings
// page's Transfer group, design.md D7 of export-data-mal-cannot-carry). The
// browser sends its own User-Agent, so nothing is passed for the device
// name.
export function exportData(): Promise<{ blob: Blob; fileName: string }> {
  return fetchDownload('/api/transfer/export', 'bettermal-export.json')
}

// Fetches the list backup as a blob rather than JSON (settings page's Files
// group, design.md D8 of export-my-list-backup).
export function exportListBackup(): Promise<{ blob: Blob; fileName: string }> {
  return fetchDownload('/api/my-list/backup', 'bettermal-list.json')
}

// device-transfer import (04, design.md D14): the backend reads the raw
// request body itself, never model-bound (design.md D3), so this posts the
// file's own text rather than re-serializing it. The response is already
// `Running` (design.md D1), so a single call is enough to start polling.
// A refusal (400/409) throws ApiError carrying the backend's reason.
export async function importData(file: File): Promise<TransferImportStatusDto> {
  const text = await file.text()
  return fetchJson<TransferImportStatusDto>('/api/transfer/import', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: text,
  })
}

export function getTransferImportStatus(): Promise<TransferImportStatusDto> {
  return fetchJson<TransferImportStatusDto>('/api/transfer/import/status')
}

// Closes the ended import's outcome for every browser (simplify-settings-and-
// first-fetch-states D3). `finishedAt` names the run being closed, so a close
// that lands after a newer import started changes nothing; the answer is the
// status as it now stands, either way.
export function dismissTransferImport(finishedAt: string): Promise<TransferImportStatusDto> {
  return fetchJson<TransferImportStatusDto>('/api/transfer/import/dismiss', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ finishedAt }),
  })
}

// Higher or Lower (add-games-higher-or-lower design.md D3). The game runs on the
// server, so a pick is sent and the verdict and the next round come back. The
// first read serves both the Games tile and the game's own page.
export function getHigherOrLowerState(params: { hideHentai: boolean }): Promise<HigherOrLowerStateDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<HigherOrLowerStateDto>(`/api/games/higher-or-lower?${query.toString()}`)
}

// How many anime some settings leave. `types` repeats once per type, and none
// means every type; an unset year is left out.
export function getHigherOrLowerPool(settings: GameSettings): Promise<GamePoolDto> {
  const query = new URLSearchParams()
  if (settings.yearFrom !== null) query.set('yearFrom', String(settings.yearFrom))
  if (settings.yearTo !== null) query.set('yearTo', String(settings.yearTo))
  for (const type of settings.mediaTypes ?? []) query.append('types', type)
  query.set('list', settings.list)
  query.set('hideHentai', String(settings.hideHentai))
  return fetchJson<GamePoolDto>(`/api/games/higher-or-lower/pool?${query.toString()}`)
}

// Replaces any game in progress. 400 for settings that can't describe a game,
// 409 when they leave too few anime to play; both throw ApiError.
export function startHigherOrLower(settings: GameSettings): Promise<HigherOrLowerGameDto> {
  return fetchJson<HigherOrLowerGameDto>('/api/games/higher-or-lower/runs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(settings),
  })
}

// 404 for a game no longer in progress and 409 for a round it has passed both
// throw ApiError; the table re-reads the page's state on either.
export function pickHigherOrLower(runId: number, round: number, animeId: number): Promise<HigherOrLowerPickDto> {
  return fetchJson<HigherOrLowerPickDto>(`/api/games/higher-or-lower/runs/${runId}/picks`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ round, animeId }),
  })
}

export function endHigherOrLower(runId: number): Promise<HigherOrLowerEndDto> {
  return fetchJson<HigherOrLowerEndDto>(`/api/games/higher-or-lower/runs/${runId}/end`, { method: 'POST' })
}

// This or That (add-this-or-that-ranking design.md D5). A ranking of one score
// runs on the server, so every call that changes it returns the state it left it
// in. A pick names the pair it was made on; Undo, Save, Keep and Start over name
// the version of the ranking. A 404 (no ranking, or the score isn't offered) and a
// 409 (the ranking has moved on) throw ApiError, and the page re-reads on either.
export function getThisOrThatScores(): Promise<ThisOrThatScoresDto> {
  return fetchJson<ThisOrThatScoresDto>('/api/this-or-that')
}

export function getThisOrThatScore(score: number): Promise<ThisOrThatScoreStateDto> {
  return fetchJson<ThisOrThatScoreStateDto>(`/api/this-or-that/${score}`)
}

// Starts a ranking, or starts it over when `replacingVersion` names the one in
// progress. 400 for a score with fewer than two anime.
export function startThisOrThat(score: number, replacingVersion?: number): Promise<ThisOrThatScoreStateDto> {
  return fetchJson<ThisOrThatScoreStateDto>(`/api/this-or-that/${score}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ replacingVersion: replacingVersion ?? null }),
  })
}

// A null winner is Can't decide.
export function pickThisOrThat(
  score: number,
  leftId: number,
  rightId: number,
  winnerId: number | null,
): Promise<ThisOrThatScoreStateDto> {
  return fetchJson<ThisOrThatScoreStateDto>(`/api/this-or-that/${score}/picks`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ leftId, rightId, winnerId }),
  })
}

export function undoThisOrThat(score: number, version: number): Promise<ThisOrThatScoreStateDto> {
  return fetchJson<ThisOrThatScoreStateDto>(`/api/this-or-that/${score}/undo`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ version }),
  })
}

// Writes the finished order into my ranking and ends the ranking.
export async function saveThisOrThat(score: number, version: number): Promise<void> {
  await fetchVoid(`/api/this-or-that/${score}/save`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ version }),
  })
  notifyRankingChanged()
}

// Ends the ranking and leaves my ranking as it was (Keep my old order, Done). The
// version rides on the query string, since a DELETE carries no body.
export function discardThisOrThat(score: number, version: number): Promise<void> {
  return fetchVoid(`/api/this-or-that/${score}?version=${version}`, { method: 'DELETE' })
}

// Guess the Anime (add-guess-the-anime design.md D3). The game runs on the server,
// so a guess is sent and its comparison comes back; the answer is in no response
// until the game ends. Searching has no call here: the field uses searchAnime.
export function getGuessTheAnimeState(params: { hideHentai: boolean }): Promise<GuessTheAnimeStateDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<GuessTheAnimeStateDto>(`/api/games/guess-the-anime?${query.toString()}`)
}

// How many anime some settings leave; the same query as Higher or Lower's.
export function getGuessTheAnimePool(settings: GameSettings): Promise<GamePoolDto> {
  const query = new URLSearchParams()
  if (settings.yearFrom !== null) query.set('yearFrom', String(settings.yearFrom))
  if (settings.yearTo !== null) query.set('yearTo', String(settings.yearTo))
  for (const type of settings.mediaTypes ?? []) query.append('types', type)
  query.set('list', settings.list)
  query.set('hideHentai', String(settings.hideHentai))
  return fetchJson<GamePoolDto>(`/api/games/guess-the-anime/pool?${query.toString()}`)
}

// Replaces any game in progress. 400 for settings that can't describe a game, 409
// when they leave no anime, and 502, with a reason, when no answer could be
// settled; all throw ApiError.
export function startGuessTheAnime(settings: GameSettings): Promise<GuessTheAnimeGameDto> {
  return fetchJson<GuessTheAnimeGameDto>('/api/games/guess-the-anime/runs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(settings),
  })
}

// `number` is the guess this is, 1-based. 404 for a game no longer in progress and
// 409 for a guess it has passed throw ApiError and the board re-reads the page's
// state; 400 for an anime already guessed and 502 for details that couldn't be
// fetched throw ApiError and count nothing.
export function guessTheAnime(runId: number, number: number, animeId: number): Promise<GuessTheAnimeGuessDto> {
  return fetchJson<GuessTheAnimeGuessDto>(`/api/games/guess-the-anime/runs/${runId}/guesses`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ number, animeId }),
  })
}

export function endGuessTheAnime(runId: number): Promise<GuessTheAnimeEndDto> {
  return fetchJson<GuessTheAnimeEndDto>(`/api/games/guess-the-anime/runs/${runId}/end`, { method: 'POST' })
}

// Guess the Opening/Ending (add-anime-themes-and-guess-the-theme design.md D7). The
// game runs on the server, so a guess or a skip is sent and the next state comes
// back; nothing that names a song is in any response until it is revealed. Every
// move carries the game's `move` number: a double press, or a tab behind the game,
// fails on it with a 409 and the board reads the game again with no notice.
// Searching has no call here: the field uses searchAnime.
// The state is always read afresh, never shared with a read already in flight: that
// one may have begun before the song now playing was drawn, and its posters could then
// include the hidden anime's (add-my-top-anime-studio-search-and-instant-games design.md D5).
export function getGuessTheThemeState(params: { hideHentai: boolean }): Promise<GuessTheThemeStateDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<GuessTheThemeStateDto>(`/api/games/guess-the-theme?${query.toString()}`, undefined, false)
}

// How many anime some settings leave; the other games' query plus which themes.
export function getGuessTheThemePool(settings: GuessTheThemeSettings): Promise<GamePoolDto> {
  const query = new URLSearchParams()
  if (settings.yearFrom !== null) query.set('yearFrom', String(settings.yearFrom))
  if (settings.yearTo !== null) query.set('yearTo', String(settings.yearTo))
  for (const type of settings.mediaTypes ?? []) query.append('types', type)
  query.set('list', settings.list)
  query.set('themes', settings.themes)
  query.set('hideHentai', String(settings.hideHentai))
  return fetchJson<GamePoolDto>(`/api/games/guess-the-theme/pool?${query.toString()}`)
}

// Replaces any game in progress. 400 for settings that can't describe a game and
// 409 when they leave no song to play; both throw ApiError.
export function startGuessTheTheme(settings: GuessTheThemeSettings): Promise<GuessTheThemeGameDto> {
  return fetchJson<GuessTheThemeGameDto>('/api/games/guess-the-theme/runs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(settings),
  })
}

// Has a song ready for these settings, so Play can start on it at once. The setup
// screen asks while it's open, and nothing depends on the answer.
export function prepareGuessTheTheme(settings: GuessTheThemeSettings): Promise<void> {
  return fetchVoid('/api/games/guess-the-theme/prepare', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(settings),
  })
}

// 404 for a game no longer in progress and 409 for a move the game has passed or a
// guess during a reveal throw ApiError, and the board reads the game again; 400 for
// an anime already guessed this round counts nothing.
export function guessTheTheme(runId: number, move: number, animeId: number): Promise<GuessTheThemeMoveDto> {
  return fetchJson<GuessTheThemeMoveDto>(`/api/games/guess-the-theme/runs/${runId}/guesses`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ move, animeId }),
  })
}

export function skipGuessTheTheme(runId: number, move: number): Promise<GuessTheThemeMoveDto> {
  return fetchJson<GuessTheThemeMoveDto>(`/api/games/guess-the-theme/runs/${runId}/skips`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ move }),
  })
}

// Next song, from a reveal. Answers with the game on the song already drawn.
export function nextGuessTheTheme(runId: number, move: number): Promise<GuessTheThemeGameDto> {
  return fetchJson<GuessTheThemeGameDto>(`/api/games/guess-the-theme/runs/${runId}/next`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ move }),
  })
}

export function endGuessTheTheme(runId: number): Promise<GuessTheThemeEndDto> {
  return fetchJson<GuessTheThemeEndDto>(`/api/games/guess-the-theme/runs/${runId}/end`, { method: 'POST' })
}

// Another song for the round being played, whose file has gone (a 410 from the
// clip). 409 when the server finds the file there after all and 502, with a reason,
// when it couldn't check; both throw ApiError.
export function replaceGuessTheThemeSong(runId: number, round: number): Promise<GuessTheThemeReplaceDto> {
  return fetchJson<GuessTheThemeReplaceDto>(`/api/games/guess-the-theme/runs/${runId}/replace`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ round }),
  })
}

// Timeline (add-timeline-game design.md D8). The game runs on the server: it deals
// the five, holds the game in progress and judges the check, so no start date is in
// any response before the check. The first read serves both the Games tile and the
// game's own page.
export function getTimelineState(params: { hideHentai: boolean }): Promise<TimelineStateDto> {
  const query = new URLSearchParams({ hideHentai: String(params.hideHentai) })
  return fetchJson<TimelineStateDto>(`/api/games/timeline?${query.toString()}`)
}

// How many anime some settings leave, and whether they can give a game (five
// different start months); the same query as the other games'.
export function getTimelinePool(settings: GameSettings): Promise<GamePoolDto> {
  const query = new URLSearchParams()
  if (settings.yearFrom !== null) query.set('yearFrom', String(settings.yearFrom))
  if (settings.yearTo !== null) query.set('yearTo', String(settings.yearTo))
  for (const type of settings.mediaTypes ?? []) query.append('types', type)
  query.set('list', settings.list)
  query.set('hideHentai', String(settings.hideHentai))
  return fetchJson<GamePoolDto>(`/api/games/timeline/pool?${query.toString()}`)
}

// Deals five anime, replacing any game in progress. 400 for settings that can't
// describe a game and 409 when they can't give five anime under every rule; both
// throw ApiError.
export function startTimeline(settings: GameSettings): Promise<TimelineGameDto> {
  return fetchJson<TimelineGameDto>('/api/games/timeline/runs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(settings),
  })
}

// Checks the order on screen, earliest first, and ends the game. 404 for a game no
// longer in progress (checked, ended or replaced elsewhere) and 400 for an order
// that isn't the game's five both throw ApiError.
export function checkTimeline(runId: number, order: number[]): Promise<TimelineCheckDto> {
  return fetchJson<TimelineCheckDto>(`/api/games/timeline/runs/${runId}/check`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ order }),
  })
}

// Ends the game without checking it, revealing nothing. 404 for a game no longer in
// progress throws ApiError.
export function endTimeline(runId: number): Promise<void> {
  return fetchVoid(`/api/games/timeline/runs/${runId}/end`, { method: 'POST' })
}

// The first part of a round's song, as the bytes of an Ogg file for the browser to
// decode (D9). It goes through performFetch like every other call, so reachability
// and ApiError work the same: a 410 (the file has gone) and a 502 with a reason
// (AnimeThemes didn't answer) leave the app reachable, and throw ApiError. It
// skips fetchRaw's sharing of identical requests, which would clone a 768 KiB body
// for nobody. A body that fails part way rejects, which the board treats as a song
// that couldn't be loaded.
export async function getGuessTheThemeClip(runId: number, round: number, signal?: AbortSignal): Promise<ArrayBuffer> {
  const url = `/api/games/guess-the-theme/runs/${runId}/clip?round=${round}`
  const res = await performFetch(url, { signal })
  if (!res.ok) throw new ApiError(url, res.status, await readErrorReason(res))
  return res.arrayBuffer()
}
