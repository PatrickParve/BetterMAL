import {
  memo,
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type FocusEvent,
  type UIEvent,
} from 'react'
import { flushSync } from 'react-dom'
import { Link } from 'react-router-dom'
import { LoadFailedNotice } from './LoadFailedNotice.tsx'
import { LoadingNotice } from './LoadingNotice.tsx'
import { Modal } from './Modal.tsx'
import { RowPicture } from './RowPicture.tsx'
import { TruncatedTitle } from './TruncatedTitle.tsx'
import { ApiError, deleteActivityLogs, getActivityHistory } from '../api/client.ts'
import type { ActivityDeletionResultDto, ActivityHistoryItemDto } from '../api/types.ts'
import { useActionFailure } from '../context/ActionFailureContext.tsx'
import { useReconnectRetry } from '../hooks/useReconnectRetry.ts'
import { formatTimestamp, pickDisplayTitle } from '../utils/anime.ts'
import './EditHistoryOverlay.css'

type EditHistoryOverlayProps = {
  onClose: () => void
  /**
   * Called with the answer to a deletion that succeeded, so the page can show
   * Latest updates and the watching days as they now stand. It runs even when
   * the overlay was closed while the request was in flight (design D8).
   */
  onDeleted: (answer: ActivityDeletionResultDto) => void
}

// One state for the read (design D9), so "No activity yet." can only come from
// a read that succeeded.
type LoadState = { status: 'loading' } | { status: 'failed' } | { status: 'ready'; history: ActivityHistoryItemDto[] }

// The control that takes keyboard focus once the screen it was on has changed.
type FocusTarget = 'close' | 'select' | 'selectAll' | 'cancel' | 'delete' | 'confirmCancel'

const NO_ROWS: ActivityHistoryItemDto[] = []

// Every row has this one height, so where a row belongs follows from its place in
// the list and only the rows near the visible five need drawing. The stylesheet
// gets both figures from here (--history-row-h, --history-row-gap).
const ROW_HEIGHT = 78
const ROW_GAP = 6
// From one row's top to the next: the row, its two 1px borders and the gap.
const ROW_STEP = ROW_HEIGHT + 2 + ROW_GAP
const LIST_STYLE = { '--history-row-h': `${ROW_HEIGHT}px`, '--history-row-gap': `${ROW_GAP}px` } as CSSProperties

// The drawn range moves in steps of this many rows, so most scrolling redraws nothing.
// It reaches about 25 rows past the visible ones each way: the browser scrolls ahead of
// the drawing in a fast fling, and narrower ranges showed blank frames in WebKit.
const RANGE_STEP = 5
const ROWS_ABOVE = 25
const ROWS_DRAWN = 60

// The top visible row's place, rounded down to a step.
function rangeAnchor(scrollTop: number): number {
  return Math.floor(scrollTop / ROW_STEP / RANGE_STEP) * RANGE_STEP
}

// The places to draw, in list order (which is also Tab order): the rows around the
// visible ones; the first and last row, so that tabbing into a scrolled list starts
// at its own end rather than part-way in; and the focused row with its two
// neighbours, so that scrolling away from it loses neither focus nor the way on.
function drawnPlaces(count: number, anchor: number, focused: number): number[] {
  const start = Math.max(0, Math.min(anchor - ROWS_ABOVE, count - ROWS_DRAWN))
  const places = new Set<number>([0, count - 1])
  for (let place = start; place < Math.min(count, start + ROWS_DRAWN); place++) places.add(place)
  if (focused >= 0) {
    for (let place = Math.max(0, focused - 1); place <= Math.min(count - 1, focused + 1); place++) places.add(place)
  }
  return [...places].sort((a, b) => a - b)
}

// A row's local calendar day in the same YYYY-MM-DD shape an
// `<input type="date">` value uses, so a date bound compares lexically
// against it as an inclusive whole day in the viewer's own timezone.
function toLocalDateString(timestamp: string): string {
  return new Date(timestamp).toLocaleDateString('en-CA')
}

