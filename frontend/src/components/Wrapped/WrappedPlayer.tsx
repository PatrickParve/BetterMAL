import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type MouseEvent } from 'react'
import { Navigate } from 'react-router-dom'
import { ApiError, getWrapped } from '../../api/client.ts'
import type { WrappedDto, WrappedSongDto } from '../../api/types.ts'
import { useScoreVisibility } from '../../context/ScoreVisibilityContext.tsx'
import { usePageData } from '../../hooks/usePageData.ts'
import { useRestorableState } from '../../hooks/useRestorableState.ts'
import { pickDisplayTitle } from '../../utils/anime.ts'
import { wrappedName, wrappedRecapPath, type WrappedSlideKey } from '../../utils/wrapped.ts'
import { LoadFailedNotice } from '../LoadFailedNotice.tsx'
import { LoadingNotice } from '../LoadingNotice.tsx'
import { SCENE_H, SCENE_W, layoutSlide } from './layout.ts'
import { assignStartingSongs, slideSongs, songsByAnime, wrappedAnimeTitles } from './music.ts'
import { createCanvasMeasure } from './canvasMeasure.ts'
import { buildWrappedSlides, openingSlideFor, slideText, wrappedSlideLabel } from './slides.ts'
import { useWrappedMusic } from './useWrappedMusic.ts'
import { WrappedBackdrop } from './WrappedBackdrop.tsx'
import { WrappedMusicPlayer } from './WrappedMusicPlayer.tsx'
import { WrappedScene } from './WrappedScene.tsx'
import './WrappedPlayer.css'

// The player (add-year-wrapped design.md D10, D15; make-wrapped-a-full-screen-page design.md D1,
// D4, D6, D8): a Wrapped's slides, filling the window of the page that holds it (`WrappedPage`),
// which gives it the year and the way out. The slide is the largest 16:9 scene the window holds,
// centred over a background that reaches every edge. Nothing moves by itself: two buttons that
// cover the window, the left third back and the rest forward, and the arrow keys, are the only
// ways between slides, and nothing is drawn for them: no indicators, no arrows, no Save image. It
// reads its Wrapped and keeps its slide, by key, as any page does (`usePageData`,
// `useRestorableState`), so Back and Forward restore it on the slide it was left on, and any other
// opening starts at the Opening.

