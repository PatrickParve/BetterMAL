import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type ChangeEvent,
  type Dispatch,
  type SetStateAction,
  type SubmitEvent,
} from 'react'
import {
  ApiError,
  fetchCompareAnime,
  fetchCompareMalList,
  getMyList,
  lookupCompareAnime,
  updateEntry,
} from '../api/client.ts'
import type { CompareAnimeDto, CompareAnimeLookupDto, MyListItemDto } from '../api/types.ts'
import { CompareCard, type CompareCardAction } from '../components/CompareCard.tsx'
import { CompareStats } from '../components/CompareStats/CompareStats.tsx'
import { FilterMultiSelect } from '../components/FilterMultiSelect.tsx'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { StableLabel } from '../components/StableLabel.tsx'
import { useActionFailure } from '../context/ActionFailureContext.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { useEntryEditor } from '../context/EntryEditorContext.tsx'
import { useCompleteLastRow } from '../hooks/useCompleteLastRow.ts'
import { useDelayedFlag } from '../hooks/useDelayedFlag.ts'
import { usePageData } from '../hooks/usePageData.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { useScrollReveal } from '../hooks/useScrollReveal.ts'
import { clearHeldList, getHeldList, holdList, subscribeHeldList, type ComparedList } from '../state/compareList.ts'
import { MEDIA_TYPE_FILTER_OPTIONS } from '../utils/anime.ts'
import {
  buildCompareRows,
  buildSections,
  cardRows,
  COMPARE_SORT_OPTIONS,
  COMPARE_TYPE_LABELS,
  COMPARE_TYPES,
  countByType,
  DEFAULT_COMPARE_SORT,
  filterRows,
  summarize,
  typeFilterOptions,
  type CompareEdits,
  type ComparePins,
  type CompareRow,
  type CompareSortKey,
  type CompareType,
} from '../utils/compare.ts'
import { readListFile } from '../utils/compareFile.ts'
import { sideStats, statsEntries } from '../utils/compareStats.ts'
import type { TasteBasis } from '../utils/tasteRankings.ts'
import './ComparePage.css'

// The reveal step, as on the Season and Year pages: four rows at six across.
const PAGE_SIZE = 24

const EMPTY_LOOKUP: CompareAnimeLookupDto = { items: [], missingIds: [] }
const NO_PINS: ComparePins = {}

const COMPARE = 'Compare'
const GETTING_LIST = 'Getting list…'
// Said when the answer gives no reason of its own: the app itself failed.
const LIST_NOT_READ = "The list couldn't be read. Try again in a moment."

function FindGlyph() {
  return (
    <svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      <circle cx="10.5" cy="10.5" r="6.5" />
      <line x1="15.5" y1="15.5" x2="21" y2="21" />
    </svg>
  )
}

