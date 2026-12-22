import { useEffect, useRef, useState, type FocusEvent, type KeyboardEvent, type PointerEvent } from 'react'
import { TIMELINE_CARDS } from './timelineGame.ts'
import { REORDER_MS, SETTLE_MS } from './timelineTiming.ts'

// What the board lends the dragging: its order and how to change it, its elements,
// and where to say and keep what happened. Read afresh on every event, so the
// handlers can be made once.
export type TimelineDragHost = {
  /** Whether a card can be picked up now: the game is in play. */
  canMove: () => boolean
  /** The order on screen, earliest first, as it stands this moment. */
  order: () => number[]
  /** Changes the order on screen, the other cards gliding to their new places over `ms`. */
  reorder: (next: number[], ms: number) => void
  card: (id: number) => HTMLElement | undefined
  /** The five places along the timeline, earliest first. Their boxes don't move with the cards in them. */
  slots: () => HTMLElement[]
  /** The title a card shows, for what's announced. */
  title: (id: number) => string
  announce: (text: string) => void
  /** A card was dropped, by the pointer or the keyboard: the order on screen is now mine. */
  onArranged: (order: number[]) => void
}

export type TimelineDrag = {
  /** The card whose copy is being dragged: its own place shows as a hole. */
  holeId: number | null
  /** The card picked up from the keyboard. */
  pickedId: number | null
  /** A card is following the pointer. */
  dragging: boolean
  onPointerDown: (id: number, event: PointerEvent<HTMLElement>) => void
  onKeyDown: (id: number, event: KeyboardEvent<HTMLElement>) => void
  onBlur: (id: number, event: FocusEvent<HTMLElement>) => void
  /** Before the order is checked: a card picked up from the keyboard is put down where it is. */
  release: () => void
  /** True from a reorder until the board has drawn it: focus lost then is the DOM moving, not me. */
  moving: { current: boolean }
}

// How far the pointer moves before a press becomes a drag, so a click moves nothing.
const LIFT_DISTANCE_PX = 4
// Within this distance of the window's top or bottom, a drag scrolls the page.
const EDGE_PX = 56

const NARROW = '(max-width: 640px)'

const reducedMotion = () => window.matchMedia('(prefers-reduced-motion: reduce)').matches

// The dragged copy goes on and off the page with a mark on the root, which gives the
// whole page the closed hand while there is a copy (TimelineBoard.css). A class rather
// than a `:has()` rule: that rule made every page restyle itself whenever anything
// appeared or disappeared anywhere in it.
const DRAGGING = 'tl-dragging'

function addCopy(copy: Element) {
  document.body.append(copy)
  document.documentElement.classList.add(DRAGGING)
}

function removeCopy(copy: Element) {
  copy.remove()
  document.documentElement.classList.remove(DRAGGING)
}

// `id` taken out and put back in at `to`.
export function movedTo(order: readonly number[], id: number, to: number): number[] {
  const next = order.filter((x) => x !== id)
  next.splice(to, 0, id)
  return next
}

type PointerDrag = {
  id: number
  pointerId: number
  /** Where the press was. */
  x0: number
  y0: number
  /** Where in the card the press was, so the copy keeps that point under the pointer. */
  offsetX: number
  offsetY: number
  /** The latest pointer position. */
  x: number
  y: number
  /** The order before the drag, for Escape. */
  start: number[]
  /** The copy that follows the pointer, once the press has become a drag. */
  ghost: HTMLElement | null
}

type Settling = { finish: () => void; timer: number }

