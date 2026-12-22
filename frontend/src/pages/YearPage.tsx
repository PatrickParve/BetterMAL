import { Fragment, useEffect, useMemo, useRef, useState } from 'react'
import { Navigate, useSearchParams } from 'react-router-dom'
import { getYearPage, refreshYear } from '../api/client.ts'
import type { AnimeBrowseItemDto } from '../api/types.ts'
import { AnimeCard, AnimeCardMeta } from '../components/AnimeCard.tsx'
import { FilterMultiSelect } from '../components/FilterMultiSelect.tsx'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { UpdatingMark } from '../components/UpdatingMark.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { useDebouncedValue } from '../hooks/useDebouncedValue.ts'
import { useDelayedFlag } from '../hooks/useDelayedFlag.ts'
import { useHeldData } from '../hooks/useHeldData.ts'
import { usePageData } from '../hooks/usePageData.ts'
import { useCompleteLastRow } from '../hooks/useCompleteLastRow.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { useScrollReveal } from '../hooks/useScrollReveal.ts'
import { useOnDemandProbe, useSeasonBounds } from '../hooks/useSeasonBounds.ts'
import { MEDIA_TYPE_FILTER_OPTIONS, mediaTypeFilterOptions } from '../utils/anime.ts'
import { EARLIEST_YEAR, currentSeasonTarget, isAddressableYear, probeTarget, yearsInRange } from '../utils/browseRange.ts'
import './YearPage.css'

// Year page: every anime MAL classifies under any of the selected year's four
// seasons, combined into one grid (add-year-browser design D1 — the union is
// resolved server-side, not merged here). Its effect structure deliberately
// mirrors SeasonPage's: the read-then-refresh order (the cache-first
// whole-listing read, then the debounced MAL refresh, requested only once that
// read has landed so its outcome is judged against what the read found), the
// terminal state, the held listing across a step, and the guard/view split
// (design D2 of bound-browse-range-and-sorting) were each worked out on the
// season page and reproduced here rather than reinvented, sharing
// utils/browseRange.ts and hooks/useSeasonBounds.ts with it so the two pages'
// horizons can never drift apart. Sort, the type filter, and the in-my-list
// filter never trigger a read — they act on the already-loaded listing in
// place, sorting by the server-computed sortOrder key rather than
// reimplementing any ordering rule (design D2, D3 of add-year-browser).

interface YearReadState {
  items: AnimeBrowseItemDto[]
  totalCount: number
  lastFetchedAt: string | null
  hasListing: boolean
}

type SortKey = 'popularity' | 'malScore' | 'alphabetical' | 'myScore'

// What the visit's refresh is doing for one year: still running, or one of
// the four outcomes the endpoint reports.
type RefreshStatus = 'running' | 'fetched' | 'notListed' | 'skipped' | 'failed'

const SORT_OPTIONS: { value: SortKey; label: string }[] = [
  { value: 'popularity', label: 'Popularity' },
  { value: 'malScore', label: 'MAL score' },
  { value: 'alphabetical', label: 'Alphabetical' },
  { value: 'myScore', label: 'My score' },
]

const PAGE_SIZE = 24

// Mirrors SeasonPage's own debounce — worth four times as much here, since
// each skipped year is four season refreshes not started.
const REFRESH_DEBOUNCE_MS = 400

function isSortKey(value: string | null): value is SortKey {
  return value !== null && SORT_OPTIONS.some((option) => option.value === value)
}

// Carries every other search parameter over, setting only year — used by
// every replacement below so a rejected link that also names a sort or a
// type filter lands on the current year with those still applied (design D5).
function replacementUrl(searchParams: URLSearchParams, year: number): string {
  const params = new URLSearchParams(searchParams)
  params.set('year', String(year))
  return `/year?${params.toString()}`
}

