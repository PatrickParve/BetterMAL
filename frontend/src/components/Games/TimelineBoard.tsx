import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { ApiError, checkTimeline, endTimeline, updateEntry } from '../../api/client.ts'
import type { TimelineCardDto, TimelineCheckDto, TimelineCheckedCardDto, TimelineGameDto } from '../../api/types.ts'
import { useActionFailure } from '../../context/ActionFailureContext.tsx'
import { pickDisplayTitle } from '../../utils/anime.ts'
import { Confetti } from './Confetti.tsx'
import { clearArrangement, readArrangement, writeArrangement } from './timelineArrangement.ts'
import { TimelineCard, type TimelineCardMark } from './TimelineCard.tsx'
import { checkAnnouncement, isPerfect, shownDate, TIMELINE_CARDS, type FinishedTimelineGame } from './timelineGame.ts'
import { MARKS_MS, SLIDE_MS } from './timelineTiming.ts'
import { useTimelineDrag, type TimelineDragHost } from './useTimelineDrag.ts'
import './GameButton.css'
import './TimelineBoard.css'

// play: the cards can be dragged. checking: Check order has been pressed and the
// answer is on its way. revealing: the answer is here, and the marks, then the slide
// into the real order, are being shown. done: the dates and the verdict are up, and
// the game stays until I leave it.
type Phase = 'play' | 'checking' | 'revealing' | 'done'

type TimelineBoardProps = {
  /** The game in play. Null for a checked game returned to, which `finished` holds. */
  game: TimelineGameDto | null
  /** A checked game returned to by Back or Forward, drawn as it was left. */
  finished: FinishedTimelineGame | null
  /** Under Only my list every card is on my list, so none says so. */
  onlyMyList: boolean
  /** The server holds the game no more: it was checked, or ended. */
  onOver: () => void
  /** The game has been checked: the page keeps it in this history entry. */
  onChecked: (result: TimelineCheckDto) => void
  /** An anime was added to my list from its card. */
  onAdded: (animeId: number) => void
  /** End game: the game is over, and the setup screen is next. */
  onEnded: () => void
  /** Back to start, or Escape, from a checked game. */
  onLeave: () => void
  /** Deals a new game with the settings this one was played with. The page then swaps it in, which replaces this board. */
  onPlayAgain: () => Promise<void>
  /** A check found the game had moved on elsewhere: read it again, with no notice. */
  onStale: () => void
}

// The confetti's size for a perfect order: one burst at level 1, as Guess the
// Anime's win.
const PERFECT_CONFETTI_LEVEL = 1

const prefersReducedMotion = () => window.matchMedia('(prefers-reduced-motion: reduce)').matches
const forcedColors = () => window.matchMedia('(forced-colors: active)').matches

// The keys the game answers to (Escape, once the game is checked) are left alone where
// they belong to something else: a modifier held, a text field or dropdown with focus,
// or an open overlay, as the other games' are.
function keyIsSpoken(event: KeyboardEvent): boolean {
  if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return true
  if (document.querySelector('[role="dialog"]')) return true
  const target = event.target
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable || target.closest('input, textarea, select, [role="listbox"], [role="menu"]') !== null)
  )
}