export function WrappedPlayer({ year, onClose }: { year: number; onClose: () => void }) {
  const { hidden: hideMalScores } = useScoreVisibility()

  // The read, held for Back and Forward like any page's. A refusal from the server (400: its date
  // rule says this Wrapped isn't available, as a device clock that is ahead can't know) leads to
  // the year's recap in place of the failed-read notice (design D2).
  const [refused, setRefused] = useState(false)
  const {
    data: wrapped,
    loading,
    failed,
    retry,
  } = usePageData<WrappedDto>(`wrapped:${year}`, () =>
    getWrapped(year).catch((error: unknown) => {
      if (error instanceof ApiError && error.status === 400) setRefused(true)
      throw error
    }),
  )
  const ready = wrapped !== null
  const name = wrappedName(year)

  const slides = useMemo(
    () => (wrapped ? buildWrappedSlides(wrapped, { hideMalScores }) : [openingSlideFor(year)]),
    [wrapped, hideMalScores, year],
  )
  const keys = useMemo(() => slides.map((one) => one.key), [slides])
  const lastIndex = slides.length - 1
  // The slide is kept by its key, not its place: a restore refreshes the Wrapped in the
  // background, and a slide may have come or gone since. One that is gone leaves the show on the
  // Opening (design D4).
  const [slideKey, setSlideKey] = useRestorableState<WrappedSlideKey>('wrapped-slide', 'opening')
  const keptIndex = slides.findIndex((one) => one.key === slideKey)
  const current = keptIndex === -1 ? 0 : keptIndex
  const slide = slides[current]

  const measure = useMemo(() => createCanvasMeasure(), [])
  const scene = useMemo(() => layoutSlide(slide, measure), [slide, measure])

  // --- the stage: the whole window, and the largest 16:9 scene it holds, centred at whole pixels ---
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
  const sceneWidth = stageSize ? Math.max(0, Math.floor(Math.min(stageSize.width, (stageSize.height * SCENE_W) / SCENE_H))) : 0
  const sceneHeight = (sceneWidth * SCENE_H) / SCENE_W
  const sceneLeft = stageSize ? Math.round((stageSize.width - sceneWidth) / 2) : 0
  const sceneTop = stageSize ? Math.round((stageSize.height - sceneHeight) / 2) : 0
  const scale = sceneWidth / SCENE_W

  // --- the moves: a slide stays until I move to another ---
  const indexRef = useRef(current)
  indexRef.current = current
  const lastIndexRef = useRef(lastIndex)
  lastIndexRef.current = lastIndex
  const slidesRef = useRef(slides)
  slidesRef.current = slides

  const move = useCallback(
    (delta: number) => {
      const next = indexRef.current + delta
      // The ends do nothing.
      if (next < 0 || next > lastIndexRef.current) return
      indexRef.current = next
      setSlideKey(slidesRef.current[next].key)
    },
    [setSlideKey],
  )

  // The arrow keys move anywhere in the player. A modified key is the browser's (Alt or Cmd and
  // Left is Back), and a held key moves one slide, not many.
  useEffect(() => {
    function handleKeyDown(event: KeyboardEvent) {
      if (event.defaultPrevented || event.metaKey || event.ctrlKey || event.altKey) return
      if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return
      event.preventDefault()
      if (!event.repeat) move(event.key === 'ArrowLeft' ? -1 : 1)
    }
    document.addEventListener('keydown', handleKeyDown)
    return () => document.removeEventListener('keydown', handleKeyDown)
  }, [move])

  // A mouse press on a control must not take focus, or a click on the music icon would hold its
  // details open.
  function handleMouseDown(event: MouseEvent<HTMLDivElement>) {
    if (event.target instanceof Element && event.target.closest('button, .wrapped-music__song')) event.preventDefault()
  }

  // Focus moves into the player when it opens, and Escape leaves it (design D3).
  const rootRef = useRef<HTMLDivElement | null>(null)
  useEffect(() => {
    rootRef.current?.focus({ preventScroll: true })
  }, [])
  const onCloseRef = useRef(onClose)
  onCloseRef.current = onClose
  useEffect(() => {
    function handleEscape(event: KeyboardEvent) {
      if (event.key === 'Escape') onCloseRef.current()
    }
    document.addEventListener('keydown', handleEscape)
    return () => document.removeEventListener('keydown', handleEscape)
  }, [])

  // --- the music ---
  const byAnime = useMemo(() => songsByAnime(wrapped?.songs ?? []), [wrapped])
  const lists = useMemo(() => slides.map((one) => slideSongs(one, byAnime)), [slides, byAnime])
  const starts = useMemo(() => assignStartingSongs(slides, byAnime), [slides, byAnime])
  const music = useWrappedMusic({ enabled: ready, keys, lists, starts, slideIndex: current })
  const animeTitles = useMemo(() => (wrapped ? wrappedAnimeTitles(wrapped) : new Map<number, string>()), [wrapped])
  const animeTitleOf = useCallback(
    (song: WrappedSongDto) =>
      animeTitles.get(song.animeId) ?? (wrapped?.topSeries ? pickDisplayTitle(wrapped.topSeries.title, wrapped.topSeries.englishTitle) : ''),
    [animeTitles, wrapped],
  )

  if (refused) return <Navigate replace to={wrappedRecapPath(year)} />

  const atStart = current === 0
  const atEnd = current === lastIndex

  return (
    <div ref={rootRef} className="wrapped-player" tabIndex={-1} onMouseDown={handleMouseDown}>
      <h1 id="wrapped-player-title" className="visually-hidden">
        {name}
      </h1>
      {stageSize && <WrappedBackdrop slideKey={slide.key} background={scene.background} width={stageSize.width} height={stageSize.height} />}

      <div ref={stageRef} className="wrapped-player__stage">
        {sceneWidth > 0 && (
          <div
            key={current}
            className="wrapped-player__slide"
            role="group"
            aria-roledescription="slide"
            aria-label={wrappedSlideLabel(current, slides.length)}
            style={{ left: sceneLeft, top: sceneTop, width: sceneWidth, height: sceneHeight }}
          >
            <WrappedScene scene={scene} width={sceneWidth} />
            {!ready && scene.notice && (
              <div className="wrapped-player__notice" style={{ left: scene.notice.x * scale, top: scene.notice.y * scale, width: scene.notice.w * scale }}>
                {failed ? <LoadFailedNotice what="this Wrapped" onRetry={retry} /> : <LoadingNotice active={loading} className="wrapped-player__loading" />}
              </div>
            )}
          </div>
        )}
      </div>
      <p className="visually-hidden" aria-live="polite" aria-atomic="true">
        {ready ? `${wrappedSlideLabel(current, slides.length)}. ${slideText(slide)}` : ''}
      </p>

      {music.hasMusic && (
        <div className="wrapped-player__music">
          <WrappedMusicPlayer music={music} animeTitleOf={animeTitleOf} />
        </div>
      )}

      <button type="button" className="wrapped-player__close" onClick={onClose} aria-label={`Close ${name}`}>
        <CloseIcon />
      </button>

      <button
        type="button"
        className="wrapped-player__step wrapped-player__step--previous"
        onClick={() => move(-1)}
        disabled={!ready}
        aria-disabled={ready && atStart}
        aria-label="Previous slide"
      />
      <button
        type="button"
        className="wrapped-player__step wrapped-player__step--next"
        onClick={() => move(1)}
        disabled={!ready}
        aria-disabled={ready && atEnd}
        aria-label="Next slide"
      />
    </div>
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
