import { useCallback, useLayoutEffect, useRef, useState } from 'react'
import { useDragScroll } from './useDragScroll.ts'
import { useRestorableScroll } from './useRestorableScroll.ts'

// Scrolling for a horizontal poster strip, the profile's and a studio page's
// (add-studio-pages design.md D5): drag-to-scroll is `useDragScroll`'s
// (which also swallows the click ending a drag, so a drag never opens a
// tile), and scroll offset recording and restoration is
// `useRestorableScroll`'s; this composes that hook's ref callback with its
// own. `restoreKey` identifies this strip's section (and, for sections with
// a view control, the control's current value) so its offset is recorded and
// restored independently of the page's other strips (design.md decision 3).
//
// `fits` says whether every tile fits across the strip's visible width, and
// drives the strip's `--fits` class. On the profile every tile is the same
// fixed size whatever its picture, so ten entries always fit; it's still
// measured rather than counted because the measurement is exact. The last tile's
// right edge is compared with the strip's inner right edge, both taken from
// the first tile's left edge so the strip's own scroll offset cancels out.
// offsetLeft/offsetWidth are border-box and ignore transforms, so a
// hover-scaled tile can't tip the result, and the 1px tolerance absorbs
// their sub-pixel snapping, so ten tiles that exactly fill the strip never
// read as overflowing. A ResizeObserver on the strip and each tile
// re-measures when the window resizes, and the node-list diff in
// `observeTiles` re-measures after a filter switch swaps the tiles.
export function useStripScroll(restoreKey: string) {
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