// Full edit history — everything the "Latest updates" box trims down to its
// most-recent handful. Fetched fresh each time the overlay opens; the title
// search and date range then filter that one fetch locally, so neither
// triggers a refetch.
//
// Rows can be selected and deleted (delete-edit-history-logs). **Select** turns
// the rows from links into labels with a checkbox each; a deletion asks first,
// in this same overlay, and sends the ids of every log record behind the ticked
// rows. The answer carries the history as it now stands.
export function EditHistoryOverlay({ onClose, onDeleted }: EditHistoryOverlayProps) {
  const reportFailure = useActionFailure()
  const [state, setState] = useState<LoadState>({ status: 'loading' })
  const [attempt, setAttempt] = useState(0)
  const [search, setSearch] = useState('')
  const [fromDate, setFromDate] = useState('')
  const [toDate, setToDate] = useState('')
  const [selecting, setSelecting] = useState(false)
  // The ticked rows' ids. They outlive filter changes, and go when selecting
  // ends or the overlay closes (design D6).
  const [ticked, setTicked] = useState<ReadonlySet<number>>(() => new Set())
  const [confirming, setConfirming] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const [deleteFailed, setDeleteFailed] = useState(false)

  // Read when a deletion settles, which may be after this overlay has gone.
  const onCloseRef = useRef(onClose)
  onCloseRef.current = onClose
  const onDeletedRef = useRef(onDeleted)
  onDeletedRef.current = onDeleted
  const aliveRef = useRef(true)
  const deletingRef = useRef(false)

  useEffect(() => {
    aliveRef.current = true
    return () => {
      aliveRef.current = false
    }
  }, [])

  useEffect(() => {
    let cancelled = false
    getActivityHistory()
      .then((history) => {
        if (!cancelled) setState({ status: 'ready', history })
      })
      .catch(() => {
        if (!cancelled) setState({ status: 'failed' })
      })
    return () => {
      cancelled = true
    }
  }, [attempt])

  function retry() {
    setState({ status: 'loading' })
    setAttempt((count) => count + 1)
  }
  const rearm = useReconnectRetry(state.status === 'failed', retry)

  const history = state.status === 'ready' ? state.history : NO_ROWS

  const hasActiveFilter = search.trim().length > 0 || fromDate.length > 0 || toDate.length > 0

  const filteredHistory = useMemo(() => {
    const query = search.trim().toLowerCase()

    return history.filter((item) => {
      if (query) {
        const matchesTitle = item.animeTitle.toLowerCase().includes(query)
        const matchesEnglishTitle = item.animeEnglishTitle?.toLowerCase().includes(query) ?? false
        if (!matchesTitle && !matchesEnglishTitle) return false
      }

      const day = toLocalDateString(item.timestamp)
      if (fromDate && day < fromDate) return false
      if (toDate && day > toDate) return false

      return true
    })
  }, [history, search, fromDate, toDate])

  function clearFilters() {
    setSearch('')
    setFromDate('')
    setToDate('')
  }

  // Keyboard focus (design D6): a control that goes away hands focus to the one
  // that takes its place, so it never falls to the page behind the overlay. A
  // handler names the target, and this runs once the screen has been drawn.
  const closeRef = useRef<HTMLButtonElement>(null)
  const selectRef = useRef<HTMLButtonElement>(null)
  const selectAllRef = useRef<HTMLButtonElement>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const deleteRef = useRef<HTMLButtonElement>(null)
  const confirmCancelRef = useRef<HTMLButtonElement>(null)
  const pendingFocus = useRef<FocusTarget | null>(null)
  useEffect(() => {
    const target = pendingFocus.current
    if (!target) return
    pendingFocus.current = null
    const refs = {
      close: closeRef,
      select: selectRef,
      selectAll: selectAllRef,
      cancel: cancelRef,
      delete: deleteRef,
      confirmCancel: confirmCancelRef,
    }
    const button = refs[target].current
    // A control that can't be pressed can't hold focus: fall back to Cancel,
    // which is always there while selecting.
    if (button && !button.disabled) button.focus()
    else if (target === 'selectAll') cancelRef.current?.focus()
  })

  // Only the rows near the visible ones are drawn (drawnPlaces), from where the
  // list is scrolled to and which row holds focus.
  const listRef = useRef<HTMLDivElement>(null)
  const [anchor, setAnchor] = useState(0)
  const [focusedId, setFocusedId] = useState<number | null>(null)

  // The list is unmounted while the confirmation shows; coming back to it puts
  // the scroll offset back. Then, and whenever the rows listed change, the range
  // is read from the list before the frame is painted, so neither shows an empty
  // one.
  const savedScroll = useRef<number | null>(null)
  useLayoutEffect(() => {
    const list = listRef.current
    if (confirming || !list) return
    if (savedScroll.current !== null) {
      list.scrollTop = savedScroll.current
      savedScroll.current = null
    }
    setAnchor(rangeAnchor(list.scrollTop))
  }, [confirming, filteredHistory])

  function followScroll(event: UIEvent<HTMLDivElement>) {
    const next = rangeAnchor(event.currentTarget.scrollTop)
    // Drawn before the frame that shows the new position, so a jump (End, Page
    // Down) leaves no blank list behind it.
    if (next !== anchor) flushSync(() => setAnchor(next))
  }

  const focusRow = useCallback((id: number) => setFocusedId(id), [])
  const blurRow = useCallback((event: FocusEvent<HTMLElement>) => {
    // Moving to another row: that row's focus says where focus is now. Forgetting
    // it here would undraw the row focus is on its way to.
    if (listRef.current?.contains(event.relatedTarget)) return
    // The window losing focus leaves the row focused.
    if (document.activeElement === event.target) return
    setFocusedId(null)
  }, [])

  const toggleRow = useCallback((id: number) => {
    setTicked((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }, [])
  const closeFromRow = useCallback(() => onCloseRef.current(), [])

  const listedTicked = useMemo(
    () => filteredHistory.reduce((count, item) => count + (ticked.has(item.id) ? 1 : 0), 0),
    [filteredHistory, ticked],
  )
  const hiddenTicked = ticked.size - listedTicked
  // Select all ticks the listed rows only. While every listed row is ticked the
  // control reads Select none and unticks everything, hidden rows included. With
  // nothing listed, it offers Select none for as long as something is ticked.
  const allListedTicked = filteredHistory.length > 0 ? listedTicked === filteredHistory.length : ticked.size > 0
  const selectAllDisabled = filteredHistory.length === 0 && ticked.size === 0

  function startSelecting() {
    pendingFocus.current = 'selectAll'
    setSelecting(true)
  }

  function cancelSelecting() {
    pendingFocus.current = 'select'
    setSelecting(false)
    setTicked(new Set())
  }

  function toggleAll() {
    if (allListedTicked) {
      setTicked(new Set())
      return
    }
    setTicked((prev) => {
      const next = new Set(prev)
      for (const item of filteredHistory) next.add(item.id)
      return next
    })
  }

  // Every ticked row, in the history's own order, hidden ones included: what
  // the confirmation lists and what a deletion sends.
  const tickedRows = useMemo(() => history.filter((item) => ticked.has(item.id)), [history, ticked])

  const focusedPlace = useMemo(
    () => (focusedId === null ? -1 : filteredHistory.findIndex((item) => item.id === focusedId)),
    [filteredHistory, focusedId],
  )

  function openConfirmation() {
    if (tickedRows.length === 0) return
    savedScroll.current = listRef.current?.scrollTop ?? null
    pendingFocus.current = 'confirmCancel'
    setDeleteFailed(false)
    setConfirming(true)
  }

  function closeConfirmation() {
    pendingFocus.current = 'delete'
    setConfirming(false)
  }

  async function confirmDeletion() {
    // A second press while the request runs starts nothing (disabled is one
    // render behind a fast double press; this is not).
    if (deletingRef.current || tickedRows.length === 0) return
    deletingRef.current = true
    setDeleting(true)
    setDeleteFailed(false)

    let answer: ActivityDeletionResultDto
    try {
      answer = await deleteActivityLogs(tickedRows.flatMap((row) => row.logIds))
    } catch (err) {
      deletingRef.current = false
      if (aliveRef.current) {
        setDeleting(false)
        setDeleteFailed(true)
      } else {
        // The confirmation is gone, so the failure goes to the app-wide notice.
        reportFailure({
          title: "The history entries weren't deleted",
          reason: err instanceof ApiError ? err.reason : null,
        })
      }
      return
    }

    deletingRef.current = false
    onDeletedRef.current(answer)
    if (!aliveRef.current) return
    pendingFocus.current = answer.history.length > 0 ? 'select' : 'close'
    savedScroll.current = null
    setState({ status: 'ready', history: answer.history })
    setTicked(new Set())
    setSelecting(false)
    setConfirming(false)
    setDeleting(false)
  }

  const header = (title: string) => (
    <div className="edit-history__header">
      <h2 id="edit-history-title" className="edit-history__title">
        {title}
      </h2>
      <button
        ref={closeRef}
        type="button"
        className="edit-history__close"
        aria-label="Close history"
        onClick={onClose}
      >
        <CloseIcon />
      </button>
    </div>
  )

  if (confirming) {
    const count = tickedRows.length
    return (
      <Modal onClose={onClose} labelledBy="edit-history-title" className="modal--wide">
        <div className="edit-history">
          {header(`Delete ${count} history ${count === 1 ? 'entry' : 'entries'}?`)}

          <ul className="edit-history__confirm-list scroll-hidden">
            {tickedRows.map((item) => (
              <li key={item.id} className="edit-history__confirm-row">
                <span className="edit-history__confirm-title">
                  {pickDisplayTitle(item.animeTitle, item.animeEnglishTitle)}
                </span>
                <span className="edit-history__confirm-detail">— {item.summary}</span>
              </li>
            ))}
          </ul>

          <p className="edit-history__confirm-text">
            Recaps, Wrapped and Watching days may change. Your list and MyAnimeList stay as they are. Your other
            devices delete these too when they import a file from this one. This can't be undone.
          </p>

          {deleteFailed && (
            <p className="edit-history__error" role="alert">
              Couldn't delete the entries, so nothing was deleted. Try again.
            </p>
          )}

          <div className="edit-history__confirm-buttons">
            <button
              ref={confirmCancelRef}
              type="button"
              className="edit-history__action"
              onClick={closeConfirmation}
              disabled={deleting}
            >
              Cancel
            </button>
            <button
              type="button"
              className="edit-history__action edit-history__action--danger-solid"
              onClick={confirmDeletion}
              disabled={deleting}
            >
              {deleting ? 'Deleting…' : 'Delete'}
            </button>
          </div>
        </div>
      </Modal>
    )
  }

  return (
    <Modal onClose={onClose} labelledBy="edit-history-title" className="modal--wide">
      <div className="edit-history">
        {header('Full edit history')}

        <div className="edit-history__filters">
          <input
            type="text"
            className="edit-history__search"
            placeholder="Search by title"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            aria-label="Search by anime title"
          />
          <div className="edit-history__date-range">
            <input
              type="date"
              className="edit-history__date"
              value={fromDate}
              onChange={(event) => setFromDate(event.target.value)}
              aria-label="From date"
            />
            <span className="edit-history__date-separator" aria-hidden="true">
              –
            </span>
            <input
              type="date"
              className="edit-history__date"
              value={toDate}
              onChange={(event) => setToDate(event.target.value)}
              aria-label="To date"
            />
          </div>
          {hasActiveFilter && (
            <button type="button" className="edit-history__clear" onClick={clearFilters}>
              Clear
            </button>
          )}
        </div>

        {state.status === 'loading' ? (
          <LoadingNotice className="edit-history__empty" />
        ) : state.status === 'failed' ? (
          <LoadFailedNotice
            what="your edit history"
            compact
            onRetry={() => {
              rearm()
              retry()
            }}
          />
        ) : history.length === 0 ? (
          <p className="edit-history__empty">No activity yet.</p>
        ) : filteredHistory.length === 0 ? (
          <p className="edit-history__empty">No history matches these filters.</p>
        ) : (
          <div className="edit-history__list-frame">
            <div
              ref={listRef}
              className="edit-history__list scroll-hidden"
              style={LIST_STYLE}
              onScroll={followScroll}
            >
              {/* As tall as all the rows together, so the list scrolls as if every
                  one were drawn. `role` keeps it a list in Safari, which drops that
                  from a list with no bullets, and each row's place with it. */}
              <ul
                role="list"
                className="edit-history__rows"
                style={{ height: filteredHistory.length * ROW_STEP - ROW_GAP }}
              >
                {drawnPlaces(filteredHistory.length, anchor, focusedPlace).map((place) => {
                  const item = filteredHistory[place]
                  return (
                    <HistoryRow
                      key={item.id}
                      item={item}
                      place={place}
                      count={filteredHistory.length}
                      selecting={selecting}
                      ticked={ticked.has(item.id)}
                      onToggle={toggleRow}
                      onNavigate={closeFromRow}
                      onFocus={focusRow}
                      onBlur={blurRow}
                    />
                  )
                })}
              </ul>
            </div>
          </div>
        )}

        {history.length > 0 && (
          <div className="edit-history__footer">
            {selecting ? (
              <>
                <span className="edit-history__count" aria-live="polite">
                  {ticked.size} selected{hiddenTicked > 0 ? ` · ${hiddenTicked} hidden` : ''}
                </span>
                <div className="edit-history__actions">
                  <button
                    ref={selectAllRef}
                    type="button"
                    className="edit-history__action"
                    onClick={toggleAll}
                    disabled={selectAllDisabled}
                  >
                    {allListedTicked ? 'Select none' : 'Select all'}
                  </button>
                  <button ref={cancelRef} type="button" className="edit-history__action" onClick={cancelSelecting}>
                    Cancel
                  </button>
                  <button
                    ref={deleteRef}
                    type="button"
                    className="edit-history__action edit-history__action--danger"
                    onClick={openConfirmation}
                    disabled={ticked.size === 0}
                  >
                    Delete
                  </button>
                </div>
              </>
            ) : (
              <button ref={selectRef} type="button" className="edit-history__action" onClick={startSelecting}>
                Select
              </button>
            )}
          </div>
        )}
      </div>
    </Modal>
  )
}

type HistoryRowProps = {
  item: ActivityHistoryItemDto
  /** Where the row is among those listed, from 0, and how many are listed. */
  place: number
  count: number
  selecting: boolean
  ticked: boolean
  onToggle: (id: number) => void
  onNavigate: () => void
  onFocus: (id: number) => void
  onBlur: (event: FocusEvent<HTMLElement>) => void
}

// Memoised, with stable callbacks above, so ticking a row, or scrolling a step on,
// redraws only what changed (design D6).
const HistoryRow = memo(function HistoryRow({
  item,
  place,
  count,
  selecting,
  ticked,
  onToggle,
  onNavigate,
  onFocus,
  onBlur,
}: HistoryRowProps) {
  const picture = <RowPicture src={item.pictureUrl} className="edit-history__picture" />
  const info = (
    <span className="edit-history__info">
      <TruncatedTitle
        title={pickDisplayTitle(item.animeTitle, item.animeEnglishTitle)}
        lines={2}
        className="edit-history__row-title"
      />
      <span className="edit-history__detail">{item.summary}</span>
    </span>
  )
  const timestamp = <span className="edit-history__timestamp">{formatTimestamp(item.timestamp)}</span>
  const rowProps = {
    style: { top: place * ROW_STEP },
    'aria-posinset': place + 1,
    'aria-setsize': count,
    onFocus: () => onFocus(item.id),
    onBlur,
  }

  if (!selecting) {
    return (
      <li {...rowProps} className="edit-history__row">
        <Link to={`/anime/${item.animeId}`} className="edit-history__link" onClick={onNavigate}>
          {picture}
          {info}
        </Link>
        {timestamp}
      </li>
    )
  }

  // The whole row is the label, so pressing anywhere on it ticks it.
  return (
    <li {...rowProps} className={ticked ? 'edit-history__row edit-history__row--ticked' : 'edit-history__row'}>
      <label className="edit-history__pick">
        <input
          type="checkbox"
          className="edit-history__checkbox"
          checked={ticked}
          onChange={() => onToggle(item.id)}
        />
        {picture}
        {info}
        {timestamp}
      </label>
    </li>
  )
})

function CloseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true">
      <line x1="6" y1="6" x2="18" y2="18" />
      <line x1="18" y1="6" x2="6" y2="18" />
    </svg>
  )
}