// Dragging Timeline's cards into order (add-timeline-game design.md D10, D11), with no
// library: Pointer Events, as the ranking editor's dragging is, and the keyboard.
//
// A press picks a card up once the pointer has moved 4px. Its own place becomes a
// dashed hole, and a copy, tilted and lifted, follows the pointer: its position is
// written straight to its style on every move, with no React state per move. The place
// under the pointer is the one whose centre is nearest along the timeline (across on a
// wide window, down on a narrow one), and when it changes the board's order changes, the
// other cards gliding aside. The move, the release and a cancel are heard on `window`
// for the drag's own pointer, not through pointer capture: a keyed reorder moves the
// dragged card's node, which releases a capture, after which the drag would stop
// following. A drop glides the copy into the hole; Escape or a cancelled pointer puts
// the order back as it was and glides the copy home. Near the top or bottom of the
// window the page scrolls a little each frame, so every place can be reached.
//
// From the keyboard, Space or Enter picks the focused card up where it stands, the arrow
// keys move it a place, Home and End to either end, Space or Enter drop it, and Escape
// puts it back. Each step is announced. Every key handled here is claimed, so none
// scrolls the page.
export function useTimelineDrag(host: TimelineDragHost): TimelineDrag {
  const hostRef = useRef(host)
  hostRef.current = host

  const [holeId, setHoleId] = useState<number | null>(null)
  const [pickedId, setPickedId] = useState<number | null>(null)
  const [dragging, setDragging] = useState(false)

  const pointerRef = useRef<PointerDrag | null>(null)
  const settlingRef = useRef<Settling | null>(null)
  const pickRef = useRef<{ id: number; start: number[] } | null>(null)
  const scrollFrameRef = useRef(0)
  const movingRef = useRef(false)
  const handlersRef = useRef<{
    move: (event: globalThis.PointerEvent) => void
    up: (event: globalThis.PointerEvent) => void
    cancel: (event: globalThis.PointerEvent) => void
    key: (event: globalThis.KeyboardEvent) => void
  } | null>(null)

  const place = (id: number) => hostRef.current.order().indexOf(id) + 1
  const say = (text: string) => hostRef.current.announce(text)

  function reorder(next: number[]) {
    movingRef.current = true
    hostRef.current.reorder(next, REORDER_MS)
  }

  // The slot whose centre is nearest the pointer along the timeline.
  function slotUnder(x: number, y: number): number {
    const narrow = window.matchMedia(NARROW).matches
    const along = narrow ? y : x
    let best = 0
    let bestDistance = Infinity
    hostRef.current.slots().forEach((slot, index) => {
      const rect = slot.getBoundingClientRect()
      const centre = narrow ? rect.top + rect.height / 2 : rect.left + rect.width / 2
      const distance = Math.abs(along - centre)
      if (distance < bestDistance) {
        bestDistance = distance
        best = index
      }
    })
    return best
  }

  function retarget(drag: PointerDrag) {
    if (!hostRef.current.canMove()) return
    const order = hostRef.current.order()
    const to = slotUnder(drag.x, drag.y)
    if (to !== order.indexOf(drag.id)) reorder(movedTo(order, drag.id, to))
  }

  function stopEdgeScroll() {
    cancelAnimationFrame(scrollFrameRef.current)
    scrollFrameRef.current = 0
  }

  // Scrolls while the pointer is near the window's top or bottom, faster the nearer it
  // is, and finds the place under it again as the page moves beneath.
  function edgeScroll() {
    const speedAt = (y: number) =>
      y < EDGE_PX ? -(EDGE_PX - y) / 4 : y > window.innerHeight - EDGE_PX ? (y - (window.innerHeight - EDGE_PX)) / 4 : 0
    const drag = pointerRef.current
    if (!drag?.ghost || speedAt(drag.y) === 0) {
      stopEdgeScroll()
      return
    }
    if (scrollFrameRef.current !== 0) return
    const tick = () => {
      const current = pointerRef.current
      const speed = current?.ghost ? speedAt(current.y) : 0
      if (!current || speed === 0) {
        scrollFrameRef.current = 0
        return
      }
      window.scrollBy(0, speed)
      retarget(current)
      scrollFrameRef.current = requestAnimationFrame(tick)
    }
    scrollFrameRef.current = requestAnimationFrame(tick)
  }

  function lift(drag: PointerDrag) {
    const card = hostRef.current.card(drag.id)
    if (!card) return
    const rect = card.getBoundingClientRect()
    const ghost = card.cloneNode(true) as HTMLElement
    ghost.classList.remove('tl-card--play', 'tl-card--picked')
    ghost.classList.add('tl-card--lifted')
    // A picture only: nothing in it can be reached or read.
    ghost.setAttribute('aria-hidden', 'true')
    ghost.inert = true
    ghost.removeAttribute('data-anime-id')
    for (const el of ghost.querySelectorAll('[id]')) el.removeAttribute('id')
    Object.assign(ghost.style, {
      left: `${rect.left}px`,
      top: `${rect.top}px`,
      width: `${rect.width}px`,
      height: `${rect.height}px`,
    })
    addCopy(ghost)
    drag.ghost = ghost
    setHoleId(drag.id)
    setDragging(true)
    say(`Picked up ${hostRef.current.title(drag.id)}, place ${place(drag.id)} of ${TIMELINE_CARDS}.`)
  }

  function detach() {
    const handlers = handlersRef.current
    if (handlers) {
      window.removeEventListener('pointermove', handlers.move)
      window.removeEventListener('pointerup', handlers.up)
      window.removeEventListener('pointercancel', handlers.cancel)
      window.removeEventListener('keydown', handlers.key, true)
    }
    stopEdgeScroll()
    pointerRef.current = null
    setDragging(false)
  }

  // The copy glides into its card's place, the place it was dropped in or, cancelled,
  // the one it started from, and then goes. The place is found by its slot, whose box
  // doesn't move while the cards glide.
  function settle(drag: PointerDrag, cancelled: boolean) {
    const ghost = drag.ghost
    if (!ghost) return
    const order = hostRef.current.order()
    const index = order.indexOf(drag.id)
    const finish = () => {
      if (settlingRef.current) window.clearTimeout(settlingRef.current.timer)
      settlingRef.current = null
      removeCopy(ghost)
      setHoleId(null)
      const title = hostRef.current.title(drag.id)
      say(
        cancelled
          ? `${title} put back, place ${index + 1} of ${TIMELINE_CARDS}.`
          : `Dropped ${title}, place ${index + 1} of ${TIMELINE_CARDS}.`,
      )
      if (!cancelled) hostRef.current.onArranged(order)
    }
    const slot = hostRef.current.slots()[index]
    if (!slot || reducedMotion()) {
      finish()
      return
    }
    const target = slot.getBoundingClientRect()
    ghost.classList.add('tl-card--settling')
    ghost.style.left = `${target.left}px`
    ghost.style.top = `${target.top}px`
    settlingRef.current = { finish, timer: window.setTimeout(finish, SETTLE_MS + 20) }
  }

  // The game was checked or ended while a card was held (from the keyboard, with the
  // button still down): the copy goes, and nothing is moved, dropped or kept.
  function abandon(drag: PointerDrag) {
    detach()
    if (drag.ghost) removeCopy(drag.ghost)
    setHoleId(null)
  }

  // A drop still gliding home ends at once, before anything else is picked up.
  function finishSettling() {
    settlingRef.current?.finish()
  }

  function dropPicked(announce: boolean) {
    const pick = pickRef.current
    if (!pick) return
    pickRef.current = null
    setPickedId(null)
    const order = hostRef.current.order()
    if (announce) say(`Dropped ${hostRef.current.title(pick.id)}, place ${place(pick.id)} of ${TIMELINE_CARDS}.`)
    hostRef.current.onArranged(order)
  }

  if (handlersRef.current === null) {
    handlersRef.current = {
      move(event) {
        const drag = pointerRef.current
        if (!drag || event.pointerId !== drag.pointerId) return
        if (!hostRef.current.canMove()) {
          abandon(drag)
          return
        }
        drag.x = event.clientX
        drag.y = event.clientY
        if (!drag.ghost) {
          if (Math.hypot(drag.x - drag.x0, drag.y - drag.y0) < LIFT_DISTANCE_PX) return
          lift(drag)
          if (!drag.ghost) return
        }
        drag.ghost.style.left = `${drag.x - drag.offsetX}px`
        drag.ghost.style.top = `${drag.y - drag.offsetY}px`
        retarget(drag)
        edgeScroll()
      },
      up(event) {
        const drag = pointerRef.current
        if (!drag || event.pointerId !== drag.pointerId) return
        if (!hostRef.current.canMove()) {
          abandon(drag)
          return
        }
        detach()
        if (drag.ghost) settle(drag, false)
      },
      cancel(event) {
        const drag = pointerRef.current
        if (!drag || event.pointerId !== drag.pointerId) return
        if (!hostRef.current.canMove()) {
          abandon(drag)
          return
        }
        detach()
        if (!drag.ghost) return
        reorder(drag.start)
        settle(drag, true)
      },
      // Escape during a drag puts the order back. Claimed in the capture phase, so
      // nothing else on the page takes it too.
      key(event) {
        const drag = pointerRef.current
        if (event.key !== 'Escape' || !drag?.ghost) return
        event.preventDefault()
        event.stopPropagation()
        if (!hostRef.current.canMove()) {
          abandon(drag)
          return
        }
        detach()
        reorder(drag.start)
        settle(drag, true)
      },
    }
  }

  // Leaving mid-drag takes the copy and the listeners with it.
  useEffect(
    () => () => {
      detach()
      const settling = settlingRef.current
      if (settling) {
        window.clearTimeout(settling.timer)
        settlingRef.current = null
      }
      // The copy in hand, or one still gliding home.
      for (const copy of document.querySelectorAll('.tl-card--lifted')) removeCopy(copy)
    },
    // The handlers read everything through refs, so they're the same for the board's life.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  )

  function onPointerDown(id: number, event: PointerEvent<HTMLElement>) {
    if (!hostRef.current.canMove() || pointerRef.current !== null) return
    if (event.button !== 0 || !event.isPrimary) return
    // On a narrow window, where the page scrolls, a finger drags a row only by its grip,
    // so a swipe anywhere else scrolls the page (the row is `pan-y` there).
    const onGrip = event.target instanceof Element && event.target.closest('.tl-card__grip') !== null
    if (event.pointerType === 'touch' && window.matchMedia(NARROW).matches && !onGrip) return
    const card = hostRef.current.card(id)
    if (!card) return
    event.preventDefault()
    finishSettling()
    dropPicked(false)
    const rect = card.getBoundingClientRect()
    pointerRef.current = {
      id,
      pointerId: event.pointerId,
      x0: event.clientX,
      y0: event.clientY,
      offsetX: event.clientX - rect.left,
      offsetY: event.clientY - rect.top,
      x: event.clientX,
      y: event.clientY,
      start: hostRef.current.order().slice(),
      ghost: null,
    }
    const handlers = handlersRef.current!
    window.addEventListener('pointermove', handlers.move)
    window.addEventListener('pointerup', handlers.up)
    window.addEventListener('pointercancel', handlers.cancel)
    window.addEventListener('keydown', handlers.key, true)
  }

  function onKeyDown(id: number, event: KeyboardEvent<HTMLElement>) {
    if (!hostRef.current.canMove() || pointerRef.current !== null) return
    if (event.altKey || event.ctrlKey || event.metaKey) return
    const key = event.key
    const pick = pickRef.current
    const title = hostRef.current.title(id)

    if (pick === null || pick.id !== id) {
      if (key !== ' ' && key !== 'Enter') return
      event.preventDefault()
      finishSettling()
      dropPicked(false)
      pickRef.current = { id, start: hostRef.current.order().slice() }
      setPickedId(id)
      say(`Picked up ${title}, place ${place(id)} of ${TIMELINE_CARDS}.`)
      return
    }

    const order = hostRef.current.order()
    const at = order.indexOf(id)
    const last = order.length - 1
    const to =
      key === 'ArrowLeft' || key === 'ArrowUp'
        ? Math.max(0, at - 1)
        : key === 'ArrowRight' || key === 'ArrowDown'
          ? Math.min(last, at + 1)
          : key === 'Home'
            ? 0
            : key === 'End'
              ? last
              : null
    if (to !== null) {
      event.preventDefault()
      if (to !== at) reorder(movedTo(order, id, to))
      say(`${title}, place ${to + 1} of ${TIMELINE_CARDS}.`)
      return
    }
    if (key === ' ' || key === 'Enter') {
      event.preventDefault()
      dropPicked(true)
      return
    }
    if (key === 'Escape') {
      event.preventDefault()
      event.stopPropagation()
      pickRef.current = null
      setPickedId(null)
      if (pick.start.join() !== order.join()) reorder(pick.start)
      say(`${title} put back, place ${pick.start.indexOf(id) + 1} of ${TIMELINE_CARDS}.`)
    }
  }

  // Focus leaving the card in hand (Tab, a click elsewhere) puts it down where it is.
  // Focus lost because the board moved the card's node is no such thing, and the board
  // gives it back.
  function onBlur(id: number, event: FocusEvent<HTMLElement>) {
    if (pickRef.current?.id !== id || movingRef.current) return
    if (event.relatedTarget instanceof Node && event.currentTarget.contains(event.relatedTarget)) return
    dropPicked(true)
  }

  function release() {
    finishSettling()
    dropPicked(false)
  }

  return { holeId, pickedId, dragging, onPointerDown, onKeyDown, onBlur, release, moving: movingRef }
}
