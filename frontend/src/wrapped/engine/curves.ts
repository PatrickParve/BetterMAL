import type { Point } from './camera.ts'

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

export const axes = (of: (axis: 0 | 1 | 2) => number): Point => [of(0), of(1), of(2)]

// A way of `T` seconds from `p0`, left at the speed `v0`, to `p1`, reached at `v1`: where it is once the
// part `u` of them is over.
export function hermiteAt(p0: Point, v0: Point, p1: Point, v1: Point, T: number, u: number): Point {
  const u2 = u * u
  const u3 = u2 * u
  const h00 = 2 * u3 - 3 * u2 + 1
  const h10 = u3 - 2 * u2 + u
  const h01 = 3 * u2 - 2 * u3
  const h11 = u3 - u2
  return axes((d) => h00 * p0[d] + h10 * T * v0[d] + h01 * p1[d] + h11 * T * v1[d])
}

// Seconds on the clock that events are stamped with.
export const now = (): number => performance.now() / 1000

// An animation counts from this frame, not from whenever the browser gets round to it.
export function startNow(a: Animation): Animation {
  const tl = document.timeline.currentTime
  if (tl !== null) a.startTime = tl
  return a
}