// A game of Timeline (add-timeline-game design.md D9-D13): five cards along a timeline
// that runs from Earlier to Later, dragged into the order they first aired, and one
// check. The server holds the game and judges the check, so the board only carries
// what's on screen: my order, kept in this browser after every drop
// (timelineArrangement.ts), and once checked, the answer. The reveal is paced here and
// asks the server for nothing: the marks in my order, the slide into the real order,
// then the dates, the full titles and the verdict. A checked game stays until I leave
// it, and one returned to by Back or Forward is drawn as it was left, with nothing
// moving.
export function TimelineBoard({
  game,
  finished,
  onlyMyList,
  onOver,
  onChecked,
  onAdded,
  onEnded,
  onLeave,
  onPlayAgain,
  onStale,
}: TimelineBoardProps) {
  const reportFailure = useActionFailure()
  const hintId = useId()

  // What the board opened on. A game in play keeps its cards here, since the page's read
  // of it goes stale once it's checked; a checked game returned to is drawn from what the
  // page kept of it.
  const [runId] = useState(() => finished?.id ?? game?.id ?? 0)
  const [playCards] = useState<TimelineCardDto[]>(() => (finished === null ? (game?.cards ?? []) : []))
  const [still] = useState(finished !== null)

  const [phase, setPhase] = useState<Phase>(finished === null ? 'play' : 'done')
  const [result, setResult] = useState<TimelineCheckDto | null>(finished?.result ?? null)
  // The order on screen, earliest first: my arrangement, or the order dealt, while in
  // play; the real order once the reveal has slid the cards into it.
  const [order, setOrder] = useState<number[]>(() => {
    if (finished !== null) return finished.result.cards.map((card) => card.animeId)
    const dealt = (game?.cards ?? []).map((card) => card.animeId)
    return readArrangement(runId, dealt) ?? dealt
  })
  const [ending, setEnding] = useState(false)
  const [restarting, setRestarting] = useState(false)
  const [added, setAdded] = useState<ReadonlySet<number>>(() => new Set(finished?.added ?? []))
  const [adding, setAdding] = useState<ReadonlySet<number>>(() => new Set())
  const [announcement, setAnnouncement] = useState('')
  const [confetti, setConfetti] = useState(false)

  const orderRef = useRef(order)
  const phaseRef = useRef(phase)
  phaseRef.current = phase
  const endingRef = useRef(false)
  const cardEls = useRef(new Map<number, HTMLElement>())
  const faceEls = useRef(new Map<number, HTMLElement>())
  const slotsRef = useRef<HTMLOListElement>(null)
  const verdictRef = useRef<HTMLParagraphElement>(null)
  const againRef = useRef<HTMLButtonElement>(null)
  const flipRef = useRef<{ rects: Map<number, DOMRect>; ms: number } | null>(null)
  const flips = useRef(new Map<number, Animation>())
  const timersRef = useRef<number[]>([])
  const sayFrameRef = useRef(0)
  const mountedRef = useRef(true)

  useEffect(() => {
    mountedRef.current = true
    const timers = timersRef.current
    return () => {
      mountedRef.current = false
      for (const timer of timers) window.clearTimeout(timer)
      cancelAnimationFrame(sayFrameRef.current)
    }
  }, [])

  const playById = useMemo(() => new Map(playCards.map((card) => [card.animeId, card])), [playCards])
  const resultById = useMemo(
    () => new Map((result?.cards ?? []).map((card) => [card.animeId, card] as const)),
    [result],
  )

  // The card as it's shown: its full title and date once the reveal has finished, and
  // before that the card dealt, whose title has lost a bracketed year.
  function shownCard(id: number): TimelineCardDto | TimelineCheckedCardDto | undefined {
    return phase === 'done' ? (resultById.get(id) ?? playById.get(id)) : (playById.get(id) ?? resultById.get(id))
  }

  // Said once in the live region; cleared first, so the same words twice are heard twice.
  function say(text: string) {
    cancelAnimationFrame(sayFrameRef.current)
    setAnnouncement('')
    sayFrameRef.current = requestAnimationFrame(() => setAnnouncement(text))
  }

  // Changes the order on screen. Each card is measured where it is now; once the new
  // order is drawn, each is measured again and glides from the one place to the other
  // (FLIP, with the Web Animations API), unless motion is reduced.
  function reorder(next: number[], ms: number) {
    const rects = new Map<number, DOMRect>()
    for (const [id, el] of cardEls.current) rects.set(id, el.getBoundingClientRect())
    flipRef.current = { rects, ms }
    orderRef.current = next
    setOrder(next.slice())
  }

  const host: TimelineDragHost = {
    canMove: () => phaseRef.current === 'play' && !endingRef.current,
    order: () => orderRef.current,
    reorder,
    card: (id) => cardEls.current.get(id),
    slots: () => Array.from(slotsRef.current?.children ?? []) as HTMLElement[],
    title: (id) => {
      const card = playById.get(id) ?? resultById.get(id)
      return card ? pickDisplayTitle(card.title, card.englishTitle) : ''
    },
    announce: say,
    onArranged: (arranged) => writeArrangement(runId, arranged),
  }
  const drag = useTimelineDrag(host)

  useLayoutEffect(() => {
    const flip = flipRef.current
    flipRef.current = null
    if (flip !== null && !prefersReducedMotion()) {
      for (const [id, el] of cardEls.current) {
        const before = flip.rects.get(id)
        // A glide still under way stops where it is, which is where `before` saw it.
        flips.current.get(id)?.cancel()
        flips.current.delete(id)
        if (!before) continue
        const after = el.getBoundingClientRect()
        const dx = before.left - after.left
        const dy = before.top - after.top
        if (Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) continue
        const animation = el.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], {
          duration: flip.ms,
          easing: 'cubic-bezier(0.2, 0.8, 0.2, 1)',
        })
        flips.current.set(id, animation)
        animation.onfinish = () => {
          if (flips.current.get(id) === animation) flips.current.delete(id)
        }
      }
    }
    // A focused node that is moved can lose its focus (the mockup's moves did, in
    // Chromium), so the card in hand is given it back, without scrolling, after every move.
    if (drag.pickedId !== null) {
      const face = faceEls.current.get(drag.pickedId)
      if (face && document.activeElement !== face) face.focus({ preventScroll: true })
    }
    drag.moving.current = false
  }, [order, drag.pickedId, drag.moving])

  // The checked game's Play again takes focus: the thing I most likely want next.
  useEffect(() => {
    if (phase === 'done') againRef.current?.focus({ preventScroll: true })
  }, [phase])

  function later(ms: number, then: () => void) {
    timersRef.current.push(window.setTimeout(then, ms))
  }

  // The reveal (design.md D13). Marks in my order, then the slide into the real order,
  // then the dates, the full titles and the verdict, with confetti for a perfect order.
  // With reduced motion all three are there at once.
  function reveal(res: TimelineCheckDto) {
    const real = res.cards.map((card) => card.animeId)
    setResult(res)
    const finish = () => {
      setPhase('done')
      say(checkAnnouncement(res))
      if (isPerfect(res) && !prefersReducedMotion() && !forcedColors()) setConfetti(true)
    }
    if (prefersReducedMotion()) {
      reorder(real, 0)
      finish()
      return
    }
    setPhase('revealing')
    later(MARKS_MS, () => {
      reorder(real, SLIDE_MS)
      later(SLIDE_MS, finish)
    })
  }

  async function check() {
    if (phaseRef.current !== 'play' || endingRef.current) return
    drag.release()
    phaseRef.current = 'checking'
    setPhase('checking')
    let res: TimelineCheckDto
    try {
      res = await checkTimeline(runId, orderRef.current.slice())
    } catch (err) {
      if (!mountedRef.current) return
      phaseRef.current = 'play'
      setPhase('play')
      // The game was checked, ended or replaced elsewhere: what the server holds now is
      // shown instead, and nothing was lost.
      if (err instanceof ApiError && err.status === 404) {
        clearArrangement(runId)
        onStale()
        return
      }
      reportFailure({
        title: "Your order wasn't checked",
        reason: err instanceof ApiError ? err.reason : null,
      })
      return
    }
    onOver()
    if (!mountedRef.current) return
    clearArrangement(runId)
    onChecked(res)
    reveal(res)
  }

  async function endGame() {
    if (phaseRef.current !== 'play' || endingRef.current) return
    endingRef.current = true
    setEnding(true)
    try {
      await endTimeline(runId)
    } catch (err) {
      // A game that has gone already is as ended as this one would be.
      if (!(err instanceof ApiError && err.status === 404)) {
        endingRef.current = false
        if (!mountedRef.current) return
        setEnding(false)
        reportFailure({ title: "Couldn't end the game", reason: err instanceof ApiError ? err.reason : null })
        return
      }
    }
    clearArrangement(runId)
    onOver()
    if (mountedRef.current) onEnded()
  }

  async function playAgain() {
    if (restarting) return
    setRestarting(true)
    try {
      // The new game replaces this board, so there is nothing to reset here.
      await onPlayAgain()
    } catch (err) {
      if (!mountedRef.current) return
      setRestarting(false)
      // The settings no longer give a game: the setup screen says so.
      if (err instanceof ApiError && err.status === 409) onLeave()
      else reportFailure({ title: "Couldn't start a new game", reason: err instanceof ApiError ? err.reason : null })
    }
  }

  async function addToList(card: TimelineCheckedCardDto) {
    if (adding.has(card.animeId)) return
    setAdding((prev) => new Set(prev).add(card.animeId))
    try {
      await updateEntry(card.animeId, { status: 'PlanToWatch' })
      onAdded(card.animeId)
      if (mountedRef.current) setAdded((prev) => new Set(prev).add(card.animeId))
    } catch (err) {
      // The card still offers Add to list, and the notice says why.
      reportFailure({
        title: `Couldn't add ${pickDisplayTitle(card.title, card.englishTitle)} to list`,
        reason: err instanceof ApiError ? err.reason : null,
      })
    } finally {
      if (mountedRef.current)
        setAdding((prev) => {
          const next = new Set(prev)
          next.delete(card.animeId)
          return next
        })
    }
  }

  // Escape goes back to the setup screen once the game is checked, and never during
  // play, where a stray press must not throw a game away (a drag, or a card picked up
  // from the keyboard, takes it first). The latest phase is read through a ref, so the
  // listener is attached once.
  const leaveRef = useRef<() => boolean>(() => false)
  leaveRef.current = () => {
    if (phase !== 'revealing' && phase !== 'done') return false
    onLeave()
    return true
  }
  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (event.key !== 'Escape' || event.repeat || keyIsSpoken(event)) return
      if (leaveRef.current()) event.preventDefault()
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [])

  const checked = phase === 'revealing' || phase === 'done'
  const done = phase === 'done'
  const markOf = (id: number): TimelineCardMark | null => {
    if (!checked) return null
    const card = resultById.get(id)
    return card === undefined ? null : card.rightPlace ? 'right' : 'wrong'
  }
  // The dots take their cards' colours with the dates, once the cards are in place.
  const dotClass = (id: number) => {
    const mark = done ? markOf(id) : null
    return mark === null ? 'tl-dot' : `tl-dot tl-dot--${mark}`
  }

  const boardClass = [
    'tl-board',
    `tl-board--${phase}`,
    drag.dragging ? 'tl-board--dragging' : null,
    still ? 'tl-board--still' : null,
  ]
    .filter(Boolean)
    .join(' ')

  return (
    <div className={boardClass}>
      <h1 className="visually-hidden">Timeline</h1>

      <div className="tl-hud">
        {checked ? (
          <>
            <button type="button" className="game-outline-button" onClick={onLeave}>
              Back to start
            </button>
            <span />
            {done ? (
              <button
                ref={againRef}
                type="button"
                className="game-button game-button--small"
                disabled={restarting}
                onClick={() => void playAgain()}
              >
                Play again
              </button>
            ) : (
              <span />
            )}
          </>
        ) : (
          <>
            <button
              type="button"
              className="game-outline-button"
              aria-disabled={phase !== 'play' || ending}
              onClick={() => void endGame()}
            >
              End game
            </button>
            <span />
            <span />
          </>
        )}
      </div>

      <div className="tl-stage">
        <span className="tl-rail-label" aria-hidden="true">
          Earlier
        </span>
        <ol className="tl-track" ref={slotsRef} aria-label="From earliest to latest">
          {order.map((id, index) => {
            const card = shownCard(id)
            if (card === undefined) return null
            return (
              <li key={id} className="tl-slot">
                <TimelineCard
                  card={card}
                  place={index}
                  inPlay={phase === 'play' && !ending}
                  checked={done}
                  mark={markOf(id)}
                  still={still}
                  hole={drag.holeId === id}
                  picked={drag.pickedId === id}
                  hintId={hintId}
                  inMyList={(resultById.get(id)?.inMyList ?? false) || added.has(id)}
                  showListMark={!onlyMyList}
                  adding={adding.has(id)}
                  onAdd={() => {
                    const checkedCard = resultById.get(id)
                    if (checkedCard) void addToList(checkedCard)
                  }}
                  cardRef={(el) => {
                    if (el) cardEls.current.set(id, el)
                    else cardEls.current.delete(id)
                  }}
                  faceRef={(el) => {
                    if (el) faceEls.current.set(id, el)
                    else faceEls.current.delete(id)
                  }}
                  onPointerDown={(event) => drag.onPointerDown(id, event)}
                  onKeyDown={(event) => drag.onKeyDown(id, event)}
                  onBlur={(event) => drag.onBlur(id, event)}
                />
                <span className="tl-slot__stem" aria-hidden="true" />
                <span className={`${dotClass(id)} tl-slot__dot`} aria-hidden="true" />
              </li>
            )
          })}
        </ol>
        <span className="tl-rail-label tl-rail-label--later" aria-hidden="true">
          Later
        </span>

        <div className="tl-axis" aria-hidden="true">
          <span className="tl-axis__line" />
          <span className="tl-axis__label tl-axis__label--earlier">Earlier</span>
          {order.map((id, index) => (
            <span key={index} className={dotClass(id)} />
          ))}
          <span className="tl-axis__label tl-axis__label--later">Later</span>
        </div>

        {/* Holds its height while the game is in play, so nothing moves when the dates come. */}
        <div className="tl-dates" aria-hidden="true">
          {done &&
            order.map((id, index) => {
              const card = resultById.get(id)
              const date = card ? shownDate(card) : null
              return (
                <span key={index} className="tl-date">
                  {date && (
                    <>
                      <span className="tl-date__month">{date.month}</span>
                      <span className="tl-date__year">{date.year}</span>
                    </>
                  )}
                </span>
              )
            })}
        </div>
      </div>

      <div className="tl-foot">
        {done && result !== null ? (
          isPerfect(result) ? (
            <p ref={verdictRef} className="tl-verdict tl-verdict--perfect">
              Perfect order
            </p>
          ) : (
            <p ref={verdictRef} className="tl-verdict">
              <b>{result.rightPlaces}</b> of {TIMELINE_CARDS} in the right place
            </p>
          )
        ) : (
          <button
            type="button"
            className="game-button"
            aria-disabled={phase !== 'play' || ending}
            onClick={() => void check()}
          >
            Check order
          </button>
        )}
      </div>

      <p className="visually-hidden" id={hintId}>
        Space picks it up, the arrow keys move it, Space drops it.
      </p>
      <p className="visually-hidden" aria-live="assertive" aria-atomic="true">
        {announcement}
      </p>
      {confetti && <Confetti level={PERFECT_CONFETTI_LEVEL} originRef={verdictRef} onDone={() => setConfetti(false)} />}
    </div>
  )
}
