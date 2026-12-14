import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type MouseEvent, type PointerEvent } from 'react'
import type { WrappedSongDto } from '../../api/types.ts'
import { useScoreVisibility } from '../../context/ScoreVisibilityContext.tsx'
import { useWrapped } from '../../hooks/useWrapped.ts'
import { pickDisplayTitle } from '../../utils/anime.ts'
import { wrappedFileName, wrappedName } from '../../utils/wrapped.ts'
import { LoadFailedNotice } from '../LoadFailedNotice.tsx'
import { LoadingNotice } from '../LoadingNotice.tsx'
import { Modal } from '../Modal.tsx'
import { CARD_H, CARD_W, layoutSlide } from './layout.ts'
import { assignStartingSongs, slideSongs, songsByAnime, wrappedAnimeTitles } from './music.ts'
import { paintFor } from './palette.ts'
import { createCanvasMeasure } from './paintScene.ts'
import { useSaveSlide } from './saveSlide.ts'
import { buildWrappedSlides, openingSlideFor, slideName, slideText, wrappedSlideLabel } from './slides.ts'
import { useWrappedMusic } from './useWrappedMusic.ts'
import { WrappedCard } from './WrappedCard.tsx'
import { WrappedMusicPlayer } from './WrappedMusicPlayer.tsx'
import './WrappedPlayer.css'

// The player (add-year-wrapped design.md D10, D15): a Wrapped's slides, full-window over the
// page it was opened from, on `Modal` with a press beside the card not closing it. The card
// is sized at 9:16 between a top bar (progress bars and the close) and a bottom bar (the music
// strip, then the slide controls). A requestAnimationFrame timer moves it on every ten
// seconds; the pause, the hold, the taps, the arrow keys and a save are the ways to stop or
// move it. It is page-local state, never restored, so opening it always starts at the Opening.

// How long a slide stays, the longest a held press may be before it pauses, and the most one
// frame may add to the timer, so a tab that was hidden does not jump ahead when it returns.
export const SLIDE_MS = 10_000
export const HOLD_MS = 250
const MAX_FRAME_MS = 250

// Where the Opening's period line sits on the card, as a share of its height: the loading and
// failed-read notices take its place while the Wrapped is not there.
const NOTICE_TOP = 690 / CARD_H

