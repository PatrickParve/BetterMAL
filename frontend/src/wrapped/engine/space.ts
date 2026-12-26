import type { CameraPath, Point } from './camera.ts'

// What an edition hands to the engine (redesign-wrapped-engine design.md D3). All places are in
// world units, already moved to their scene's own place in the space.

export interface SceneMotion {
  key: string
  // Where in the world the scene's pictures stand.
  origin: Point
  path: CameraPath
  // Seconds from entering the scene until it has come to rest.
  ready: number
  // Seconds from entering it until its pictures and words set off.
  switchOn: number
  // How bright the sky is behind it, 0 to 1.
  sky: number
  // From how far beside its own place the clouds are seen, where they hang in another order than the
  // scenes play in.
  skyShift?: Point
}

// A cloud between the stars: which texture (violet, teal or ember), where, how large, how strong.
export type Nebula = [texture: 'v' | 't' | 'e', x: number, y: number, z: number, width: number, height: number, alpha: number]

// A line of light from one place to another, drawn from `start` on, in seconds after entering.
export type Thread = [x1: number, y1: number, z1: number, x2: number, y2: number, z2: number, start: number]

// A light for each day, with its episodes and when it comes up. Flag 1 marks the best weekday's
// days, which warm up at `sun`; flag 2 the busiest day, which lights at `bus`.
export interface Calendar {
  pts: [x: number, y: number, z: number, episodes: number, start: number, flag: number][]
  sun: number
  bus: number
}

// A comet that travels from day to day between `t0` and `t1`, a bead for each. A hot one glows red.
export interface Comet {
  pts: [x: number, y: number, z: number, episodes: number, hot: number][]
  t0: number
  t1: number
}

// The one wall that ripples under the pointer: its scene, its grid, and how far apart its cards
// stand. Every card of it knows its column and row (`WallCard` in pieces/).
export interface Wall {
  scene: string
  columns: number
  rows: number
  pitch: [x: number, y: number]
}

export interface Space {
  scenes: SceneMotion[]
  nebulae: Nebula[]
  // By the key of the scene each belongs to.
  threads: Record<string, Thread[]>
  calendar: Record<string, Calendar>
  comet: Record<string, Comet>
  wall?: Wall
}