// The route guard (design D2): decides, before anything mounts, whether the
// URL's year addresses a year a client may reach at all — the archive's
// earliest year through the navigable ceiling's year, at most one year ahead
// of the current one, and nothing further (design D3). A year at or before
// the current one is admitted immediately, since the ceiling can never fall
// below it; a later year waits on GET /api/season/bounds (rendering nothing
// meanwhile) and is then admitted or replaced with the current year via
// <Navigate replace>. The one exception is the year holding the horizon
// probe's own target: addressed directly and still past the ceiling, it earns
// a single on-demand MAL round trip (design D10a) rather than an outright
// refusal; any year later than that one is always replaced outright, with no
// request of any kind. Only once a target is settled does YearPageView — the
// page body, unchanged from before this split — ever mount.
export function YearPage() {
  const [searchParams] = useSearchParams()
  const current = useMemo(currentSeasonTarget, [])
  const { ceiling, isPending } = useSeasonBounds()

  const yearParam = searchParams.get('year')
  const parsedYear = yearParam === null ? NaN : Number(yearParam)
  const hasValidParam = Number.isInteger(parsedYear)
  const requestedYear = hasValidParam ? parsedYear : current.year

  const probeSeason = probeTarget(current)
  const isProbeYear = requestedYear === probeSeason.year
  const needsOnDemandProbe =
    hasValidParam && requestedYear > current.year && isProbeYear && !isPending && requestedYear > ceiling.year

  // Hooks must run unconditionally on every render, so this is always called
  // — it only actually fires a MAL round trip while needsOnDemandProbe is
  // true (task 4.7).
  const onDemandCeiling = useOnDemandProbe(needsOnDemandProbe)

  if (!hasValidParam || requestedYear < EARLIEST_YEAR) {
    return <Navigate to={replacementUrl(searchParams, current.year)} replace />
  }

  // The archive's earliest year through the current year: the ceiling can
  // never fall below it, so this is admitted with no wait.
  if (requestedYear <= current.year) {
    return <YearPageView year={requestedYear} />
  }

  // A future year: wait for the ceiling before deciding anything about it.
  if (isPending) return null

  if (isAddressableYear(requestedYear, ceiling.year)) {
    return <YearPageView year={requestedYear} />
  }

  // The one year past the ceiling a URL may still ask about — the year
  // holding the horizon probe's own target (design D10a).
  if (isProbeYear) {
    if (onDemandCeiling === null) return null
    if (onDemandCeiling.year >= requestedYear) {
      return <YearPageView year={requestedYear} />
    }
  }

  return <Navigate to={replacementUrl(searchParams, current.year)} replace />
}

