import { memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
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

  // The list is unmounted while the confirmation shows; coming back to it puts
  // the scroll offset back.
  const listRef = useRef<HTMLUListElement>(null)
  const savedScroll = useRef<number | null>(null)
  useLayoutEffect(() => {
    if (confirming || savedScroll.current === null) return
    if (listRef.current) listRef.current.scrollTop = savedScroll.current
    savedScroll.current = null
  }, [confirming])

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
            <ul ref={listRef} className="edit-history__list scroll-hidden">
              {filteredHistory.map((item) => (
                <HistoryRow
                  key={item.id}
                  item={item}
                  selecting={selecting}
                  ticked={ticked.has(item.id)}
                  onToggle={toggleRow}
                  onNavigate={closeFromRow}
                />
              ))}
            </ul>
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
  selecting: boolean
  ticked: boolean
  onToggle: (id: number) => void
  onNavigate: () => void
}

// Memoised, with stable callbacks above, so ticking one of about a thousand rows
// redraws that row and not the rest (design D6).
const HistoryRow = memo(function HistoryRow({ item, selecting, ticked, onToggle, onNavigate }: HistoryRowProps) {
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

  if (!selecting) {
    return (
      <li className="edit-history__row">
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
    <li className={ticked ? 'edit-history__row edit-history__row--ticked' : 'edit-history__row'}>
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
