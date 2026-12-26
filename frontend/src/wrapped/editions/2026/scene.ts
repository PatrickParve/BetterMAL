import type { ReactNode } from 'react'
import type { Calendar, Comet, Nebula, Thread, Wall } from '../../engine/space.ts'
import { fitText, type Face } from '../../pieces/fitText.ts'
import type { Anchor, View } from '../../pieces/place.ts'

// The seventeen scenes, in the design's order. In which a year plays them is `order.ts`'s to say.
export type SceneKey =
  | 'opening'
  | 'hours'
  | 'months'
  | 'series'
  | 'days'
  | 'busiest'
  | 'streak'
  | 'genre'
  | 'studio'
  | 'take'
  | 'seasons'
  | 'favourites'
  | 'rewatched'
  | 'topMovie'
  | 'topShow'
  | 'topFive'
  | 'summary'

// What a file of `scenes/` makes of its part of the story, or null when the year has none
// (redesign-wrapped-scenes design.md D1, D4): everything a scene shows, where it stands in the
// scene's own space, and when it comes. `index.ts` gives it its songs and its place in the world.
// The numbers are those of the design's script (`reference/build_wrapped.py`), whose lines each
// scene names, and D4 says what becomes of them in years with less or more to tell.
export interface Scene {
  key: SceneKey
  name: string
  view: View
  // The pictures with the words that stand among them, and the words fixed to the screen.
  World: ReactNode
  Type: ReactNode
  ready: number
  // Where it isn't the usual 0.55 s, and full light.
  switchOn?: number
  sky?: number
  // The same words for a screen reader.
  spoken: string
  // What the Summary says of it, in the year's six figures.
  figure?: [name: string, value: string]
  nebulae: Nebula[]
  threads?: Thread[]
  calendar?: Calendar
  comet?: Comet
  wall?: Omit<Wall, 'scene'>
}

// Words held by the middle of their upper edge, or by its right end, instead of the left one.
export const CENTRED: Anchor = { ax: '-50%' }
export const FROM_RIGHT: Anchor = { ax: '-100%' }

// A cloud of the sky, in its texture's own shape.
export const cloud = (texture: Nebula[0], x: number, y: number, z: number, width: number, alpha: number): Nebula => [
  texture,
  x,
  y,
  z,
  width,
  Math.round((width * 9) / 16),
  alpha,
]

// How wide words are on one line.
export const widthOf = (text: string, size: number, face: Face): number =>
  fitText(text, { width: Infinity, height: size, size, smallest: size, leading: 1 }, face).width

export const clamp = (v: number, least: number, most: number): number => Math.max(least, Math.min(most, v))