function YearPageView({ year }: { year: number }) {
  const [searchParams, setSearchParams] = useSearchParams()
  const { ceiling } = useSeasonBounds()

  const sortParam = searchParams.get('sort')
  const inMyListParam = searchParams.get('inMyList')
  const typeParam = searchParams.get('type')

  const sort = isSortKey(sortParam) ? sortParam : 'popularity'
  const inMyList = inMyListParam !== '0'
  // The ticked types. Absent (null), empty ('') and a list of nothing all read
  // as none ticked, which is no restriction: `?type=tv,movie` is the only
  // shape that narrows. A link made while an empty `type` still meant None
  // therefore shows everything.
  const typeFilter = (typeParam ?? '').split(',').filter(Boolean)
  const { hideHentai } = useContentFilter()

  // Keyed on year/hideHentai: those are the only things a read depends on
  // now that sort and the two page filters act on the already-loaded listing
  // (design D1-D3). A different key is a different history snapshot,
  // restored with its own whole listing regardless of which sort or filter
  // was active when it was left.
  const yearKey = `year:${year}:${hideHentai}`
  const {
    data: yearData,
    failed: readFailed,
    retry: retryRead,
    setData: setYearData,
  } = usePageData<YearReadState>(yearKey, () =>
    getYearPage(year, { hideHentai }).then((page) => ({
      items: page.items,
      totalCount: page.totalCount,
      lastFetchedAt: page.lastFetchedAt,
      hasListing: page.hasListing,
    })),
  )
  // What the grid and the controls derived from it draw: this year's listing,
  // or the previous year's while this one loads. The terminal state below
  // still decides from `yearData`, this year's own read.
  const { shown: shownYear, stale } = useHeldData(yearData, readFailed)
  const holdingMuted = useDelayedFlag(stale)
  const items = shownYear?.items ?? []
  const lastFetchedAt = yearData?.lastFetchedAt ?? null
  const hasListing = yearData?.hasListing ?? false
  const readSettled = yearData !== null

  // Which year a refresh status belongs to travels with it, so one year's
  // status can never decide another year's terminal-state render, and nothing
  // has to reset it when the year changes: a status for a year other than the
  // one viewed simply reads as null.
  const [refresh, setRefresh] = useState<{ year: number; status: RefreshStatus } | null>(null)
  const refreshStatus = refresh?.year === year ? refresh.status : null
  const refreshing = refreshStatus === 'running'
  const sentinelRef = useRef<HTMLDivElement>(null)

  // Read by the refresh effect so it re-reads with whatever hideHentai is
  // current when it actually runs, not whatever was current when it was
  // scheduled, and applies the listing through the current year's setter.
  const hideHentaiRef = useRef(hideHentai)
  hideHentaiRef.current = hideHentai
  const setYearDataRef = useRef(setYearData)
  setYearDataRef.current = setYearData
  const lastFetchedAtRef = useRef(lastFetchedAt)
  lastFetchedAtRef.current = lastFetchedAt
  const viewedYearRef = useRef(year)
  viewedYearRef.current = year
  // The year a refresh was last requested for, so it is requested once per
  // visit however often the effect below re-runs.
  const refreshedYearRef = useRef<number | null>(null)

  // Filtered by the in-my-list and type controls, then sorted by the
  // server-computed sortOrder for the active sort — an integer compare on a
  // precomputed key, so no ordering rule (the my-score banding, the
  // alphabetical collation) is ever reimplemented here (design D3).
  const displayed = useMemo(() => {
    const filtered = items.filter((item) => {
      if (!inMyList && item.inMyList) return false
      if (typeFilter.length > 0 && !typeFilter.includes(item.mediaType ?? 'unknown')) return false
      return true
    })
    return [...filtered].sort((a, b) => (a.sortOrder?.[sort] ?? 0) - (b.sortOrder?.[sort] ?? 0))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [items, inMyList, sort, typeParam])

  // A view control restored like every other (useRestorableState), not plain
  // useState: it resets to PAGE_SIZE on a fresh visit, and a sort or filter
  // change already is one — each goes through setSearchParams, which mints a
  // new history entry, so this reseeds under its new location key with no
  // code resetting it explicitly (task 2.8 of an earlier change).
  const [visibleCount, setVisibleCount] = useRestorableState('visibleCount', PAGE_SIZE)
  const visibleItems = displayed.slice(0, visibleCount)
  // Tops the reveal up so its last row is never left with a lone card
  // (below the desktop breakpoint the auto-fill column count needn't divide the step).
  const gridRef = useCompleteLastRow(displayed, visibleCount, setVisibleCount)

  const firstUnwatchedIndex = sort === 'myScore' ? displayed.findIndex((item) => item.myScore === null) : -1

  // The page's terminal states, in the season page's own order (design D4 of
  // smooth-page-loading). The grid takes priority whenever there's anything to
  // show. A failed read of this year's own listing comes next, then the read
  // not yet having settled: no message about emptiness or about the refresh is
  // ever drawn while the read that would decide it is in flight. Once it has
  // settled, a cached-but-empty year reports why (no listing vs. filtered
  // out); otherwise the year has never been cached, so it's either waiting on
  // its first fetch from MAL or that fetch has settled and produced nothing.
  const refreshSettled = refreshStatus !== null && refreshStatus !== 'running'
  const terminalState:
    | 'grid'
    | 'readFailed'
    | 'loading'
    | 'filtersEmpty'
    | 'notListed'
    | 'fetching'
    | 'fetchFailed' =
    displayed.length > 0
      ? 'grid'
      : readFailed
        ? 'readFailed'
        : !readSettled
          ? 'loading'
          : lastFetchedAt !== null
            ? hasListing
              ? 'filtersEmpty'
              : 'notListed'
            : !refreshSettled
              ? 'fetching'
              : 'fetchFailed'

  // The updating dot says that the anime on screen are being brought up to
  // date, so it is drawn only over a grid. A year waiting on its first fetch
  // has its 'fetching' notice for that same request, and both would describe
  // it. The refresh settling within the delay leaves no trace on screen.
  const showUpdating = useDelayedFlag(refreshing && terminalState === 'grid')

  // Built from the addressable range's own two ends alone (design D1) — the
  // guard above has already confirmed `year` sits inside it, so no widening
  // against the viewed year is needed here anymore. This is the allocation
  // that used to be sized by the URL's own year value.
  const yearOptions = useMemo(() => yearsInRange(EARLIEST_YEAR, ceiling.year), [ceiling.year])

  // Every media type present in the whole loaded listing — filtering is
  // client-side now, so selecting one type can no longer hide the others
  // from this picker; no accumulation workaround is needed.
  const typeOptions = useMemo(() => mediaTypeFilterOptions(items.map((item) => item.mediaType)), [items])

  function setYear(next: number) {
    setSearchParams((prev) => {
      const params = new URLSearchParams(prev)
      params.set('year', String(next))
      return params
    })
  }

  function setSort(next: SortKey) {
    setSearchParams((prev) => {
      const params = new URLSearchParams(prev)
      params.set('sort', next)
      return params
    })
  }

  function setInMyList(next: boolean) {
    setSearchParams((prev) => {
      const params = new URLSearchParams(prev)
      if (next) params.delete('inMyList')
      else params.set('inMyList', '0')
      return params
    })
  }

  function setTypeFilter(next: string[]) {
    setSearchParams((prev) => {
      const params = new URLSearchParams(prev)
      if (next.length === 0) params.delete('type')
      else params.set('type', next.join(','))
      return params
    })
  }

  // Visit-triggered background refresh: keyed on the year alone (via the
  // debounced value below) so sort/filter changes never cause a MAL fetch.
  // Debounced so arrow-stepping through years only refreshes the one settled
  // on; the very first render's value is applied immediately since
  // useDebouncedValue seeds its state with the initial value.
  const debouncedYear = useDebouncedValue(year, REFRESH_DEBOUNCE_MS)

  // Requested once the page's own read of the year has landed — see the
  // header. A restore seeds `yearData`, so it is requested at once; a read
  // that failed requests nothing, and the retry that succeeds requests it
  // then. Nothing here is cancelled when the year changes: a status is
  // recorded against the year it was requested for (above), and a listing is
  // applied only while that year is the one viewed.
  useEffect(() => {
    if (!readSettled || debouncedYear !== year) return
    if (refreshedYearRef.current === year) return
    refreshedYearRef.current = year

    const requested = year
    setRefresh({ year: requested, status: 'running' })

    // A refresh for a year since left must not overwrite the status of the
    // year now being refreshed.
    function settle(status: RefreshStatus) {
      setRefresh((prev) => (prev === null || prev.year === requested ? { year: requested, status } : prev))
    }

    refreshYear(requested)
      .then((result) => {
        // Re-read on fetched/notListed (new data, or the fact settled). On
        // skipped (already fetched today by someone else) only when the read
        // above found nothing cached — the cross-tab race where another tab's
        // fetch landed between this tab's own cache read and its refresh
        // call. Never on failed: the cached page, if any, is left exactly as
        // it is. Since the whole listing is read at once, this re-read can
        // never leave the grid showing fewer anime than it was showing
        // (design D1).
        const shouldReread =
          result.outcome === 'fetched' ||
          result.outcome === 'notListed' ||
          (result.outcome === 'skipped' && lastFetchedAtRef.current === null)
        if (!shouldReread) {
          settle(result.outcome)
          return undefined
        }

        return getYearPage(requested, { hideHentai: hideHentaiRef.current }).then((page) => {
          if (viewedYearRef.current === requested) {
            setYearDataRef.current({
              items: page.items,
              totalCount: page.totalCount,
              lastFetchedAt: page.lastFetchedAt,
              hasListing: page.hasListing,
            })
          }
          // After the listing is in, so the terminal state never passes
          // through "not listed" or "couldn't be fetched" mid-sequence.
          settle(result.outcome)
        })
      })
      .catch(() => {
        // A failed refresh leaves the cached page exactly as it is — no
        // error is surfaced, the indicator just clears.
        settle('failed')
      })
  }, [readSettled, debouncedYear, year])

  // Reveal more of the already-loaded, already-filtered-and-sorted listing
  // once the sentinel enters view — no network call. The reveal is
  // load-bearing rather than decorative: the whole year is already loaded,
  // and slicing to visibleCount is what keeps a 1,200-card year from
  // rendering (and painting every poster) in one go.
  useScrollReveal(sentinelRef, displayed.length, PAGE_SIZE, setVisibleCount)

  return (
    <div className="year-page">
      <div className="year-page__header">
        <h1 className="year-page__title">Yearly anime</h1>

        <div className="year-page__center">
          <div className="year-page__nav">
            <button
              type="button"
              onClick={() => setYear(year - 1)}
              aria-label="Previous year"
              disabled={year <= EARLIEST_YEAR}
            >
              &lsaquo;
            </button>
            <span className="year-page__label">
              <UpdatingMark active={showUpdating} words="Updating this year from MyAnimeList">
                {year}
              </UpdatingMark>
            </span>
            <button
              type="button"
              onClick={() => setYear(year + 1)}
              aria-label="Next year"
              disabled={year >= ceiling.year}
            >
              &rsaquo;
            </button>
          </div>
          <div className="year-page__jump">
            <select
              className="year-page__sort"
              value={year}
              onChange={(event) => setYear(Number(event.target.value))}
              aria-label="Jump to year"
            >
              {yearOptions.map((option) => (
                <option key={option} value={option}>
                  {option}
                </option>
              ))}
            </select>
          </div>
        </div>

        <div className="year-page__controls">
          <select
            className="year-page__sort"
            value={sort}
            onChange={(event) => setSort(event.target.value as SortKey)}
            aria-label="Sort year anime"
          >
            {SORT_OPTIONS.map((option) => (
              <option key={option.value} value={option.value}>
                {option.label}
              </option>
            ))}
          </select>
          <FilterMultiSelect
            label="Type"
            options={typeOptions}
            widthOptions={MEDIA_TYPE_FILTER_OPTIONS}
            selected={typeFilter}
            onChange={setTypeFilter}
          />
          <label className="year-page__checkbox">
            <input type="checkbox" checked={inMyList} onChange={(event) => setInMyList(event.target.checked)} />
            In my list
          </label>
        </div>
      </div>

      {terminalState === 'grid' && (
        <div ref={gridRef} className={holdingMuted ? 'year-page__grid held-content--muted' : 'year-page__grid'}>
          {visibleItems.map((item, index) => (
            <Fragment key={item.animeId}>
              {index === firstUnwatchedIndex && index > 0 && <div className="year-page__divider">Unwatched</div>}
              <AnimeCard
                animeId={item.animeId}
                title={item.title}
                englishTitle={item.englishTitle}
                pictureUrl={item.pictureUrl}
                className="anime-card--fluid"
              >
                <AnimeCardMeta mediaType={item.mediaType} totalEpisodes={item.totalEpisodes} malScore={item.malScore} />
              </AnimeCard>
            </Fragment>
          ))}
        </div>
      )}
      {terminalState === 'readFailed' && <LoadFailedNotice what="this year" onRetry={retryRead} />}
      {terminalState === 'filtersEmpty' && <p className="year-page__empty">No anime match the current filters.</p>}
      {terminalState === 'notListed' && <p className="year-page__empty">MyAnimeList hasn't listed this year yet.</p>}
      {terminalState === 'fetchFailed' && (
        <p className="year-page__empty">
          This year couldn't be fetched from MyAnimeList — it'll be retried next time you open it.
        </p>
      )}

      <div ref={sentinelRef} className="year-page__sentinel" />
      {/* One notice across both waits, so the delay isn't restarted when the
          read lands and the page moves on to waiting for MAL: only the words change. */}
      <LoadingNotice
        active={terminalState === 'loading' || terminalState === 'fetching'}
        className="year-page__loading"
      >
        {terminalState === 'fetching' ? 'Fetching this year from MyAnimeList…' : 'Loading…'}
      </LoadingNotice>
    </div>
  )
}
