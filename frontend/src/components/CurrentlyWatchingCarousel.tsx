import { useEffect, useRef, useState } from 'react'
import { AnimeCard } from './AnimeCard.tsx'
import { ProgressBar } from './ProgressBar.tsx'
import type { CurrentlyWatchingItemDto, IncrementTarget, UserAnimeEntryDto } from '../api/types.ts'
import { useEpisodeIncrement, useSetEpisodesWatched } from '../context/CompletionPromptContext.tsx'
import { useDragScroll } from '../hooks/useDragScroll.ts'
import { episodeCeiling, hasAiredEpisodes, pickDisplayTitle } from '../utils/anime.ts'
import './CurrentlyWatchingCarousel.css'

type CurrentlyWatchingCarouselProps = {
  items: CurrentlyWatchingItemDto[]
  onEntrySaved: (entry: UserAnimeEntryDto) => void
  onCompleted: () => void
}

// The card-to-card distance along the track, the step an arrow click scrolls
// by and a released drag settles to; null while there are fewer than two
// cards to measure it between.
function cardStep(track: HTMLElement): number | null {
  const first = track.children[0]
  const second = track.children[1]
  if (!first || !second) return null
  const step = second.getBoundingClientRect().left - first.getBoundingClientRect().left
  return step > 0 ? step : null
}

