import { useCallback, useLayoutEffect, useRef, useState, type CSSProperties } from 'react'
import { Link } from 'react-router-dom'
import {
  getProfile,
  getProfileWatchingDays,
  getRewatchedSection,
  getRewatchedSeriesSection,
  getTasteSection,
  getTimeSpentSeriesSection,
  getTopAnimeSection,
  getTopSeriesSection,
} from '../api/client.ts'
import type {
  OpinionDivergenceItemDto,
  ProfileDto,
  ProfileWatchingDaysDto,
  RewatchedSectionDto,
  RewatchedSeriesSectionDto,
  TasteGenreDto,
  TasteSectionDto,
  TimeSpentSeriesSectionDto,
  TopAnimeMediaType,
  TopAnimeSectionDto,
  TopSeriesItemDto,
  TopSeriesSectionDto,
} from '../api/types.ts'
import { ScoreChip } from '../components/ScoreChip.tsx'
import { ScoreValue } from '../components/ScoreValue.tsx'
import { AnimeRankOverlay } from '../components/AnimeRankOverlay.tsx'
import { EditHistoryOverlay } from '../components/EditHistoryOverlay.tsx'
import { ProgressBar } from '../components/ProgressBar.tsx'
import { RankingOverlay, type RankingFamily, type RankingOverlayRow } from '../components/RankingOverlay.tsx'
import { PosterPicture } from '../components/PosterPicture.tsx'
import { RowPicture } from '../components/RowPicture.tsx'
import {
  describeSeasonRanking,
  describeYearRanking,
  offeredScores,
  rankByScoreCount,
  RankingSection,
} from '../components/RankingSection.tsx'
import { ScoreBoardOverlay } from '../components/ScoreBoardOverlay.tsx'
import { ScoreDistribution } from '../components/ScoreDistribution.tsx'
import { FavouriteCombos } from '../components/Taste/FavouriteCombos.tsx'
import { TasteSplit } from '../components/Taste/TasteSplit.tsx'
import { TruncatedTitle } from '../components/TruncatedTitle.tsx'
import { UnresolvedEpisodesOverlay } from '../components/UnresolvedEpisodesOverlay.tsx'
import { WatchingDaysOverlay, type WatchingDaysTab } from '../components/WatchingDaysOverlay.tsx'
import { useAnimeRank } from '../context/AnimeRankContext.tsx'
import { useScoreVisibility } from '../context/ScoreVisibilityContext.tsx'
import { usePageData } from '../hooks/usePageData.ts'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { useDragScroll } from '../hooks/useDragScroll.ts'
import { useRestorableScroll } from '../hooks/useRestorableScroll.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { formatRewatchTime, formatTimestamp, pickDisplayTitle, sourceLabel } from '../utils/anime.ts'
import { scoreGroupsOf } from '../utils/scoreBoard.ts'
import { describeGenreRanking, describeStudioRanking, type TasteBasis } from '../utils/tasteRankings.ts'
import './ProfilePage.css'

type TopSeriesBasis = 'mine' | 'mal'

const TOP_SERIES_BASIS_TABS: { value: TopSeriesBasis; label: string; family: 'mine' | 'mal' }[] = [
  { value: 'mine', label: 'My score', family: 'mine' },
  { value: 'mal', label: 'MAL score', family: 'mal' },
]

function topSeriesBasisValue(item: TopSeriesItemDto, basis: TopSeriesBasis): number | null {
  return basis === 'mine' ? item.mineMain.value : item.malMain.value
}

// mainLineAiredCount is the main line minus any announced-but-not-yet-aired
// entries — a second season with zero episodes out shouldn't make a series
// read as multi-entry. malMain/mineMain.totalCount would over-count (they
// include not-yet-aired members) and entryCount is main line plus extras.
function mainLineEntryCount(item: TopSeriesItemDto): number {
  return item.mainLineAiredCount
}

function topSeriesBasisScoredCount(item: TopSeriesItemDto, basis: TopSeriesBasis): number {
  return basis === 'mine' ? item.mineMain.scoredCount : item.malMain.scoredCount
}

// Mirrors seriesNullsLast in utils/anime.ts step for step (design.md
// decision 5) — TopSeriesItemDto and SeriesListItemDto are different
// records, so this can't literally reuse that helper, but the two are bound
// by the spec and must move together.
function topSeriesNullsLast(
  get: (item: TopSeriesItemDto) => number | null,
  direction: 'ascending' | 'descending',
): (a: TopSeriesItemDto, b: TopSeriesItemDto) => number {
  return (a, b) => {
    const va = get(a)
    const vb = get(b)
    if (va === null && vb === null) return 0
    if (va === null) return 1
    if (vb === null) return -1
    return direction === 'ascending' ? va - vb : vb - va
  }
}

// The my-score basis's tie-break chain (design.md decision 5): the same
// chain as compareMyScoreChain in utils/anime.ts, bound to it by the spec —
// not by a shared symbol — and must move with SERIES_SORT_COMPARATORS.myScore
// there. A lower rank number is better, so the rank step is ascending, and a
// series with no rank sorts after every tied series that has one (no
// sentinel value stands in for "no rank"). The final tie-break uses the
// display title, matching the Series page's chain, though neither title is
// visible on a tile — this settles the rule, not the appearance. The
// no-my-average branch below is unreachable in practice: rankTopSeries
// filters those series out before sorting.
const compareByMineAverage = topSeriesNullsLast((item) => item.mineMain.value, 'descending')
const compareByAverageRank = topSeriesNullsLast((item) => item.mainLineAverageRank, 'ascending')
const compareByAiredEpisodes = topSeriesNullsLast((item) => item.mainLineAiredEpisodes, 'descending')
const compareMyScoreChain = (a: TopSeriesItemDto, b: TopSeriesItemDto): number =>
  compareByMineAverage(a, b) ||
  compareByAverageRank(a, b) ||
  compareByAiredEpisodes(a, b) ||
  pickDisplayTitle(a.title, a.englishTitle).localeCompare(pickDisplayTitle(b.title, b.englishTitle), undefined, {
    sensitivity: 'base',
  })

// Basis toggle re-sorts and re-filters the already-loaded array rather than
// refetching (design.md decision 4). A series with no value under the
// selected basis is omitted rather than parked at the end (design.md
// decision 3). The two bases break ties differently: mine uses the
// Series page's My average chain (average ranking position, then main-line
// episodes aired, then display title); mal is unchanged — average
// descending, then scored main-line count descending (an average earned
// across more entries places higher), then raw title case-insensitively.
function rankTopSeries(items: TopSeriesItemDto[], basis: TopSeriesBasis): TopSeriesItemDto[] {
  const eligible = items.filter((item) => topSeriesBasisValue(item, basis) !== null)
  if (basis === 'mine') {
    return eligible.sort(compareMyScoreChain)
  }
  return eligible.sort((a, b) => {
    const valueDiff = topSeriesBasisValue(b, basis)! - topSeriesBasisValue(a, basis)!
    if (valueDiff !== 0) return valueDiff
    const countDiff = topSeriesBasisScoredCount(b, basis) - topSeriesBasisScoredCount(a, basis)
    if (countDiff !== 0) return countDiff
    return a.title.localeCompare(b.title, undefined, { sensitivity: 'base' })
  })
}

