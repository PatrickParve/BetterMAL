// The curves and the clock of a Wrapped's motion (redesign-wrapped-engine design.md D1), ported
// from the design's engine with its names and constants, so the two can be read side by side. The
// same curves stand in `stage/stage.css`, where most of the motion lives.

// The perspective in px. The world and the words fixed to the screen share it.
export const P = 1500

export const PUSH = 'cubic-bezier(.7,0,.2,1)'
export const SETTLE = 'cubic-bezier(.16,1,.3,1)'

// A soft step from 0 at `a` to 1 at `b`.
export function sm(a: number, b: number, x: number): number {
  const t = Math.max(0, Math.min(1, (x - a) / (b - a)))
  return t * t * (3 - 2 * t)
}

export const cl = (x: number): number => Math.max(0, Math.min(1, x))

// Seconds on the clock that events are stamped with.
export const now = (): number => performance.now() / 1000

// An animation counts from this frame, not from whenever the browser gets round to it.
export function startNow(a: Animation): Animation {
  const tl = document.timeline.currentTime
  if (tl !== null) a.startTime = tl
  return a
}