// "Currently watching" row on the main page: a horizontal carousel bounded
// to exactly 5 visible cards — no part of a 6th card is visible at any
// resting scroll position, at either end. When more entries exist, the row
// scrolls as a plain bounded list — it stops at the first card and at the
// last card, in arrow-click, mouse-drag and native trackpad/touch scrolling
// alike. Each card shows the shared watched/total progress bar and count in
// the card's `footer` slot, outside the card's link, so the whole progress
// row navigates nowhere while clicking the picture or title still opens the
// detail page.
export function CurrentlyWatchingCarousel({ items, onEntrySaved, onCompleted }: CurrentlyWatchingCarouselProps) {
  const trackRef = useRef<HTMLDivElement>(null)
  const [pendingId, setPendingId] = useState<number | null>(null)
  const [bounds, setBounds] = useState({ overflowing: false, atStart: true, atEnd: true })
  const incrementEpisode = useEpisodeIncrement()
  const setEpisodesWatched = useSetEpisodesWatched()

  // Dragging the track with the mouse scrolls it (main-dashboard "The
  // Currently watching row scrolls by dragging"); a released drag settles on
  // the nearest whole card, the same position an arrow click lands on, so no
  // part of a 6th card shows at rest. Only a drag settles: trackpad and touch
  // scrolling stay native, and a plain click leaves the position alone.
  const dragScroll = useDragScroll({
    enabled: bounds.overflowing,
    onRelease: (dragged) => {
      const node = trackRef.current
      const step = node && cardStep(node)
      if (!dragged || !node || !step) return
      node.scrollTo({ left: Math.round(node.scrollLeft / step) * step, behavior: 'smooth' })
    },
  })

  // Arrows only make sense when the row actually overflows, and each one
  // disables once the row can no longer move further in its direction —
  // recompute on resize (font/zoom/window changes), on scroll (arrow click,
  // trackpad, touch) and whenever the item count changes.
  useEffect(() => {
    const node = trackRef.current
    if (!node || items.length === 0) return

    function updateBounds() {
      const { scrollLeft, scrollWidth, clientWidth } = node!
      setBounds({
        overflowing: scrollWidth > clientWidth + 1,
        atStart: scrollLeft <= 1,
        atEnd: scrollLeft >= scrollWidth - clientWidth - 1,
      })
    }

    updateBounds()
    const observer = new ResizeObserver(updateBounds)
    observer.observe(node)
    node.addEventListener('scroll', updateBounds)
    return () => {
      observer.disconnect()
      node.removeEventListener('scroll', updateBounds)
    }
  }, [items])

  if (items.length === 0) return null

  // Step by exactly one card width so an arrow click always lands on the
  // next/previous card, never a partial one — rounding to the nearest card
  // boundary first keeps this exact even after a manual trackpad scroll has
  // left the position off-grid.
  function scroll(direction: 1 | -1) {
    const node = trackRef.current
    const step = node && cardStep(node)
    if (!node || !step) return
    const target = Math.round(node.scrollLeft / step) * step + direction * step
    node.scrollTo({ left: target, behavior: 'smooth' })
  }

  function buildTarget(item: CurrentlyWatchingItemDto): IncrementTarget {
    return {
      animeId: item.animeId,
      animeTitle: pickDisplayTitle(item.title, item.englishTitle),
      pictureUrl: item.pictureUrl,
      episodesWatched: item.episodesWatched,
      // main-dashboard: this section also holds Rewatching entries, so the
      // pre-increment status has to come from the item itself rather than
      // being assumed Watching — otherwise a rewatch reaching the total would
      // incorrectly trip the completion-score prompt. A saved edit gives the
      // card its new status too (HomePage), so one that was completed, or put
      // back On hold by lowering its count, says so here.
      previousStatus: item.status,
      completedAt: item.completedAt,
      totalEpisodes: item.totalEpisodes,
      airingStatus: item.airingStatus,
      episodesAired: item.episodesAired,
      currentScore: item.myScore,
      // Needed only for a card that lowering its count put back On hold or
      // Dropped, and the save that did it gave it.
      rewatchCount: item.rewatchCount ?? null,
      // CurrentlyWatchingItemDto carries no media type — the completion
      // prompt's save-and-rank action stays hidden for a Music/CM/PV entry
      // completed from here (null means unavailable, not "not short-form").
      mediaType: null,
      onSaved: onEntrySaved,
      onCompleted,
    }
  }

  async function increment(item: CurrentlyWatchingItemDto) {
    if (pendingId !== null) return
    setPendingId(item.animeId)
    try {
      await incrementEpisode(buildTarget(item))
    } finally {
      setPendingId(null)
    }
  }

  async function setWatched(item: CurrentlyWatchingItemDto, value: number) {
    if (pendingId !== null) return
    setPendingId(item.animeId)
    try {
      await setEpisodesWatched(buildTarget(item), value)
    } finally {
      setPendingId(null)
    }
  }

  return (
    <section className="dashboard-section dashboard-section--carousel">
      <h2>Currently watching</h2>
      <div className="carousel">
        {bounds.overflowing && (
          <button
            type="button"
            className="carousel__arrow"
            onClick={() => scroll(-1)}
            disabled={bounds.atStart}
            aria-label="Scroll left"
          >
            ‹
          </button>
        )}
        <div
          className={bounds.overflowing ? 'carousel__track carousel__track--draggable' : 'carousel__track'}
          ref={trackRef}
          {...dragScroll}
        >
          {items.map((item) => (
            <AnimeCard
              key={item.animeId}
              animeId={item.animeId}
              title={item.title}
              englishTitle={item.englishTitle}
              pictureUrl={item.pictureUrl}
              className="carousel__card"
              footer={
                <>
                  {hasAiredEpisodes(item.airingStatus, item.episodesAired) && (
                    <ProgressBar
                      watched={item.episodesWatched}
                      total={item.totalEpisodes}
                      // Gated on airing status, not just an aired count being present:
                      // a finished show's aired count equals its total, so an ungated
                      // fill would paint every finished card's track solid blue.
                      aired={item.currentlyAiring ? item.episodesAired : null}
                      onIncrement={() => increment(item)}
                      onSetWatched={(value) => setWatched(item, value)}
                      max={episodeCeiling(item.episodesAired, item.totalEpisodes)}
                      incrementPending={pendingId === item.animeId}
                      incrementLabel={`Increment episodes watched for ${pickDisplayTitle(item.title, item.englishTitle)}`}
                    />
                  )}
                  {item.nextEpisode && (
                    <span className="carousel__countdown">
                      Next ep: in {item.nextEpisode.days} days, {item.nextEpisode.hours} h
                    </span>
                  )}
                </>
              }
            />
          ))}
        </div>
        {bounds.overflowing && (
          <button
            type="button"
            className="carousel__arrow"
            onClick={() => scroll(1)}
            disabled={bounds.atEnd}
            aria-label="Scroll right"
          >
            ›
          </button>
        )}
      </div>
    </section>
  )
}