// A separate step from rankTopSeries (design.md decision 3) — filtering
// never reorders the survivors, so "which series belong in this strip at
// all" and "how they're ordered" stay independently readable.
function filterMultiEntry(items: TopSeriesItemDto[]): TopSeriesItemDto[] {
  return items.filter((item) => mainLineEntryCount(item) > 1)
}

// The tooltip carries only the "N of M scored" counts, never the averages
// themselves — the values can be behind the hide-scores toggle, and a raw
// title attribute isn't subject to ScoreValue's reveal gating.
function topSeriesCountsTitle(item: TopSeriesItemDto): string {
  return (
    `MAL: ${item.malMain.scoredCount} of ${item.malMain.totalCount} scored · ` +
    `Mine: ${item.mineMain.scoredCount} of ${item.mineMain.totalCount} scored`
  )
}

const MEDIA_TYPE_TABS: { value: TopAnimeMediaType; label: string }[] = [
  { value: 'all', label: 'All' },
  { value: 'tv', label: 'TV' },
  { value: 'movie', label: 'Movie' },
  { value: 'ova', label: 'OVA' },
  { value: 'ona', label: 'ONA' },
  { value: 'special', label: 'Specials' },
]

// "Most rewatched"'s own scope, widened beyond media type with a Series
// option (design.md D10) — a separate list from MEDIA_TYPE_TABS so "My top
// anime" keeps its unmodified six options. Series sits right after All,
// ahead of the media types, since it's a different axis to slice by rather
// than one more type among them.
type RewatchedScope = TopAnimeMediaType | 'series'

const REWATCHED_SCOPE_TABS: { value: RewatchedScope; label: string }[] = [
  MEDIA_TYPE_TABS[0], // All
  { value: 'series', label: 'Series' },
  ...MEDIA_TYPE_TABS.slice(1),
]

// Only "series" can render empty: a media type is never offered unless it
// holds an entry the section would list (design.md D2), and the section as a
// whole is not drawn while nothing is rewatched, so All always holds a tile
// whenever it can be seen (add-genre-filter-and-polish-lists, design D1).
// Narrowed from Record<RewatchedScope, string> so a future re-add of another
// message has to widen this type deliberately rather than slot back in
// unnoticed.
const REWATCHED_EMPTY_MESSAGES: Record<'series', string> = {
  series: 'No series have been rewatched',
}

// Design D4: a stale restored scope is corrected by derivation at read time,
// never by a write. "all" and "series" are never trimmed (D3) — only a media
// type can be missing from ScopeOptions. Every scope reads as offered before
// `profile` resolves, which keeps today's behaviour on that render; it's
// unreachable with a stale value in practice, since a fresh visit's stored
// value is already 'all', and a restore seeds `profile` from the same
// snapshot `useRestorableState` seeds the stored scopes from, on the same
// render.
function isScopeOffered(scope: RewatchedScope, offered: TopAnimeMediaType[] | undefined): boolean {
  if (scope === 'all' || scope === 'series') return true
  if (!offered) return true
  return offered.includes(scope)
}

// Top genres' and Top studios' two orders (profile-stats "Top genres and Top
// studios"): the same two tabs on both, Most watched first. `Highest rated` is
// offered only while some row has a scored anime.
const TASTE_BASIS_TABS: { value: TasteBasis; label: string }[] = [
  { value: 'count', label: 'Most watched' },
  { value: 'score', label: 'Highest rated' },
]

// A tab orders the shipped rows by the server's rank for it and nothing else, so
// the client never re-implements a tie-break (design.md D9). Highest rated holds
// only the rows with a scored anime, which are the ones that have a score rank.
function orderedByTasteBasis<T extends TasteGenreDto>(rows: T[], basis: TasteBasis): T[] {
  if (basis === 'count') return [...rows].sort((a, b) => a.countRank - b.countRank)
  return rows.filter((row) => row.scoreRank !== null).sort((a, b) => a.scoreRank! - b.scoreRank!)
}

// A genre's, studio's, demographic's, source's or era's link into my list: its values
// ticked in the matching filter and every status but Plan to watch selected, so my
// list holds exactly the anime its count covers. A demographic ticks the genre
// filter, which holds demographics as well as genres.
function watchedLink(filter: 'genre' | 'studio' | 'source' | 'era', values: string[]): string {
  const params = new URLSearchParams({ focus: 'watched' })
  for (const value of values) params.append(filter, value)
  return `/my-list?${params.toString()}`
}

function TasteBasisTabs({
  label,
  selected,
  onSelect,
}: {
  label: string
  selected: TasteBasis
  onSelect: (basis: TasteBasis) => void
}) {
  return (
    <div className="profile-media-tabs profile-media-tabs--family" role="tablist" aria-label={label}>
      {TASTE_BASIS_TABS.map((tab) => (
        <button
          key={tab.value}
          type="button"
          role="tab"
          aria-selected={selected === tab.value}
          className={
            selected === tab.value ? 'profile-media-tabs__tab profile-media-tabs__tab--active' : 'profile-media-tabs__tab'
          }
          onClick={() => onSelect(tab.value)}
        >
          {tab.label}
        </button>
      ))}
    </div>
  )
}

const STAT_LABELS: { key: keyof ProfileDto['stats']; label: string }[] = [
  { key: 'totalEntries', label: 'Total entries' },
  { key: 'completed', label: 'Completed' },
  { key: 'watching', label: 'Watching' },
  { key: 'rewatching', label: 'Rewatching' },
  { key: 'planToWatch', label: 'Plan to watch' },
  { key: 'onHold', label: 'On-hold' },
  { key: 'dropped', label: 'Dropped' },
  { key: 'days', label: 'Days' },
  { key: 'rewatched', label: 'Rewatched' },
  { key: 'rewatchedEpisodes', label: 'Rewatched ep' },
  { key: 'episodes', label: 'Episodes' },
  { key: 'movies', label: 'Movies' },
]

function formatStatValue(key: keyof ProfileDto['stats'], value: number | null): string {
  if (value === null) return '—'
  if (key === 'days') return value.toFixed(1)
  return String(value)
}