export function WrappedPlayer({ year, onClose }: { year: number; onClose: () => void }) {
  const { hidden: hideMalScores } = useScoreVisibility()
  const { wrapped, loading, failed, retry } = useWrapped(year)
  const ready = wrapped !== null
  const name = wrappedName(year)

  const slides = useMemo(
    () => (wrapped ? buildWrappedSlides(wrapped, { hideMalScores }) : [openingSlideFor(year)]),
    [wrapped, hideMalScores, year],
  )
  const lastIndex = slides.length - 1
  const [index, setIndex] = useState(0)
  const current = Math.min(index, lastIndex)
  const slide = slides[current]

  const measure = useMemo(() => createCanvasMeasure(), [])
  const scene = useMemo(() => layoutSlide(slide, measure), [slide, measure])
  const paint = paintFor(slide.key)

  // --- the stage: the card is the largest 9:16 box the room between the bars holds ---
  const stageRef = useRef<HTMLDivElement | null>(null)
  const [stageSize, setStageSize] = useState<{ width: number; height: number } | null>(null)
  useLayoutEffect(() => {
    const stage = stageRef.current
    if (!stage) return
    const read = () => setStageSize({ width: stage.clientWidth, height: stage.clientHeight })
    read()
    const observer = new ResizeObserver(read)
    observer.observe(stage)
    return () => observer.disconnect()
  }, [])
  const cardWidth = stageSize ? Math.max(0, Math.floor(Math.min(stageSize.width, (stageSize.height * CARD_W) / CARD_H))) : 0
  const cardHeight = (cardWidth * CARD_H) / CARD_W

  // --- the timer and the moves ---
  const [paused, setPaused] = useState(false)
  const [held, setHeld] = useState(false)
  const elapsedRef = useRef(0)
  const indexRef = useRef(current)
  indexRef.current = current
  const lastIndexRef = useRef(lastIndex)
  lastIndexRef.current = lastIndex

  const move = useCallback((delta: number) => {
    const next = indexRef.current + delta
    // The ends do nothing.
    if (next < 0 || next > lastIndexRef.current) return
    elapsedRef.current = 0
    indexRef.current = next
    setIndex(next)
  }, [])

  // The current slide's progress bar fill is written straight to the DOM by the timer, so a
  // frame costs no render. It is put where the slide stands when it appears, and handed back to
  // the stylesheet (full, for a bar passed) when the slide leaves.
  const fillRef = useRef<HTMLDivElement | null>(null)
  useLayoutEffect(() => {
    const fill = fillRef.current
    if (!fill) return
    fill.style.transform = `scaleX(${Math.min(1, elapsedRef.current / SLIDE_MS)})`
    return () => {
      fill.style.removeProperty('transform')
    }
  }, [current, ready])

  const running = ready && !paused && !held
  useEffect(() => {
    if (!running) return
    let frame = 0
    let last: number | null = null
    const step = (now: number) => {
      if (last !== null) elapsedRef.current += Math.min(Math.max(0, now - last), MAX_FRAME_MS)
      last = now
      const progress = Math.min(1, elapsedRef.current / SLIDE_MS)
      fillRef.current?.style.setProperty('transform', `scaleX(${progress})`)
      if (progress < 1) {
        frame = requestAnimationFrame(step)
      } else if (current < lastIndex) {
        // The Summary stays until I leave it.
        move(1)
      }
    }
    frame = requestAnimationFrame(step)
    return () => cancelAnimationFrame(frame)
  }, [running, current, lastIndex, move])

  // --- the card's presses: a tap moves, a hold pauses ---
  const holdTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  const holdingRef = useRef(false)

  function endHold() {
    if (holdTimerRef.current !== null) clearTimeout(holdTimerRef.current)
    holdTimerRef.current = null
    if (holdingRef.current) {
      holdingRef.current = false
      setHeld(false)
    }
  }

  function handlePointerDown(event: PointerEvent<HTMLDivElement>) {
    if (event.pointerType === 'mouse' && event.button !== 0) return
    event.currentTarget.setPointerCapture?.(event.pointerId)
    endHold()
    holdTimerRef.current = setTimeout(() => {
      holdTimerRef.current = null
      holdingRef.current = true
      setHeld(true)
    }, HOLD_MS)
  }

  function handlePointerUp(event: PointerEvent<HTMLDivElement>) {
    const wasHeld = holdingRef.current
    const pressing = holdTimerRef.current !== null
    endHold()
    // Letting go of a hold moves nothing, and so does a press that ended off the card.
    if (wasHeld || !pressing) return
    const box = event.currentTarget.getBoundingClientRect()
    if (event.clientX < box.left || event.clientX > box.right || event.clientY < box.top || event.clientY > box.bottom) return
    move(event.clientX - box.left < box.width / 3 ? -1 : 1)
  }

  // --- the keys: the arrows move anywhere in the player, and Space pauses unless a button has focus ---
  const togglePaused = useCallback(() => setPaused((value) => !value), [])
  useEffect(() => {
    function handleKeyDown(event: KeyboardEvent) {
      if (event.defaultPrevented || event.metaKey || event.ctrlKey || event.altKey) return
      if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
        event.preventDefault()
        move(event.key === 'ArrowLeft' ? -1 : 1)
      } else if (event.key === ' ') {
        // Space on a focused control activates that control, as it always does.
        const target = event.target instanceof Element ? event.target : null
        if (target?.closest('button, a[href], input, select, textarea, summary')) return
        event.preventDefault()
        if (!event.repeat) togglePaused()
      }
    }
    document.addEventListener('keydown', handleKeyDown)
    return () => document.removeEventListener('keydown', handleKeyDown)
  }, [move, togglePaused])

  // A press on a player button must not take focus off the player, or Space would stop
  // meaning pause.
  function handleMouseDown(event: MouseEvent<HTMLDivElement>) {
    if (event.target instanceof Element && event.target.closest('button')) event.preventDefault()
  }

  // Focus moves into the player when it opens.
  const rootRef = useRef<HTMLDivElement | null>(null)
  useEffect(() => {
    rootRef.current?.focus({ preventScroll: true })
  }, [])

  // --- saving ---
  const { saving, save } = useSaveSlide(() => setPaused(true))

  // --- the music ---
  const byAnime = useMemo(() => songsByAnime(wrapped?.songs ?? []), [wrapped])
  const lists = useMemo(() => slides.map((one) => slideSongs(one, byAnime)), [slides, byAnime])
  const starts = useMemo(() => assignStartingSongs(slides, byAnime), [slides, byAnime])
  const music = useWrappedMusic({ enabled: ready, lists, starts, slideIndex: current })
  const animeTitles = useMemo(() => (wrapped ? wrappedAnimeTitles(wrapped) : new Map<number, string>()), [wrapped])
  const animeTitleOf = useCallback(
    (song: WrappedSongDto) =>
      animeTitles.get(song.animeId) ?? (wrapped?.topSeries ? pickDisplayTitle(wrapped.topSeries.title, wrapped.topSeries.englishTitle) : ''),
    [animeTitles, wrapped],
  )

  const backdropStyle = {
    '--wrapped-from': paint.from,
    '--wrapped-to': paint.to,
    '--wrapped-base': paint.base,
    '--wrapped-glow': `rgb(${paint.glow[0]}, ${paint.glow[1]}, ${paint.glow[2]})`,
    '--wrapped-card-w': `${cardWidth}px`,
  } as CSSProperties

  return (
    <Modal onClose={onClose} labelledBy="wrapped-player-title" className="modal--wrapped" dismissOnBackdrop={false}>
      <div ref={rootRef} className="wrapped-player" style={backdropStyle} tabIndex={-1} onMouseDown={handleMouseDown}>
        <h2 id="wrapped-player-title" className="visually-hidden">
          {name}
        </h2>
        <div className="wrapped-player__backdrop" aria-hidden="true" />

        {music.hasMusic && (
          <div className="wrapped-player__music">
            <WrappedMusicPlayer music={music} animeTitleOf={animeTitleOf} />
          </div>
        )}

        <div className="wrapped-player__top">
          {ready && (
            <div className="wrapped-player__bars" aria-hidden="true">
              {slides.map((one, barIndex) => (
                <div
                  key={one.key}
                  className={barIndex < current ? 'wrapped-player__bar wrapped-player__bar--passed' : 'wrapped-player__bar'}
                >
                  <div ref={barIndex === current ? fillRef : undefined} className="wrapped-player__fill" />
                </div>
              ))}
            </div>
          )}
          <button type="button" className="wrapped-player__close" onClick={onClose} aria-label={`Close ${name}`}>
            <CloseIcon />
          </button>
        </div>

        <div ref={stageRef} className="wrapped-player__stage">
          {cardWidth > 0 && (
            <div
              key={current}
              className="wrapped-player__slide"
              role="group"
              aria-roledescription="slide"
              aria-label={wrappedSlideLabel(current, slides.length)}
              style={{ width: cardWidth, height: cardHeight }}
            >
              <div
                className="wrapped-player__press"
                onPointerDown={handlePointerDown}
                onPointerUp={handlePointerUp}
                onPointerCancel={endHold}
                onContextMenu={(event) => event.preventDefault()}
              >
                <WrappedCard scene={scene} width={cardWidth} />
              </div>
              {!ready && (
                <div className="wrapped-player__notice" style={{ top: `${NOTICE_TOP * 100}%` }}>
                  {failed ? <LoadFailedNotice what="this Wrapped" onRetry={retry} /> : <LoadingNotice active={loading} className="wrapped-player__loading" />}
                </div>
              )}
            </div>
          )}
        </div>
        <p className="visually-hidden" aria-live="polite" aria-atomic="true">
          {ready ? `${wrappedSlideLabel(current, slides.length)}. ${slideText(slide)}` : ''}
        </p>

        <div className="wrapped-player__controls">
          <button
            type="button"
            className="wrapped-player__button"
            onClick={togglePaused}
            disabled={!ready}
            aria-label={paused ? 'Resume the slides' : 'Pause the slides'}
          >
            {paused ? <PlayIcon /> : <PauseIcon />}
          </button>
          <button
            type="button"
            className="wrapped-player__button"
            onClick={() => move(-1)}
            disabled={!ready}
            aria-disabled={ready && current === 0}
            aria-label="Previous slide"
          >
            <ChevronIcon direction="left" />
          </button>
          <button
            type="button"
            className="wrapped-player__button"
            onClick={() => move(1)}
            disabled={!ready}
            aria-disabled={ready && current === lastIndex}
            aria-label="Next slide"
          >
            <ChevronIcon direction="right" />
          </button>
          <button
            type="button"
            className="wrapped-player__save"
            aria-disabled={saving || !ready}
            aria-busy={saving}
            onClick={() => {
              if (saving || !ready) return
              void save(scene, slideName(slide), wrappedFileName(year, slide.key))
            }}
          >
            {saving ? 'Saving…' : 'Save image'}
          </button>
        </div>
      </div>
    </Modal>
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

function PlayIcon() {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor" aria-hidden="true">
      <path d="M8 5.5v13a1 1 0 0 0 1.5.86l10.5-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5Z" />
    </svg>
  )
}

function PauseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor" aria-hidden="true">
      <rect x="6" y="5" width="4.5" height="14" rx="1.2" />
      <rect x="13.5" y="5" width="4.5" height="14" rx="1.2" />
    </svg>
  )
}

function ChevronIcon({ direction }: { direction: 'left' | 'right' }) {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d={direction === 'left' ? 'M15 5l-7 7 7 7' : 'M9 5l7 7-7 7'} />
    </svg>
  )
}