// The compare page (add-list-comparison): someone else's list set beside my list. It
// comes from a list file, read here in the browser, or by MyAnimeList user name, read by
// the server, since a page can't ask MyAnimeList itself (compare-with-a-mal-user
// design.md D1). Either is held for the tab (state/compareList.ts) and compared the same
// way; only its anime ids then reach the server, to look up what a card shows (design
// D1, D2). Every anime of either list falls into one of six types, each a section of
// cards, and the stats, chips, find, Type filter and sort all work over rows built here
// (utils/compare.ts).
export function ComparePage() {
  const held = useSyncExternalStore(subscribeHeldList, getHeldList)
  const token = held?.token ?? 0
  const { hideHentai } = useContentFilter()

  // ---- reading a list -------------------------------------------------------
  // Each read, of a file or of a user's list, gets a number, so a slow read overtaken
  // by a later one is dropped. A user's list is read by the server, so its read is also
  // cancelled there: by the next read, by Clear and by leaving the page
  // (compare-with-a-mal-user design.md D11). A refusal leaves whatever is held
  // (list-comparison "A refusal keeps the held comparison"); its own number re-mounts
  // the alert, so a second refusal with the same words is announced again.
  const readSeqRef = useRef(0)
  const userReadRef = useRef<AbortController | null>(null)
  const [readingUser, setReadingUser] = useState<string | null>(null) // the name being read
  const [refusal, setRefusal] = useState<{ seq: number; from: 'file' | 'user'; message: string } | null>(null)
  const startRead = useCallback(() => {
    userReadRef.current?.abort()
    setReadingUser(null)
    return ++readSeqRef.current
  }, [])
  useEffect(() => () => userReadRef.current?.abort(), [])

  const takeFile = useCallback(
    async (file: File) => {
      const seq = startRead()
      const result = await readListFile(file)
      if (seq !== readSeqRef.current) return
      if (!result.ok) {
        setRefusal({ seq, from: 'file', message: result.message })
        return
      }
      setRefusal(null)
      holdList(result)
    },
    [startRead],
  )

  // The name lives in this state alone: never in an address, nor in browser storage.
  const [typedUser, setTypedUser] = useState('')
  const userName = typedUser.trim()
  // Nothing is typed, or it is the name being read.
  const compareOff = userName === '' || userName === readingUser
  async function takeUserList(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    if (compareOff) return
    const seq = startRead()
    const read = new AbortController()
    userReadRef.current = read
    setReadingUser(userName)
    setRefusal(null)

    let entries: ComparedList['entries'] | null = null
    let reason: string | null = null
    try {
      entries = (await fetchCompareMalList(userName, read.signal)).entries
    } catch (err) {
      reason = err instanceof ApiError ? err.reason : null
    }
    if (read.signal.aborted) return
    setReadingUser(null)
    if (entries === null) {
      setRefusal({ seq, from: 'user', message: reason ?? LIST_NOT_READ })
      return
    }
    // Another name typed meanwhile is the next one to compare, and stays.
    setTypedUser((typed) => (typed.trim() === userName ? '' : typed))
    holdList({ kind: 'malUser', label: { name: `${userName}'s MyAnimeList list`, detail: null }, entries })
  }

  const fileInputRef = useRef<HTMLInputElement>(null)
  function chooseFile() {
    fileInputRef.current?.click()
  }
  function handleFileInput(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0]
    // Cleared so that choosing the same file again still reads it.
    event.target.value = ''
    if (file) void takeFile(file)
  }
  function clearList() {
    startRead()
    setRefusal(null)
    clearHeldList()
  }

  // A file dragged anywhere over the page is taken where it is dropped (design
  // D13): the drop area when nothing is held, and once a list is held a drop
  // replaces it. The listeners are on the window so the whole page, navbar
  // included, takes it, and a count of entries and leaves tells when the drag has
  // left the window. Only a drag carrying files counts, so dragging a link or
  // text on the page shows nothing.
  const [dragging, setDragging] = useState(false)
  const takeFileRef = useRef(takeFile)
  takeFileRef.current = takeFile
  useEffect(() => {
    let depth = 0
    const carriesFiles = (event: DragEvent) => event.dataTransfer?.types.includes('Files') ?? false
    function onDragEnter(event: DragEvent) {
      if (!carriesFiles(event)) return
      event.preventDefault()
      depth++
      setDragging(true)
    }
    function onDragOver(event: DragEvent) {
      if (!carriesFiles(event)) return
      event.preventDefault()
      if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
    }
    function onDragLeave(event: DragEvent) {
      if (!carriesFiles(event)) return
      depth = Math.max(0, depth - 1)
      if (depth === 0) setDragging(false)
    }
    function onDrop(event: DragEvent) {
      if (!carriesFiles(event)) return
      event.preventDefault()
      depth = 0
      setDragging(false)
      const file = event.dataTransfer?.files[0]
      if (file) void takeFileRef.current(file)
    }
    window.addEventListener('dragenter', onDragEnter)
    window.addEventListener('dragover', onDragOver)
    window.addEventListener('dragleave', onDragLeave)
    window.addEventListener('drop', onDrop)
    return () => {
      window.removeEventListener('dragenter', onDragEnter)
      window.removeEventListener('dragover', onDragOver)
      window.removeEventListener('dragleave', onDragLeave)
      window.removeEventListener('drop', onDrop)
    }
  }, [])

  // ---- the two reads (design D13) ------------------------------------------
  // My list, read whether or not another list is held, and the held list's anime,
  // keyed by its token so each list has its own lookup. An empty list has nothing
  // to look up.
  const {
    data: myList,
    failed: myListFailed,
    retry: retryMyList,
    reload: reloadMyList,
  } = usePageData<MyListItemDto[]>('my-list', getMyList)
  const {
    data: lookup,
    failed: lookupFailed,
    retry: retryLookup,
  } = usePageData<CompareAnimeLookupDto | null>(`lookup:${token}`, () => {
    if (held === null) return Promise.resolve(null)
    const ids = held.list.entries.map((entry) => entry.animeId)
    return ids.length === 0 ? Promise.resolve(EMPTY_LOOKUP) : lookupCompareAnime(ids)
  })
  const ready = held !== null && myList !== null && lookup !== null

  // ---- the controls, restored on Back --------------------------------------
  const [types, setTypes] = useRestorableState<CompareType[]>('types', [])
  const [query, setQuery] = useRestorableState('query', '')
  const [mediaTypes, setMediaTypes] = useRestorableState<string[]>('mediaTypes', [])
  const [sort, setSort] = useRestorableState<CompareSortKey>('sort', DEFAULT_COMPARE_SORT)

  // Everything that changes which cards show, or their order. The token is in it
  // too: a new list is a new comparison.
  const viewIdentity = JSON.stringify([token, types, query, mediaTypes, sort, hideHentai])
  const viewIdentityRef = useRef(viewIdentity)
  viewIdentityRef.current = viewIdentity

  // How far the reveal has gone, and the pins, each kept with the view they
  // belong to. A new view reads as the first step and no pins in the very render
  // that brings it, so the old count's worth of cards is never drawn against it,
  // and the layout effect below stores that, so going back to an earlier view
  // starts over too. Neither is reset during render, as My list resets its own: a
  // reveal step still queued from before a control change would then be applied
  // over the reset, and bring the old count back.
  const [reveal, setReveal] = useRestorableState<{ view: string; count: number }>('reveal', {
    view: viewIdentity,
    count: PAGE_SIZE,
  })
  const visibleCount = reveal.view === viewIdentity ? reveal.count : PAGE_SIZE
  const setVisibleCount = useCallback<Dispatch<SetStateAction<number>>>(
    (update) =>
      setReveal((prev) => {
        const count = prev.view === viewIdentity ? prev.count : PAGE_SIZE
        return { view: viewIdentity, count: typeof update === 'function' ? update(count) : update }
      }),
    [setReveal, viewIdentity],
  )
  // Where a card was when it was added or saved from (design D10). Not restored:
  // opening the page again places every card by my entries.
  const [pinState, setPinState] = useState<{ view: string; pins: ComparePins }>({ view: viewIdentity, pins: NO_PINS })
  const pins = pinState.view === viewIdentity ? pinState.pins : NO_PINS
  useLayoutEffect(() => {
    setReveal((prev) => (prev.view === viewIdentity ? prev : { view: viewIdentity, count: PAGE_SIZE }))
    setPinState((prev) => (prev.view === viewIdentity ? prev : { view: viewIdentity, pins: NO_PINS }))
  }, [viewIdentity, setReveal])

  // Adds and editor saves made from cards, over my list until the next read of
  // it. Kept with the page's history entry, so Back shows them before that read
  // lands; dropped when a read of my list lands, which holds them by then.
  const [myEdits, setMyEdits] = useRestorableState<CompareEdits>('myEdits', {})
  const [myEditsBasis, setMyEditsBasis] = useState(myList)
  if (myList !== myEditsBasis) {
    setMyEditsBasis(myList)
    if (Object.keys(myEdits).length > 0) setMyEdits({})
  }

  // Anime fetched from MyAnimeList on this page, and those MyAnimeList hasn't got.
  // Kept with the history entry too, so Back carries on without fetching the done
  // ones again before the lookup's own refresh lands.
  const [fetched, setFetched] = useRestorableState<Readonly<Record<number, CompareAnimeDto>>>('fetched', {})
  const [notOnMal, setNotOnMal] = useRestorableState<readonly number[]>('notOnMal', [])

  // A new list while edits are held: read my list again, so an anime added from
  // the earlier one is drawn from my list even when the new one doesn't hold it.
  const myEditsRef = useRef(myEdits)
  myEditsRef.current = myEdits
  const lastTokenRef = useRef(token)
  useEffect(() => {
    if (lastTokenRef.current === token) return
    lastTokenRef.current = token
    if (token !== 0 && Object.keys(myEditsRef.current).length > 0) void reloadMyList()
  }, [token, reloadMyList])

  // ---- the comparison --------------------------------------------------------
  const lookupById = useMemo(() => new Map((lookup?.items ?? []).map((item) => [item.animeId, item])), [lookup])
  // Every anime of both lists (add-compare-stats design.md D3), and the cards among
  // them: Hide NSFW leaves out the card of an Rx anime only the other list holds.
  const rows = useMemo(
    () =>
      ready
        ? buildCompareRows({
            myList,
            myEdits,
            fileEntries: held.list.entries,
            lookup: lookupById,
            fetched,
            pins,
          })
        : [],
    [ready, myList, myEdits, held, lookupById, fetched, pins],
  )
  const cards = useMemo(() => cardRows(rows, hideHentai), [rows, hideHentai])
  // The score gaps, over the whole comparison whatever the controls show (design D4).
  // An anime scored on both sides is in my list, so they read the same either way.
  const summary = useMemo(() => summarize(rows), [rows])
  // The stats (add-compare-stats design.md D1, D3, D10): each side's figures over every
  // row holding that side, before Hide NSFW and the controls, so neither changes them.
  // Worked out again whenever the rows change, as when a fetched anime lands; never
  // stored, so Back shows them as soon as the rows are back. Only the two tabs are.
  const stats = useMemo(
    () => (ready ? { mine: sideStats(statsEntries(rows, 'mine')), theirs: sideStats(statsEntries(rows, 'theirs')) } : null),
    [ready, rows],
  )
  const [genresBasis, setGenresBasis] = useRestorableState<TasteBasis>('genresBasis', 'count')
  const [studiosBasis, setStudiosBasis] = useRestorableState<TasteBasis>('studiosBasis', 'count')
  const counts = useMemo(() => countByType(cards), [cards])
  const typeOptions = useMemo(() => typeFilterOptions(cards, mediaTypes), [cards, mediaTypes])
  // Under the controls.
  const filtered = useMemo(() => filterRows(cards, { types, query, mediaTypes }), [cards, types, query, mediaTypes])
  const sections = useMemo(() => buildSections(filtered, sort), [filtered, sort])

  // One reveal budget spent section by section (design D7), as My list spends
  // its own across status groups. Sections past the budget aren't drawn yet, so
  // the sentinel sits under the last card drawn. A section's heading still gives
  // its full count.
  const sentinelRef = useRef<HTMLDivElement>(null)
  // A new setter per view and per step, so the reveal's observer is made again
  // after each of them, and a new observer reports at once whether the end of the
  // page is in view. One kept from before reports only the end coming into view or
  // leaving it, and the end can stay in view throughout: a sort changed while
  // scrolled to the bottom puts the count back at the first step, and the scroll
  // position follows the page as it grows again, so after one step nothing more
  // would be revealed.
  const revealMore = useCallback<Dispatch<SetStateAction<number>>>(
    (update) => setVisibleCount(update),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [setVisibleCount, visibleCount],
  )
  useScrollReveal(sentinelRef, filtered.length, PAGE_SIZE, revealMore)
  const visibleSections = useMemo(() => {
    let remaining = visibleCount
    const shown: { type: CompareType; rows: CompareRow[]; visibleRows: CompareRow[]; partial: boolean }[] = []
    for (const section of sections) {
      if (remaining <= 0) break
      const count = Math.min(section.rows.length, remaining)
      remaining -= count
      shown.push({ ...section, visibleRows: section.rows.slice(0, count), partial: count < section.rows.length })
    }
    return shown
  }, [sections, visibleCount])
  // Tops the reveal up so the last row drawn is never left with a lone card. It
  // watches the grid of the section where the budget runs out; when the budget
  // ends on a section's last card, no grid is watched, since that short row is
  // where the section ends.
  const lastRowRef = useCompleteLastRow(filtered, visibleCount, setVisibleCount)

  // ---- anime to fetch from MyAnimeList (design D8, add-compare-stats D6) -----
  // The ids still to fetch, read through a ref, so the loop below picks its next
  // anime from what is on screen now without restarting on every control change:
  //   1. anime the app has never stored, in the order the page shows them, then
  //      any the controls hide;
  //   2. then stored anime without the details the stats read, in the order the
  //      page shows them, then any the controls hide;
  //   3. then those whose cards Hide NSFW hides, which the stats still count.
  // An anime in my list is never fetched for its details: its row reads them from
  // the my-list read.
  const notOnMalSet = useMemo(() => new Set(notOnMal), [notOnMal])
  const myListIds = useMemo(() => new Set((myList ?? []).map((item) => item.animeId)), [myList])
  const stillMissing = useMemo(() => {
    if (!ready) return []
    const order: number[] = []
    const seen = new Set<number>()
    const add = (id: number) => {
      if (seen.has(id) || notOnMalSet.has(id) || id in fetched) return
      seen.add(id)
      order.push(id)
    }
    const lacksDetails = (id: number) => lookupById.get(id)?.hasDetails === false && !myListIds.has(id)
    for (const section of sections) {
      for (const row of section.rows) if (!row.stored) add(row.animeId)
    }
    for (const id of lookup.missingIds) add(id)
    for (const section of sections) {
      for (const row of section.rows) if (lacksDetails(row.animeId)) add(row.animeId)
    }
    const cardIds = new Set(cards.map((row) => row.animeId))
    for (const item of lookup.items) if (cardIds.has(item.animeId) && lacksDetails(item.animeId)) add(item.animeId)
    for (const item of lookup.items) if (lacksDetails(item.animeId)) add(item.animeId)
    return order
  }, [ready, sections, cards, lookup, lookupById, fetched, notOnMalSet, myListIds])
  const stillMissingRef = useRef(stillMissing)
  stillMissingRef.current = stillMissing

  const [fetchProgress, setFetchProgress] = useState<{ total: number; done: number } | null>(null)
  const [fetchFailed, setFetchFailed] = useState(false)
  const [fetchRun, setFetchRun] = useState(0)
  const showFetchProgress = useDelayedFlag(fetchProgress !== null)

  // One loop while the page is open with a list held and both reads in. One anime
  // at a time; a 404 is noted and passed over for this visit, and any other
  // failure stops the loop until Try again. Leaving the page stops it: the fetch
  // under way finishes on the server, and nothing further is started. The first
  // fetch waits a turn, so React's development double mount can't send it twice.
  // A new list starts a new loop while the last one's fetch may still be under
  // way: that answer is still kept, since it is about the anime and not the list,
  // and the new loop leaves that anime to it rather than asking twice.
  const inFlightRef = useRef(new Set<number>())
  useEffect(() => {
    if (!ready) return
    let cancelled = false
    const tried = new Set<number>()
    const inFlight = inFlightRef.current
    void (async () => {
      await new Promise((resolve) => setTimeout(resolve, 0))
      let done = 0
      for (;;) {
        if (cancelled) return
        const next = stillMissingRef.current.find((id) => !tried.has(id) && !inFlight.has(id))
        if (next === undefined) break
        tried.add(next)
        setFetchProgress({ total: done + stillMissingRef.current.filter((id) => !tried.has(id)).length + 1, done })
        inFlight.add(next)
        try {
          const anime = await fetchCompareAnime(next)
          if (anime) setFetched((prev) => ({ ...prev, [next]: anime }))
          else setNotOnMal((prev) => [...prev, next])
          if (cancelled) return
          done++
        } catch {
          if (cancelled) return
          setFetchFailed(true)
          break
        } finally {
          inFlight.delete(next)
        }
      }
      setFetchProgress(null)
    })()
    return () => {
      cancelled = true
      setFetchProgress(null)
    }
  }, [ready, token, fetchRun, setFetched, setNotOnMal])

  function retryFetch() {
    setFetchFailed(false)
    setFetchRun((run) => run + 1)
  }

  // ---- Plan to watch and Edit (design D10) ---------------------------------
  const { openEditor } = useEntryEditor()
  const reportFailure = useActionFailure()
  const [adding, setAdding] = useState<ReadonlySet<number>>(() => new Set())
  const addingRef = useRef(adding)
  addingRef.current = adding

  const addToPlanToWatch = useCallback(
    async (row: CompareRow) => {
      if (addingRef.current.has(row.animeId)) return
      const pressedIn = viewIdentityRef.current
      setAdding((prev) => new Set(prev).add(row.animeId))
      try {
        const saved = await updateEntry(row.animeId, {})
        setMyEdits((prev) => ({ ...prev, [row.animeId]: saved }))
        // The card stays where it was pressed, unless a control has changed since:
        // the pins are then another view's, and this one is left out.
        setPinState((prev) => (prev.view === pressedIn ? { view: pressedIn, pins: { ...prev.pins, [row.animeId]: row.type } } : prev))
      } catch (err) {
        reportFailure({
          title: `Couldn't add ${row.displayTitle} to your list`,
          reason: err instanceof ApiError ? err.reason : null,
        })
      } finally {
        setAdding((prev) => {
          const next = new Set(prev)
          next.delete(row.animeId)
          return next
        })
      }
    },
    [setMyEdits, reportFailure],
  )

  const openEdit = useCallback(
    (row: CompareRow) => {
      if (!row.entry) return
      openEditor({
        animeId: row.animeId,
        animeTitle: row.displayTitle,
        totalEpisodes: row.totalEpisodes,
        airingStatus: row.airingStatus,
        episodesAired: row.episodesAired,
        mediaType: row.mediaType,
        entry: row.entry,
        onSaved: (saved) => setMyEdits((prev) => ({ ...prev, [row.animeId]: saved })),
        onDeleted: () => setMyEdits((prev) => ({ ...prev, [row.animeId]: null })),
      })
    },
    [openEditor, setMyEdits],
  )

  function actionFor(row: CompareRow): CompareCardAction {
    if (row.type !== 'theirsOnly' || !row.stored) return null
    return row.entry ? 'edit' : 'add'
  }

  // ---- the controls' handlers ---------------------------------------------
  const isOffDefault = types.length > 0 || query !== '' || mediaTypes.length > 0 || sort !== DEFAULT_COMPARE_SORT
  function resetControls() {
    setTypes([])
    setQuery('')
    setMediaTypes([])
    setSort(DEFAULT_COMPARE_SORT)
  }
  // A chip toggles its own type; unpicking the last one leaves none picked, which
  // is All.
  function toggleType(type: CompareType) {
    setTypes((prev) => (prev.includes(type) ? prev.filter((picked) => picked !== type) : [...prev, type]))
  }
  const findInputRef = useRef<HTMLInputElement>(null)

  // ---- rendering -----------------------------------------------------------
  function renderComparison() {
    // A read that failed is a failure, never an empty comparison (D13).
    if (myListFailed || lookupFailed) {
      return (
        <>
          {myListFailed && <LoadFailedNotice what="your list" onRetry={retryMyList} />}
          {lookupFailed && <LoadFailedNotice what="the anime in this list" onRetry={retryLookup} />}
        </>
      )
    }
    if (!ready) return <LoadingNotice className="compare-page__loading" />
    if (rows.length === 0) {
      return (
        <div className="compare-page__empty-block">
          <p className="compare-page__empty-primary">There's nothing to compare: both lists are empty.</p>
        </div>
      )
    }

    return (
      <>
        {/* The fetch's progress hangs just above the stats without taking room of
            its own, as the Year page's updating dot does: drawn in the flow, it
            would arrive after a Back had restored the scroll, and move every card
            down. */}
        <div className="compare-page__stats">
          {showFetchProgress && fetchProgress && (
            <p className="compare-page__fetch-progress">
              Getting anime from MyAnimeList… {fetchProgress.done} of {fetchProgress.total}
            </p>
          )}
          {stats && (
            <CompareStats
              mine={stats.mine}
              theirs={stats.theirs}
              summary={summary}
              genresBasis={genresBasis}
              onGenresBasis={setGenresBasis}
              studiosBasis={studiosBasis}
              onStudiosBasis={setStudiosBasis}
            />
          )}
        </div>

        <div className="compare-page__chips" role="group" aria-label="Show types (multi-select)">
          <button
            type="button"
            aria-pressed={types.length === 0}
            className={`compare-page__chip${types.length === 0 ? ' compare-page__chip--active' : ''}`}
            onClick={() => setTypes([])}
          >
            All
          </button>
          {COMPARE_TYPES.map((type) => {
            const picked = types.includes(type)
            return (
              <button
                key={type}
                type="button"
                aria-pressed={picked}
                disabled={counts[type] === 0 && !picked}
                className={`compare-page__chip${picked ? ' compare-page__chip--active' : ''}`}
                onClick={() => toggleType(type)}
              >
                {COMPARE_TYPE_LABELS[type]} <span className="compare-page__chip-count">{counts[type]}</span>
              </button>
            )
          })}
          {/* At the row's far end, as on My list, so it appearing moves nothing. */}
          <div className="compare-page__chips-actions">
            {isOffDefault && (
              <button type="button" className="compare-page__button compare-page__button--filled" onClick={resetControls}>
                Reset filters &amp; sort
              </button>
            )}
          </div>
        </div>

        <div className="compare-page__controls">
          <div className={`compare-page__find${query !== '' ? ' compare-page__find--active' : ''}`}>
            <FindGlyph />
            <input
              ref={findInputRef}
              type="text"
              className="compare-page__find-input"
              placeholder="Find by title…"
              value={query}
              onChange={(event) => setQuery(event.target.value)}
              aria-label="Find by title"
            />
            {query !== '' && (
              <button
                type="button"
                className="compare-page__find-clear"
                aria-label="Clear find by title"
                onClick={() => {
                  setQuery('')
                  findInputRef.current?.focus()
                }}
              >
                &times;
              </button>
            )}
          </div>
          <FilterMultiSelect
            label="Type"
            options={typeOptions}
            widthOptions={MEDIA_TYPE_FILTER_OPTIONS}
            selected={mediaTypes}
            onChange={setMediaTypes}
          />
          <label className="compare-page__sort">
            <span className="compare-page__sort-label">Sort by</span>
            <select className="compare-page__select" value={sort} onChange={(event) => setSort(event.target.value as CompareSortKey)}>
              {COMPARE_SORT_OPTIONS.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
          </label>
        </div>

        {fetchFailed && stillMissing.length > 0 && (
          <div className="compare-page__fetch-failed" role="alert">
            <span>Couldn't get {stillMissing.length} anime from MyAnimeList.</span>
            <button type="button" className="compare-page__button" onClick={retryFetch}>
              Try again
            </button>
          </div>
        )}

        {filtered.length === 0 ? (
          <div className="compare-page__empty-block">
            <p className="compare-page__empty-primary">Nothing matches these filters</p>
            <button type="button" className="compare-page__button compare-page__button--filled" onClick={resetControls}>
              Reset filters &amp; sort
            </button>
          </div>
        ) : (
          visibleSections.map((section) => (
            <section key={section.type} className="compare-page__section">
              <h2 className="compare-page__section-title">
                {COMPARE_TYPE_LABELS[section.type]}{' '}
                <span className="compare-page__section-count">({section.rows.length})</span>
              </h2>
              <div ref={section.partial ? lastRowRef : undefined} className="compare-page__grid">
                {section.visibleRows.map((row) => (
                  <CompareCard
                    key={row.animeId}
                    row={row}
                    action={actionFor(row)}
                    adding={adding.has(row.animeId)}
                    onAdd={addToPlanToWatch}
                    onEdit={openEdit}
                  />
                ))}
              </div>
            </section>
          ))
        )}
      </>
    )
  }

  const label = held?.list.label
  const listCount = held?.list.entries.length ?? 0
  const refusalLine = refusal && (
    <p key={refusal.seq} className="compare-page__refusal" role="alert">
      {refusal.message}
    </p>
  )

  return (
    <div className="compare-page">
      <div className="compare-page__header">
        <h1>Compare lists</h1>
        <form className="compare-page__user" onSubmit={takeUserList}>
          <input
            type="text"
            className="compare-page__user-input"
            placeholder="MyAnimeList user name"
            aria-label="MyAnimeList user name"
            autoComplete="off"
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            value={typedUser}
            onChange={(event) => setTypedUser(event.target.value)}
          />
          {/* aria-disabled rather than disabled, so it keeps the focus while the list
              it was pressed for is read. */}
          <button
            type="submit"
            aria-disabled={compareOff}
            className={`compare-page__button compare-page__button--filled${readingUser === null ? '' : ' compare-page__button--reading'}`}
          >
            <StableLabel current={readingUser === null ? COMPARE : GETTING_LIST} candidates={[COMPARE, GETTING_LIST]} />
          </button>
        </form>
        {refusal?.from === 'user' && refusalLine}
      </div>

      {held === null ? (
        <div className="compare-page__drop">
          <p className="compare-page__drop-title">Or drop a list file here</p>
          <p className="compare-page__drop-hint">
            A list backup from BetterMAL, or a list exported from MyAnimeList. Nothing from the file is saved.
          </p>
          <button type="button" className="compare-page__button compare-page__button--filled" onClick={chooseFile}>
            Choose file
          </button>
        </div>
      ) : (
        <div className="compare-page__sides">
          <div className="compare-page__side">
            <span className="compare-page__side-label">Left</span>
            <span className="compare-page__side-name compare-page__side-name--mine">My list</span>
            <span className="compare-page__side-detail">This device</span>
          </div>
          <div className="compare-page__side">
            <span className="compare-page__side-label">Right</span>
            <span className="compare-page__side-name compare-page__side-name--theirs">{label?.name}</span>
            <span className="compare-page__side-detail">
              {label?.detail ? `${label.detail} · ` : ''}
              {listCount} anime
            </span>
          </div>
          <div className="compare-page__file-actions">
            <button type="button" className="compare-page__button" onClick={chooseFile}>
              {held.list.kind === 'malUser' ? 'Choose a file' : 'Choose another file'}
            </button>
            <button type="button" className="compare-page__button" onClick={clearList}>
              Clear
            </button>
          </div>
        </div>
      )}

      {refusal?.from === 'file' && refusalLine}

      {/* Never shown itself; the page's own file buttons open it. No
          `accept`, since a file is told apart by its content, and a backup renamed
          to .txt must still be choosable. */}
      <input ref={fileInputRef} type="file" className="compare-page__file-input" onChange={handleFileInput} />

      {held !== null && renderComparison()}

      <div ref={sentinelRef} className="compare-page__sentinel" />

      {dragging && (
        <div className="compare-page__drag-overlay" aria-hidden="true">
          <p className="compare-page__drag-label">Drop the list file to compare</p>
        </div>
      )}
    </div>
  )
}