// Scrolling for a horizontal poster strip: drag-to-scroll is `useDragScroll`'s
// (which also swallows the click ending a drag, so a drag never opens a
// tile), and scroll offset recording and restoration is
// `useRestorableScroll`'s; this composes that hook's ref callback with its
// own. `restoreKey` identifies this strip's section (and, for sections with
// a view control, the control's current value) so its offset is recorded and
// restored independently of the page's other strips (design.md decision 3).
//
// `fits` says whether every tile fits across the strip's visible width, and
// drives the strip's `--fits` class. Every tile is the same fixed size
// whatever its picture, so ten entries always fit; it's still measured
// rather than counted because the measurement is exact. The last tile's
// right edge is compared with the strip's inner right edge, both taken from
// the first tile's left edge so the strip's own scroll offset cancels out.
// offsetLeft/offsetWidth are border-box and ignore transforms, so a
// hover-scaled tile can't tip the result, and the 1px tolerance absorbs
// their sub-pixel snapping, so ten tiles that exactly fill the strip never
// read as overflowing. A ResizeObserver on the strip and each tile
// re-measures when the window resizes, and the node-list diff in
// `observeTiles` re-measures after a filter switch swaps the tiles.
function useStripScroll(restoreKey: string) {
  const elRef = useRef<HTMLDivElement | null>(null)
  const scrollRef = useRestorableScroll(restoreKey, 'horizontal')
  const [fits, setFits] = useState(true)
  const dragHandlers = useDragScroll({ enabled: !fits })
  const resizeObserverRef = useRef<ResizeObserver | null>(null)
  const observedTilesRef = useRef<Element[]>([])

  const measureFit = useCallback(() => {
    const el = elRef.current
    const first = el?.firstElementChild
    const last = el?.lastElementChild
    if (!el || !(first instanceof HTMLElement) || !(last instanceof HTMLElement)) return
    const style = getComputedStyle(el)
    const innerWidth = el.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)
    const tilesWidth = last.offsetLeft + last.offsetWidth - first.offsetLeft
    setFits(tilesWidth <= innerWidth + 1)
  }, [])

  // Observes the strip's current tiles, and measures, only when they're not
  // the ones already observed — a filter switch swaps the tiles without
  // remounting the strip, which the ref callback below would never see.
  // Comparing node lists reads no layout, so running this after every render
  // costs next to nothing when nothing changed.
  const observeTiles = useCallback(() => {
    const el = elRef.current
    const observer = resizeObserverRef.current
    if (!el || !observer) return
    const tiles = Array.from(el.children)
    const observed = observedTilesRef.current
    if (tiles.length === observed.length && tiles.every((tile, i) => tile === observed[i])) return
    for (const tile of observed) observer.unobserve(tile)
    for (const tile of tiles) observer.observe(tile)
    observedTilesRef.current = tiles
    measureFit()
  }, [measureFit])

  // A layout effect, and the ref callback below, both run in React's commit
  // phase, so the `fits` they set is applied before the browser paints: a
  // strip that fits never shows a frame as scrollable, on mount or on a
  // filter switch.
  useLayoutEffect(() => {
    observeTiles()
  })

  // Wiring lives in a ref callback, not an effect: the strip's div mounts
  // and unmounts as its section switches between loading and loaded (the
  // conditional rendering above), so "the DOM node exists" isn't something
  // an effect dependency list can express — the callback fires exactly when
  // React attaches or detaches the node, whatever render that happens on.
  // Both this strip's own ref and useRestorableScroll's run on the same
  // attach/detach.
  const setRef = useCallback(
    (el: HTMLDivElement | null) => {
      elRef.current = el
      scrollRef(el)
      resizeObserverRef.current?.disconnect()
      resizeObserverRef.current = null
      observedTilesRef.current = []
      if (!el) return
      const observer = new ResizeObserver(measureFit)
      observer.observe(el)
      resizeObserverRef.current = observer
      observeTiles()
    },
    [scrollRef, measureFit, observeTiles],
  )

  return {
    fits,
    ref: setRef,
    handlers: dragHandlers,
  }
}

// The rows a divergence list draws. Membership of a divergence list is itself
// a bound on the MAL score (≥ 7.5 in one list, ≤ 7.5 in the other), so while
// hiding is on an unsettled entry's row is dropped outright rather than shown
// with a reveal control — a placeholder row would leak the same thing.
// `isCompleted` is the server's `Status.IsScoreRevealable()`, i.e.
// Completed/Dropped/Rewatching, despite the name. The page counts these rows
// before drawing anything (add-genre-filter-and-polish-lists, design D1): a
// list left with none is not drawn at all.
function divergenceRows(items: OpinionDivergenceItemDto[], hidden: boolean): OpinionDivergenceItemDto[] {
  return hidden ? items.filter((item) => item.isCompleted) : items
}

function DivergenceList({ items }: { items: OpinionDivergenceItemDto[] }) {
  return (
    <ul className="divergence-list scroll-hidden">
      {items.map((item) => (
        <li key={item.animeId} className="profile-list-row">
          <Link to={`/anime/${item.animeId}`} className="profile-list-row__link">
            <RowPicture src={item.pictureUrl} className="profile-list-row__picture" />
            <span className="profile-list-row__title" title={pickDisplayTitle(item.title, item.englishTitle)}>
              {pickDisplayTitle(item.title, item.englishTitle)}
            </span>
          </Link>
          <span className="profile-list-row__trailing">
            MAL{' '}
            <span className="score--mal">
              <ScoreValue value={item.malScore} completed={item.isCompleted} />
            </span>{' '}
            · Me <span className="score--mine">{item.myScore}</span>
          </span>
        </li>
      ))}
    </ul>
  )
}

