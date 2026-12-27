import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react'
import type { ScoreHistoryDto } from '../api/types.ts'
import { useReconnectRetry } from '../hooks/useReconnectRetry.ts'
import { GRAPH_HEIGHT, dayReadout, historyDays, readoutText, restReadout } from '../utils/scoreHistoryChart.ts'
import { LoadFailedNotice } from './LoadFailedNotice.tsx'
import { LoadingNotice } from './LoadingNotice.tsx'
import { Modal } from './Modal.tsx'
import { RevealControl } from './RevealControl.tsx'
import { ScoreHistoryChart } from './ScoreHistoryChart.tsx'
import './ScoreHistoryOverlay.css'

type ScoreHistoryOverlayProps = {
  /** The anime's or the series' title, which says what the graph is of. */
  title: string
  /** Whose score is plotted: "MAL", or "MAL · Main series". */
  subtitle: string
  load: () => Promise<ScoreHistoryDto>
  /** Fetches the episode dates a loaded history says it lacks, and answers with all of it again. Only an anime's can lack any. */
  loadEpisodes?: () => Promise<ScoreHistoryDto>
  /** Whether the history may be shown; decided by the page afresh on each render. */
  visible: boolean
  onReveal: () => void
  onClose: () => void
}

type LoadState = { status: 'loading' } | { status: 'failed' } | { status: 'ready'; history: ScoreHistoryDto }

// The Score history overlay for an anime and for a series' main line
// (redesign-score-history design.md D7-D9). While the history may not be shown, a
// reveal control stands in for it and nothing is requested, so a hidden score is
// never in the page or on the wire. Whether it may be shown, and the reveal itself,
// belong to the page: they have to survive closing and reopening this overlay, and
// be dropped when the page is left.
export function ScoreHistoryOverlay({ title, subtitle, load, loadEpisodes, visible, onReveal, onClose }: ScoreHistoryOverlayProps) {
  const [state, setState] = useState<LoadState>({ status: 'loading' })
  const [attempt, setAttempt] = useState(0)
  const askedForEpisodes = useRef(false)

  const readsRef = useRef({ load, loadEpisodes })
  readsRef.current = { load, loadEpisodes }

  useEffect(() => {
    if (!visible) return

    // Closing only turns the answers away. The server goes on fetching, so the
    // episodes are there at the next opening.
    let cancelled = false
    function show(history: ScoreHistoryDto) {
      if (!cancelled) setState({ status: 'ready', history })
    }

    async function read() {
      const history = await readsRef.current.load()
      show(history)

      // Once an opening: an answer that still lacks them is a fetch that failed.
      const { loadEpisodes } = readsRef.current
      if (cancelled || !history.episodesPending || !loadEpisodes || askedForEpisodes.current) return
      askedForEpisodes.current = true
      loadEpisodes().then(show, () => {})
    }
    read().catch(() => {
      if (!cancelled) setState({ status: 'failed' })
    })
    return () => {
      cancelled = true
    }
  }, [visible, attempt])

  const rearm = useReconnectRetry(visible && state.status === 'failed', retry)

  function retry() {
    setState({ status: 'loading' })
    setAttempt((count) => count + 1)
  }

  return (
    <Modal onClose={onClose} labelledBy="score-history-title" className="modal--score-history">
      <div className="score-history" style={{ '--graph-height': `${GRAPH_HEIGHT}px` } as CSSProperties}>
        <div className="score-history__header">
          <div>
            <h2 id="score-history-title" className="score-history__title">
              Score history
            </h2>
            {/* A dot stays with the word before it, so none begins a line. */}
            <p className="score-history__subtitle">{`${title} · ${subtitle}`.replaceAll(' ·', '\u00a0·')}</p>
          </div>
          <button type="button" className="score-history__close" aria-label="Close score history" onClick={onClose}>
            <CloseIcon />
          </button>
        </div>

        {!visible ? (
          <div className="score-history__message">
            <span>Scores are hidden</span>
            <RevealControl onReveal={onReveal} label="Reveal score history" />
          </div>
        ) : state.status === 'loading' ? (
          <div className="score-history__waiting">
            <LoadingNotice />
          </div>
        ) : state.status === 'failed' ? (
          <div className="score-history__waiting">
            <LoadFailedNotice
              what="the score history"
              onRetry={() => {
                rearm()
                retry()
              }}
            />
          </div>
        ) : state.history.points.length === 0 ? (
          <p className="score-history__message">No score history yet.</p>
        ) : (
          <History history={state.history} />
        )}
      </div>
    </Modal>
  )
}

/** The score, which reads out the picked day, and the graph a day is picked on. */
function History({ history }: { history: ScoreHistoryDto }) {
  // Kept as a date, so it stays picked when the episodes join the history.
  const [picked, setPicked] = useState<string | null>(null)

  const days = useMemo(() => historyDays(history), [history])
  const day = days.find(({ date }) => date === picked)
  const readout = day ? dayReadout(day) : restReadout(days)
  // On a phone each season of a date takes a line, so room is kept for the most there are.
  const airedLines = Math.max(1, ...days.map(({ markers }) => markers.length))

  return (
    <>
      <p className="score-history__readout" style={{ '--aired-lines': airedLines } as CSSProperties}>
        <span className="score-history__score">{readout.score}</span>
        <span className="score-history__words">
          {readout.move !== null && <span className="score-history__move">{readout.move}</span>}
          {readout.aired.map((words, index) => (
            <span key={index} className="score-history__aired">
              {words}
            </span>
          ))}
          <span className="score-history__date">{readout.date}</span>
        </span>
      </p>
      <ScoreHistoryChart days={days} picked={picked} valueText={readoutText(readout)} onPick={setPicked} />
    </>
  )
}

function CloseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true">
      <line x1="6" y1="6" x2="18" y2="18" />
      <line x1="18" y1="6" x2="6" y2="18" />
    </svg>
  )
}