// Profile page: five read-only boxes (stats, rating distribution, latest
// updates, my top anime, opinion divergence) plus two overlays (full edit
// history, top-anime tie-break selection) — everything computed server-side
// from cached Postgres data.
export function ProfilePage() {
  const { data: profile, failed, retry } = usePageData<ProfileDto>('profile', getProfile)
  const { openRanking } = useAnimeRank()
  // Read here, above the early returns, because the divergence boxes below are
  // drawn only when they have a row to show once hiding has taken its share.
  const { hidden: scoresHidden } = useScoreVisibility()

  // Each media-type tab is its own resource key, not just a view control on
  // top of one shared fetch — so restoring a page left on "TV" shows TV data
  // instead of a background refresh of "All" silently swapping the grid out
  // from under a tab that still reads as selected. Read as `storedMediaType`
  // rather than `mediaType`: the value actually used below is the derived,
  // offered-scope-checked one further down (design.md D4).
  const [storedMediaType, setMediaType] = useRestorableState<TopAnimeMediaType>('mediaType', 'all')
  const mediaType = isScopeOffered(storedMediaType, profile?.scopeOptions.topAnime) ? storedMediaType : 'all'
  const {
    data: topAnime,
    loading: topAnimeLoading,
    failed: topAnimeFailed,
    retry: retryTopAnime,
    reload: reloadTopAnime,
  } = usePageData<TopAnimeSectionDto>(`top-anime:${mediaType}`, () => getTopAnimeSection(mediaType))

  // Untouched by the Series scope (design.md D10): selecting Series only
  // changes rewatchedScope below, leaving this — and the resource key it
  // drives — exactly as it was, so switching into and back out of Series
  // never re-fetches a media-type scope that isn't even shown.
  const [storedRewatchedMediaType, setRewatchedMediaType] = useRestorableState<TopAnimeMediaType>(
    'rewatchedMediaType',
    'all',
  )
  // Guarded like rewatchedScope below (design.md D4): it's the value the row
  // returns to when leaving Series, and can go stale on its own.
  const rewatchedMediaType = isScopeOffered(storedRewatchedMediaType, profile?.scopeOptions.rewatched)
    ? storedRewatchedMediaType
    : 'all'
  const {
    data: rewatched,
    failed: rewatchedFailed,
    retry: retryRewatched,
  } = usePageData<RewatchedSectionDto>(`rewatched:${rewatchedMediaType}`, () => getRewatchedSection(rewatchedMediaType))

  // The view control for "Most rewatched" (design.md D10): a superset of
  // rewatchedMediaType that also selects Series. Selecting a media-type tab
  // updates both this and rewatchedMediaType together; selecting Series
  // updates only this one.
  const [storedRewatchedScope, setRewatchedScope] = useRestorableState<RewatchedScope>('rewatchedScope', 'all')
  const rewatchedScope = isScopeOffered(storedRewatchedScope, profile?.scopeOptions.rewatched)
    ? storedRewatchedScope
    : 'all'
  function selectRewatchedScope(value: RewatchedScope) {
    setRewatchedScope(value)
    if (value !== 'series') setRewatchedMediaType(value)
  }

  // Its own usePageData key (design.md D10), toggled between the real key
  // and an inert one so the fetch — and the SeriesMembers join behind it —
  // only actually runs while Series is selected, not on every profile visit.
  const {
    data: rewatchedSeries,
    loading: rewatchedSeriesLoading,
    failed: rewatchedSeriesFailed,
    retry: retryRewatchedSeries,
  } = usePageData<RewatchedSeriesSectionDto>(
    rewatchedScope === 'series' ? 'rewatched-series' : 'rewatched-series:idle',
    () => (rewatchedScope === 'series' ? getRewatchedSeriesSection() : Promise.resolve({ items: [] })),
  )

  // Switching media-type tabs picks a new resource key, and usePageData
  // clears `data` to null until that key's fetch resolves — fine for a page
  // navigation, but between tabs on the same page it reads as the strip
  // collapsing and popping back open. Keeping the last-loaded section on
  // screen until the new one arrives keeps the strip's height (and the tabs
  // around it) stable across the switch instead of visibly jumping.
  //
  // A section whose read failed drops what it held: the held strip belongs to
  // another tab, so it must not sit under the failure state, nor reappear
  // while Try again is in flight (page-load-states).
  const topAnimeDisplayRef = useRef<TopAnimeSectionDto | null>(null)
  if (topAnime) topAnimeDisplayRef.current = topAnime
  else if (topAnimeFailed) topAnimeDisplayRef.current = null
  const displayedTopAnime = topAnime ?? topAnimeDisplayRef.current

  const rewatchedDisplayRef = useRef<RewatchedSectionDto | null>(null)
  if (rewatched) rewatchedDisplayRef.current = rewatched
  else if (rewatchedFailed) rewatchedDisplayRef.current = null
  const displayedRewatched = rewatched ?? rewatchedDisplayRef.current

  // Mirrors rewatchedDisplayRef above, so switching into and out of Series
  // doesn't collapse the strip either (design.md D10).
  const rewatchedSeriesDisplayRef = useRef<RewatchedSeriesSectionDto | null>(null)
  if (rewatchedSeries) rewatchedSeriesDisplayRef.current = rewatchedSeries
  else if (rewatchedSeriesFailed) rewatchedSeriesDisplayRef.current = null
  const displayedRewatchedSeries = rewatchedSeries ?? rewatchedSeriesDisplayRef.current

  // Loaded once — the basis toggle re-sorts/re-filters this same array
  // client-side rather than refetching (design.md decision 4), so there's no
  // need for the "hold the last section on screen" workaround the other two
  // strips use to avoid collapsing on a filter change.
  const {
    data: topSeries,
    loading: topSeriesLoading,
    failed: topSeriesFailed,
    retry: retryTopSeries,
  } = usePageData<TopSeriesSectionDto>('top-series', getTopSeriesSection)
  const [topSeriesBasis, setTopSeriesBasis] = useRestorableState<TopSeriesBasis>('topSeriesBasis', 'mine')
  const [topSeriesMultiOnly, setTopSeriesMultiOnly] = useRestorableState<boolean>('topSeriesMultiOnly', false)
  const rankedTopSeries = topSeries ? rankTopSeries(topSeries.items, topSeriesBasis) : []
  const displayedTopSeries = topSeriesMultiOnly ? filterMultiEntry(rankedTopSeries) : rankedTopSeries

  // "Most time spent" has no view control (design.md D5), so — unlike
  // rewatched-series — there's no idle variant to key off of: this resource
  // key never changes, and the section is always rendered, so it always
  // loads.
  const {
    data: timeSpentSeries,
    loading: timeSpentSeriesLoading,
    failed: timeSpentSeriesFailed,
    retry: retryTimeSpentSeries,
  } = usePageData<TimeSpentSeriesSectionDto>('time-spent-series', getTimeSpentSeriesSection)

  // The favourites score filter (design.md decision D7): each ranking holds
  // its own selection, restored on back-navigation and defaulting to All on
  // a fresh visit. A restored selection naming a score the reloaded ranking
  // no longer offers falls back to All rather than trusting the stored
  // value and showing an empty ranking.
  const [favouriteYearsScoreRaw, setFavouriteYearsScore] = useRestorableState<number | null>(
    'favouriteYearsScore',
    null,
  )
  const [favouriteSeasonsScoreRaw, setFavouriteSeasonsScore] = useRestorableState<number | null>(
    'favouriteSeasonsScore',
    null,
  )
  const offeredFavouriteYearScores = offeredScores(profile?.favouriteYears ?? [])
  const favouriteYearsScore =
    favouriteYearsScoreRaw !== null && offeredFavouriteYearScores.includes(favouriteYearsScoreRaw)
      ? favouriteYearsScoreRaw
      : null
  const offeredFavouriteSeasonScores = offeredScores(profile?.favouriteSeasons ?? [])
  const favouriteSeasonsScore =
    favouriteSeasonsScoreRaw !== null && offeredFavouriteSeasonScores.includes(favouriteSeasonsScoreRaw)
      ? favouriteSeasonsScoreRaw
      : null

  // The genre and studio sections' read (add-genre-and-studio-stats design.md D9):
  // its own resource, so the page's first paint does not wait on it, and each
  // section is drawn only once it has arrived. The two tabs are restorable, so a
  // round trip through a row leaves each section on the order it was left on.
  const {
    data: taste,
    failed: tasteFailed,
    retry: retryTaste,
  } = usePageData<TasteSectionDto>('taste', getTasteSection)
  const [storedGenresBasis, setGenresBasis] = useRestorableState<TasteBasis>('topGenresBasis', 'count')
  const [storedStudiosBasis, setStudiosBasis] = useRestorableState<TasteBasis>('topStudiosBasis', 'count')

  // The watching days overlay, opened from Latest updates (add-profile-watching-calendar
  // design.md D6/D10): every year's days in one read, its own resource like the taste
  // read. The open flag, the tab, the year and the chosen day are restorable, as on the
  // recap; a null year is the latest one offered and a null day is that year's biggest day.
  const {
    data: watchingDaysData,
    failed: watchingDaysFailed,
    retry: retryWatchingDays,
  } = usePageData<ProfileWatchingDaysDto>('watching-days', getProfileWatchingDays)
  const [watchingDaysOpen, setWatchingDaysOpen] = useRestorableState<boolean>('watchingDays', false)
  const [watchingDaysTab, setWatchingDaysTab] = useRestorableState<WatchingDaysTab>('watchingDaysTab', 'calendar')
  const [watchingDaysYear, setWatchingDaysYear] = useRestorableState<number | null>('watchingDaysYear', null)
  const [watchingDaysDay, setWatchingDaysDay] = useRestorableState<string | null>('watchingDaysDay', null)
  // Opening from the control always starts fresh: Calendar, the latest year, its biggest day.
  function openWatchingDays() {
    setWatchingDaysTab('calendar')
    setWatchingDaysYear(null)
    setWatchingDaysDay(null)
    setWatchingDaysOpen(true)
  }
  // A step shows the other year with its own biggest day chosen.
  function stepWatchingDaysYear(year: number) {
    setWatchingDaysYear(year)
    setWatchingDaysDay(null)
  }
  // The stored year while it is still offered, otherwise the latest: a restore can find
  // its year gone.
  const offeredWatchingYears = watchingDaysData?.years ?? []
  const shownWatchingYear =
    offeredWatchingYears.find((entry) => entry.year === watchingDaysYear) ?? offeredWatchingYears.at(-1) ?? null

  // The all-time score board, opened from Rating distribution (add-profile-score-board
  // design.md D4/D8). Whether it is open is restorable, as on the recap. Its anime come
  // with the profile read, so a restore lays its slots out on the first paint.
  const [scoreBoardOpen, setScoreBoardOpen] = useRestorableState<boolean>('scoreBoard', false)

  const [showHistory, setShowHistory] = useState(false)
  const [showTopAnimeSelect, setShowTopAnimeSelect] = useState(false)
  const [showUnresolvedEpisodes, setShowUnresolvedEpisodes] = useState(false)
  // Only one ranking overlay can be open at a time, so a single slot serves
  // both Favourite seasons and Favourite years (same pattern as RecapPage's
  // ranking pairs).
  const [rankingOverlay, setRankingOverlay] = useState<{
    title: string
    rows: RankingOverlayRow[]
    family?: RankingFamily
  } | null>(null)
  const topAnimeStripScroll = useStripScroll(`top-anime:${mediaType}`)
  // Keyed on rewatchedScope, not rewatchedMediaType, so Series keeps its own
  // scroll offset independent of whichever media type was last selected
  // (design.md D10/task 10.6).
  const rewatchedStripScroll = useStripScroll(`rewatched:${rewatchedScope}`)
  const topSeriesStripScroll = useStripScroll('top-series')
  const timeSpentStripScroll = useStripScroll('time-spent-series')
  // Hidden gems reuses the time-spent strip's markup and rules; its own key keeps
  // its scroll offset apart from that strip's.
  const hiddenGemsStripScroll = useStripScroll('hidden-gems')

  // The whole page waits on the profile read. Nothing is drawn for the
  // loading-indicator delay, and a failed read says so with Try again rather
  // than leaving a blank page or a bare line.
  if (failed) return <LoadFailedNotice what="your profile" onRetry={retry} />
  if (!profile) return <LoadingNotice className="profile-page__loading" />

  // Design D2: a type is offered when it holds at least one entry the
  // section would list — exactly what ProfileDto.scopeOptions computes
  // server-side, in the tab order both constants already use.
  const offeredTopAnimeTabs = MEDIA_TYPE_TABS.filter(
    (tab) => tab.value === 'all' || profile.scopeOptions.topAnime.includes(tab.value),
  )
  const offeredRewatchedTabs = REWATCHED_SCOPE_TABS.filter(
    (tab) => tab.value === 'all' || tab.value === 'series' || profile.scopeOptions.rewatched.includes(tab.value),
  )
  const theyLikedRows = divergenceRows(profile.theyLikedItIDidnt, scoresHidden)
  const iLikedRows = divergenceRows(profile.iLikedItTheyDidnt, scoresHidden)

  // Highest rated is offered only while some genre or studio has a scored anime,
  // and a restored selection of it that is no longer offered reads as Most
  // watched without the stored value being rewritten (profile-stats "Top genres
  // and Top studios").
  const genresRated = taste?.genres.some((genre) => genre.scoreRank !== null) ?? false
  const studiosRated = taste?.studios.some((studio) => studio.scoreRank !== null) ?? false
  const genresBasis: TasteBasis = genresRated ? storedGenresBasis : 'count'
  const studiosBasis: TasteBasis = studiosRated ? storedStudiosBasis : 'count'
  const splitCount = taste
    ? [taste.demographics, taste.sources, taste.eras].filter((categories) => categories.length > 0).length
    : 0
  const scoredCount = profile.scoreDistribution.buckets.reduce((sum, b) => sum + b.count, 0)

  return (
    <div className="profile-page">
      <div className="profile-page__header">
        <h1>Profile</h1>
        <p className="profile-page__subtitle">Your stats, ratings, and favorites, all in one place.</p>
      </div>

      <section className="profile-box">
        <h2>Episode progress</h2>
        {profile.episodeProgress.episodesTotal === 0 ? (
          <p className="profile-page__section-empty">
            No anime in your list has a published episode count yet.
          </p>
        ) : (
          <>
            <div className="profile-page__episode-progress">
              <ProgressBar
                watched={profile.episodeProgress.episodesWatched}
                total={profile.episodeProgress.episodesTotal}
              />
            </div>
            {profile.episodeProgress.unresolvedEntries > 0 && (
              <p className="profile-page__episode-progress-note">
                {`${profile.episodeProgress.unresolvedEntries} ${
                  profile.episodeProgress.unresolvedEntries === 1 ? 'entry' : 'entries'
                } whose episode count isn't known yet`}{' '}
                <button
                  type="button"
                  className="profile-page__unresolved-button"
                  onClick={() => setShowUnresolvedEpisodes(true)}
                >
                  View
                </button>
              </p>
            )}
          </>
        )}
      </section>

      <div className="profile-page__top-row">
        <section className="profile-box">
          <h2>Anime stats</h2>
          <dl className="profile-stats">
            {STAT_LABELS.map(({ key, label }) => (
              <div key={key} className="profile-stats__row">
                <dt>{label}</dt>
                <dd>{formatStatValue(key, profile.stats[key])}</dd>
              </div>
            ))}
          </dl>
        </section>

        <section className="profile-box">
          <div className="profile-box__header-row">
            <h2>Rating distribution</h2>
            <div className="profile-box__controls">
              <button
                type="button"
                className="profile-box__control"
                disabled={scoredCount === 0}
                title={scoredCount === 0 ? 'Nothing scored yet' : undefined}
                onClick={() => setScoreBoardOpen(true)}
              >
                Score board
              </button>
            </div>
          </div>
          {/* Each row opens my list at its score, every status included, so the list
              holds exactly the row's count (add-profile-score-board design.md D5). */}
          <ScoreDistribution
            buckets={profile.scoreDistribution.buckets}
            meanScore={profile.scoreDistribution.meanScore}
            scoredCount={scoredCount}
            tiered
            hrefForScore={(score) => `/my-list?focus=score-${score}`}
          />
        </section>

        <section className="profile-box">
          <div className="profile-box__header-row">
            <h2>Latest updates</h2>
            <div className="profile-box__controls">
              <button type="button" className="profile-box__control" onClick={openWatchingDays}>
                Calendar
              </button>
              <button type="button" className="profile-box__control" onClick={() => setShowHistory(true)}>
                Full history
              </button>
            </div>
          </div>
          {profile.recentActivity.length === 0 ? (
            <p className="profile-page__section-empty">No activity yet.</p>
          ) : (
            <ul className="activity-feed scroll-hidden">
              {profile.recentActivity.map((item) => (
                <li key={item.id} className="profile-list-row">
                  <Link to={`/anime/${item.animeId}`} className="profile-list-row__link">
                    <RowPicture src={item.pictureUrl} className="profile-list-row__picture" />
                    <span className="profile-list-row__info">
                      <TruncatedTitle
                        title={pickDisplayTitle(item.animeTitle, item.animeEnglishTitle)}
                        lines={1}
                        className="profile-list-row__title"
                      />
                      <span className="profile-list-row__meta">{item.summary}</span>
                    </span>
                  </Link>
                  <span className="profile-list-row__trailing">{formatTimestamp(item.timestamp)}</span>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>

      <section className="profile-box">
        <div className="profile-box__header-row">
          <h2>My top anime</h2>
          {displayedTopAnime && displayedTopAnime.tiers.some((tier) => tier.members.length > 1) && (
            <button type="button" className="profile-box__control" onClick={() => setShowTopAnimeSelect(true)}>
              Rank
            </button>
          )}
        </div>

        {/* All alone is a control with nothing to choose between, reachable
            only when the ranking is empty — where the box already shows its
            own message below. */}
        {offeredTopAnimeTabs.length > 1 && (
          <div className="profile-media-tabs" role="tablist" aria-label="Filter by media type">
            {offeredTopAnimeTabs.map((tab) => (
              <button
                key={tab.value}
                type="button"
                role="tab"
                aria-selected={mediaType === tab.value}
                className={
                  mediaType === tab.value ? 'profile-media-tabs__tab profile-media-tabs__tab--active' : 'profile-media-tabs__tab'
                }
                onClick={() => setMediaType(tab.value)}
              >
                {tab.label}
              </button>
            ))}
          </div>
        )}

        {topAnimeFailed ? (
          <LoadFailedNotice compact what="top anime" onRetry={retryTopAnime} />
        ) : !displayedTopAnime && topAnimeLoading ? null : !displayedTopAnime || displayedTopAnime.items.length === 0 ? (
          // The only reachable case is mediaType === 'all': any other
          // offered media type holds at least one entry by construction
          // (design.md D2), so it can never land here empty.
          <p className="profile-page__section-empty">Score some anime to build your top list.</p>
        ) : (
          <div
            className={
              topAnimeStripScroll.fits ? 'top-anime-strip top-anime-strip--fits' : 'top-anime-strip'
            }
            ref={topAnimeStripScroll.ref}
            {...topAnimeStripScroll.handlers}
          >
            {displayedTopAnime.items.map((item) => (
              <Link
                key={item.animeId}
                to={`/anime/${item.animeId}`}
                className="top-anime-strip__item"
                draggable={false}
              >
                <PosterPicture
                  src={item.pictureUrl}
                  alt={pickDisplayTitle(item.title, item.englishTitle)}
                  className="top-anime-strip__picture"
                  tier="tile"
                  draggable={false}
                />
                <span className="top-anime-strip__score">{item.myScore}</span>
              </Link>
            ))}
          </div>
        )}
      </section>

      <section className="profile-box">
        <div className="profile-box__header-row">
          <h2>Top series</h2>
          <button
            type="button"
            className={
              topSeriesMultiOnly ? 'profile-box__control profile-box__control--active' : 'profile-box__control'
            }
            aria-pressed={topSeriesMultiOnly}
            onClick={() => setTopSeriesMultiOnly(!topSeriesMultiOnly)}
          >
            Multi-entry only
          </button>
        </div>

        <div className="profile-media-tabs" role="tablist" aria-label="Rank by">
          {TOP_SERIES_BASIS_TABS.map((tab) => (
            <button
              key={tab.value}
              type="button"
              role="tab"
              aria-selected={topSeriesBasis === tab.value}
              className={
                (topSeriesBasis === tab.value
                  ? 'profile-media-tabs__tab profile-media-tabs__tab--active'
                  : 'profile-media-tabs__tab') + ` family--${tab.family}`
              }
              onClick={() => setTopSeriesBasis(tab.value)}
            >
              {tab.label}
            </button>
          ))}
        </div>

        {topSeriesFailed ? (
          <LoadFailedNotice compact what="top series" onRetry={retryTopSeries} />
        ) : !topSeries && topSeriesLoading ? null : !topSeries || topSeries.items.length === 0 ? (
          <p className="profile-page__section-empty">
            Series are still being discovered from your list. Use{' '}
            <Link to="/settings">"Build all series from my list"</Link> on the Settings page to fill this in now.
          </p>
        ) : rankedTopSeries.length === 0 ? (
          <p className="profile-page__section-empty">
            None of your series have a {topSeriesBasis === 'mine' ? 'my-score' : 'MAL'} main-line average yet.
          </p>
        ) : displayedTopSeries.length === 0 ? (
          <p className="profile-page__section-empty">
            The multi-entry filter left nothing to show. Switch it off to see single-entry series.
          </p>
        ) : (
          <div
            className={
              topSeriesStripScroll.fits
                ? 'top-series-strip top-series-strip--fits'
                : 'top-series-strip'
            }
            ref={topSeriesStripScroll.ref}
            {...topSeriesStripScroll.handlers}
          >
            {displayedTopSeries.map((item) => (
              <Link
                key={item.seriesId}
                to={`/series/${item.seriesId}`}
                className="top-series-strip__item"
                draggable={false}
                title={topSeriesCountsTitle(item)}
              >
                <PosterPicture
                  src={item.pictureUrl}
                  alt={pickDisplayTitle(item.title, item.englishTitle)}
                  className="top-series-strip__picture"
                  tier="tile"
                  draggable={false}
                />
                <span className="top-series-strip__chips">
                  <ScoreChip role="mal" size="compact">
                    <ScoreValue value={item.malMain.value} completed={item.malRevealed} />
                  </ScoreChip>
                  <ScoreChip role="mine" size="compact">
                    {item.mineMain.value !== null ? item.mineMain.value.toFixed(2) : '—'}
                  </ScoreChip>
                </span>
              </Link>
            ))}
          </div>
        )}
      </section>

      {/* Drawn only while some entry has a rewatch count above zero, decided
          from the profile's own All-scope section so it never appears and
          then goes (add-genre-filter-and-polish-lists, design D1). The per-
          scope reads above still run on a visit that ends up without it.
          Under a media-type scope the strip therefore always has a tile to
          show once its read arrives, and until then, or on a read that
          comes back empty, it draws nothing rather than a message. */}
      {profile.rewatched.items.length > 0 && (
        <section className="profile-box">
          <h2>Most rewatched</h2>

          {/* All and Series are never trimmed (design.md D3), so this row
              always holds at least two options and is always drawn. */}
          <div className="profile-media-tabs" role="tablist" aria-label="Filter by media type">
            {offeredRewatchedTabs.map((tab) => (
              <button
                key={tab.value}
                type="button"
                role="tab"
                aria-selected={rewatchedScope === tab.value}
                className={
                  rewatchedScope === tab.value
                    ? 'profile-media-tabs__tab profile-media-tabs__tab--active'
                    : 'profile-media-tabs__tab'
                }
                onClick={() => selectRewatchedScope(tab.value)}
              >
                {tab.label}
              </button>
            ))}
          </div>

          {rewatchedScope === 'series' ? (
            rewatchedSeriesFailed ? (
              <LoadFailedNotice compact what="most rewatched series" onRetry={retryRewatchedSeries} />
            ) : !displayedRewatchedSeries && rewatchedSeriesLoading ? null : !displayedRewatchedSeries ||
              displayedRewatchedSeries.items.length === 0 ? (
              <p className="profile-page__section-empty">{REWATCHED_EMPTY_MESSAGES.series}</p>
            ) : (
              <div
                className={
                  rewatchedStripScroll.fits
                    ? 'rewatched-strip rewatched-strip--fits'
                    : 'rewatched-strip'
                }
                ref={rewatchedStripScroll.ref}
                {...rewatchedStripScroll.handlers}
              >
                {displayedRewatchedSeries.items.map((item) => (
                  <Link
                    key={item.seriesId}
                    to={`/series/${item.seriesId}`}
                    className="rewatched-strip__item"
                    draggable={false}
                  >
                    <PosterPicture
                      src={item.pictureUrl}
                      alt={pickDisplayTitle(item.title, item.englishTitle)}
                      className="rewatched-strip__picture"
                      tier="tile"
                      draggable={false}
                    />
                    <span className="rewatched-strip__count rewatched-strip__count--time">
                      {formatRewatchTime(item.rewatchSeconds)}
                    </span>
                  </Link>
                ))}
              </div>
            )
          ) : rewatchedFailed ? (
            <LoadFailedNotice compact what="most rewatched anime" onRetry={retryRewatched} />
          ) : !displayedRewatched || displayedRewatched.items.length === 0 ? null : (
            <div
              className={
                rewatchedStripScroll.fits
                  ? 'rewatched-strip rewatched-strip--fits'
                  : 'rewatched-strip'
              }
              ref={rewatchedStripScroll.ref}
              {...rewatchedStripScroll.handlers}
            >
              {displayedRewatched.items.map((item) => (
                <Link
                  key={item.animeId}
                  to={`/anime/${item.animeId}`}
                  className="rewatched-strip__item"
                  draggable={false}
                >
                  <PosterPicture
                    src={item.pictureUrl}
                    alt={pickDisplayTitle(item.title, item.englishTitle)}
                    className="rewatched-strip__picture"
                    tier="tile"
                    draggable={false}
                  />
                  <span className="rewatched-strip__count">{item.rewatchCount}</span>
                </Link>
              ))}
            </div>
          )}
        </section>
      )}

      <section className="profile-box">
        <h2>Most time spent</h2>

        {/* No band, no control row (design.md D5): the section answers one
            question at franchise level and offers nothing to filter. No
            "hold the last section on screen" ref either — the note on the
            Top series load applies here too, since this resource key never
            changes and so the strip can't collapse and re-open under it. */}
        {timeSpentSeriesFailed ? (
          <LoadFailedNotice compact what="time spent by series" onRetry={retryTimeSpentSeries} />
        ) : !timeSpentSeries && timeSpentSeriesLoading ? null : !timeSpentSeries || timeSpentSeries.items.length === 0 ? (
          <p className="profile-page__section-empty">
            No series have any of their main series watched yet. If yours haven't been built, use{' '}
            <Link to="/settings">"Build all series from my list"</Link> on the Settings page.
          </p>
        ) : (
          <div
            className={
              timeSpentStripScroll.fits
                ? 'time-spent-strip time-spent-strip--fits'
                : 'time-spent-strip'
            }
            ref={timeSpentStripScroll.ref}
            {...timeSpentStripScroll.handlers}
          >
            {timeSpentSeries.items.map((item) => (
              <Link
                key={item.seriesId}
                to={`/series/${item.seriesId}`}
                className="time-spent-strip__item"
                draggable={false}
              >
                <PosterPicture
                  src={item.pictureUrl}
                  alt={pickDisplayTitle(item.title, item.englishTitle)}
                  className="time-spent-strip__picture"
                  tier="tile"
                  draggable={false}
                />
                <span className="time-spent-strip__count">{formatRewatchTime(item.watchedSeconds)}</span>
              </Link>
            ))}
          </div>
        )}
      </section>

      {/* The genre and studio sections (add-genre-and-studio-stats), from a read of
          their own: nothing is drawn until it arrives, and each part only when it
          has something to show. A failed read says so, with Try again, in place
          of them. */}
      {tasteFailed && !taste && (
        <section className="profile-box">
          <LoadFailedNotice compact what="your genre and studio stats" onRetry={retryTaste} />
        </section>
      )}

      {taste && taste.hiddenGems.length > 0 && (
        <section className="profile-box">
          <h2>Hidden gems</h2>
          {/* The time-spent strip's own markup and rules (tile size, the room a
              hovered tile needs, drag-scroll, no scrollbar); the badge reads the
              anime's MyAnimeList popularity rank. */}
          <div
            className={hiddenGemsStripScroll.fits ? 'time-spent-strip time-spent-strip--fits' : 'time-spent-strip'}
            ref={hiddenGemsStripScroll.ref}
            {...hiddenGemsStripScroll.handlers}
          >
            {taste.hiddenGems.map((gem) => (
              <Link
                key={gem.animeId}
                to={`/anime/${gem.animeId}`}
                className="time-spent-strip__item"
                draggable={false}
                title={pickDisplayTitle(gem.title, gem.englishTitle)}
              >
                <PosterPicture
                  src={gem.pictureUrl}
                  alt={pickDisplayTitle(gem.title, gem.englishTitle)}
                  className="time-spent-strip__picture"
                  tier="tile"
                  draggable={false}
                />
                <span className="time-spent-strip__count">#{gem.popularityRank.toLocaleString('en-US')}</span>
              </Link>
            ))}
          </div>
        </section>
      )}

      {taste && (taste.genres.length > 0 || taste.studios.length > 0) && (
        <div className="profile-page__taste-row">
          {taste.genres.length > 0 && (
            <section className="profile-box family--genre">
              <RankingSection
                title="Top genres"
                noun="genres"
                rows={orderedByTasteBasis(taste.genres, genresBasis).map((genre) =>
                  describeGenreRanking(genre, genresBasis, watchedLink('genre', [genre.name])),
                )}
                onSeeAll={setRankingOverlay}
                family="genre"
                controls={
                  genresRated ? (
                    <TasteBasisTabs label="Order genres by" selected={genresBasis} onSelect={setGenresBasis} />
                  ) : undefined
                }
              />
            </section>
          )}
          {taste.studios.length > 0 && (
            <section className="profile-box family--studio">
              <RankingSection
                title="Top studios"
                noun="studios"
                rows={orderedByTasteBasis(taste.studios, studiosBasis).map((studio) =>
                  describeStudioRanking(studio, studiosBasis, watchedLink('studio', [studio.name])),
                )}
                onSeeAll={setRankingOverlay}
                family="studio"
                controls={
                  studiosRated ? (
                    <TasteBasisTabs label="Order studios by" selected={studiosBasis} onSelect={setStudiosBasis} />
                  ) : undefined
                }
              />
            </section>
          )}
        </div>
      )}

      {taste && <FavouriteCombos pairs={taste.pairs} trios={taste.trios} />}

      {taste && splitCount > 0 && (
        <div className="profile-page__splits-row" style={{ '--splits': splitCount } as CSSProperties}>
          <TasteSplit
            title="Demographic"
            categories={taste.demographics}
            linkOf={(category) => watchedLink('genre', category.values)}
          />
          <TasteSplit
            title="Source"
            categories={taste.sources}
            labelOf={sourceLabel}
            linkOf={(category) => watchedLink('source', category.values)}
          />
          <TasteSplit title="Era" categories={taste.eras} linkOf={(category) => watchedLink('era', category.values)} />
        </div>
      )}

      {profile.favouriteSeasons.length === 0 && profile.favouriteYears.length === 0 ? (
        <section className="profile-box">
          <h2>Favourites</h2>
          <p className="profile-page__section-empty">
            Score anime with a known air date to see your favourite seasons and years.
          </p>
        </section>
      ) : (
        <div className="profile-page__favourites-row">
          <section className="profile-box family--year">
            <RankingSection
              title="Favourite years"
              noun="years"
              rows={
                favouriteYearsScore === null
                  ? profile.favouriteYears.map((row) => describeYearRanking(row))
                  : rankByScoreCount(profile.favouriteYears, favouriteYearsScore).map((row) =>
                      describeYearRanking(row, favouriteYearsScore),
                    )
              }
              onSeeAll={setRankingOverlay}
              family="year"
              scoreFilter={{
                scores: offeredFavouriteYearScores,
                selected: favouriteYearsScore,
                onSelect: setFavouriteYearsScore,
              }}
            />
          </section>
          <section className="profile-box family--season">
            <RankingSection
              title="Favourite seasons"
              noun="seasons"
              rows={
                favouriteSeasonsScore === null
                  ? profile.favouriteSeasons.map((row) => describeSeasonRanking(row))
                  : rankByScoreCount(profile.favouriteSeasons, favouriteSeasonsScore).map((row) =>
                      describeSeasonRanking(row, favouriteSeasonsScore),
                    )
              }
              onSeeAll={setRankingOverlay}
              family="season"
              scoreFilter={{
                scores: offeredFavouriteSeasonScores,
                selected: favouriteSeasonsScore,
                onSelect: setFavouriteSeasonsScore,
              }}
            />
          </section>
        </div>
      )}

      {/* A box is drawn only while it has a row to show once hiding has taken
          its share, and the row only while either box does; a box left alone
          spans it (ProfilePage.css). The two cases, nothing qualified and
          everything hidden, look the same on purpose. */}
      {(theyLikedRows.length > 0 || iLikedRows.length > 0) && (
        <div className="profile-page__divergence-row">
          {theyLikedRows.length > 0 && (
            <section className="profile-box family--mal">
              <h2 className="section-band">They liked it, I didn't</h2>
              <DivergenceList items={theyLikedRows} />
            </section>
          )}
          {iLikedRows.length > 0 && (
            <section className="profile-box family--mine">
              <h2 className="section-band">I liked it, they didn't</h2>
              <DivergenceList items={iLikedRows} />
            </section>
          )}
        </div>
      )}

      {rankingOverlay && (
        <RankingOverlay
          title={rankingOverlay.title}
          rows={rankingOverlay.rows}
          family={rankingOverlay.family}
          onClose={() => setRankingOverlay(null)}
        />
      )}
      {showHistory && <EditHistoryOverlay onClose={() => setShowHistory(false)} />}
      {watchingDaysOpen && (
        <WatchingDaysOverlay
          title={shownWatchingYear ? `Watching days — ${shownWatchingYear.year}` : 'Watching days'}
          watchingDays={shownWatchingYear?.watchingDays ?? null}
          placeholder={
            watchingDaysFailed ? (
              <LoadFailedNotice compact what="your watching days" onRetry={retryWatchingDays} />
            ) : watchingDaysData ? (
              <p className="profile-page__section-empty">No watching days yet.</p>
            ) : (
              <LoadingNotice />
            )
          }
          calendarYear={shownWatchingYear?.year}
          yearNav={
            shownWatchingYear && offeredWatchingYears.length > 1
              ? {
                  previous: offeredWatchingYears[offeredWatchingYears.indexOf(shownWatchingYear) - 1]?.year ?? null,
                  next: offeredWatchingYears[offeredWatchingYears.indexOf(shownWatchingYear) + 1]?.year ?? null,
                  onStep: stepWatchingDaysYear,
                }
              : undefined
          }
          items={watchingDaysData?.items ?? []}
          tab={watchingDaysTab}
          onTabChange={setWatchingDaysTab}
          selectedDay={watchingDaysDay}
          onSelectDay={setWatchingDaysDay}
          onClose={() => setWatchingDaysOpen(false)}
        />
      )}
      {showUnresolvedEpisodes && (
        <UnresolvedEpisodesOverlay
          entries={profile.episodeProgress.unresolvedAnime}
          onClose={() => setShowUnresolvedEpisodes(false)}
        />
      )}
      {showTopAnimeSelect && topAnime && (
        <AnimeRankOverlay
          mode="top"
          section={topAnime}
          mediaType={mediaType}
          mediaTypeLabel={MEDIA_TYPE_TABS.find((tab) => tab.value === mediaType)?.label ?? 'All'}
          onSaved={() => {
            setShowTopAnimeSelect(false)
            reloadTopAnime()
          }}
          onRankWholeLibrary={() => {
            setShowTopAnimeSelect(false)
            openRanking({ mediaType, onSaved: reloadTopAnime })
          }}
        />
      )}
      {scoreBoardOpen && (
        <ScoreBoardOverlay
          title="Score board — All time"
          groups={scoreGroupsOf(profile.scoreDistribution.items)}
          emptyMessage="Nothing scored yet."
          onClose={() => setScoreBoardOpen(false)}
        />
      )}
    </div>
  )
}
