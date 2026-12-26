import type { WrappedStoryDto } from '../../api/types.ts'
import { tmdbRendition } from '../../utils/anime.ts'
import type { Same } from '../stage/stageData.ts'

// Whether two pictures show the same artwork (redesign-wrapped-engine design.md D10), so that no
// drawing is shown twice as two pictures. An edition picks with `firstOther`, the stage has a
// `Comparison` find out what isn't known yet, and the edition picks again.

// ---- the method, measured in `reference/same-artwork.mjs`; its numbers were chosen together
// Both pictures are shrunk to about 576 cells, and only their edges are kept: how much lighter the
// cell to the right is than the one to the left, and the cell below than the one above. Then one is
// laid over the other at every shift, and at zooms up to double, as long as 62 % of the smaller
// frame is covered. The best correlation found is the score, 1 for the same picture. So another crop,
// another background or other words on a drawing don't hide it. A coarse search with a quarter of the
// cells finds the four most promising spots, and only those are measured in full.
export const LIMIT = 0.39
const CELLS = 576
const COARSE = 144
const COVER = 0.62
const SPOTS = 4
const ZOOMS = [1, 1.12, 1.26, 1.42, 1.6, 1.8, 2]

// The grey values of a picture as running sums, so that any box of it can be averaged at once, and
// its edges by cells and zoom, once they were needed.
export interface Drawing {
  width: number
  height: number
  sums: Float64Array
  edges: Map<string, Edges>
}

interface Edges {
  w: number
  h: number
  // Two for each cell: across and down.
  values: Float32Array
}

let canvas: HTMLCanvasElement | null = null

// Averaging is done here and not by `drawImage`, whose smoothing differs between browsers.
export function read(image: HTMLImageElement): Drawing {
  canvas ??= document.createElement('canvas')
  const width = (canvas.width = image.naturalWidth)
  const height = (canvas.height = image.naturalHeight)
  const context = canvas.getContext('2d', { willReadFrequently: true })!
  context.drawImage(image, 0, 0)
  const { data } = context.getImageData(0, 0, width, height)
  const sums = new Float64Array((width + 1) * (height + 1))
  for (let y = 0; y < height; y++) {
    let row = 0
    for (let x = 0; x < width; x++) {
      const k = (y * width + x) * 4
      row += (data[k] + data[k + 1] + data[k + 2]) / 3
      sums[(y + 1) * (width + 1) + x + 1] = sums[y * (width + 1) + x + 1] + row
    }
  }
  return { width, height, sums, edges: new Map() }
}

function edgesOf(drawing: Drawing, cells: number, zoom: number): Edges {
  const key = `${cells}:${zoom}`
  const known = drawing.edges.get(key)
  if (known) return known
  const { width, height, sums } = drawing
  const across = Math.sqrt((cells * width) / height)
  const w = Math.round(across * zoom)
  const h = Math.round((cells / across) * zoom)
  const grey = new Float32Array(w * h)
  const at = (row: number, column: number) => sums[row * (width + 1) + column]
  for (let y = 0; y < h; y++) {
    const top = Math.floor((y * height) / h)
    const bottom = Math.max(top + 1, Math.floor(((y + 1) * height) / h))
    for (let x = 0; x < w; x++) {
      const left = Math.floor((x * width) / w)
      const right = Math.max(left + 1, Math.floor(((x + 1) * width) / w))
      grey[y * w + x] = (at(bottom, right) - at(top, right) - at(bottom, left) + at(top, left)) / ((bottom - top) * (right - left))
    }
  }
  const values = new Float32Array(w * h * 2)
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const k = (y * w + x) * 2
      if (x > 0 && x < w - 1) values[k] = grey[y * w + x + 1] - grey[y * w + x - 1]
      if (y > 0 && y < h - 1) values[k + 1] = grey[(y + 1) * w + x] - grey[(y - 1) * w + x]
    }
  }
  const edges = { w, h, values }
  drawing.edges.set(key, edges)
  return edges
}

const overlap = (a: number, b: number, shift: number) => Math.min(a, shift + b) - Math.max(0, shift)

function covers(a: Edges, b: Edges, dx: number, dy: number): boolean {
  const w = overlap(a.w, b.w, dx)
  const h = overlap(a.h, b.h, dy)
  return w > 0 && h > 0 && w * h >= COVER * a.w * a.h
}

function correlation(a: Edges, b: Edges, dx: number, dy: number): number {
  const x0 = Math.max(0, dx)
  const x1 = Math.min(a.w, dx + b.w)
  const y0 = Math.max(0, dy)
  const y1 = Math.min(a.h, dy + b.h)
  const n = (x1 - x0) * (y1 - y0)
  let ax = 0
  let ay = 0
  let bx = 0
  let by = 0
  let aa = 0
  let bb = 0
  let ab = 0
  for (let y = y0; y < y1; y++) {
    let i = (y * a.w + x0) * 2
    let j = ((y - dy) * b.w + x0 - dx) * 2
    for (let x = x0; x < x1; x++, i += 2, j += 2) {
      const p = a.values[i]
      const q = a.values[i + 1]
      const r = b.values[j]
      const s = b.values[j + 1]
      ax += p
      ay += q
      bx += r
      by += s
      aa += p * p + q * q
      bb += r * r + s * s
      ab += p * r + q * s
    }
  }
  const spread = (aa - (ax * ax + ay * ay) / n) * (bb - (bx * bx + by * by) / n)
  return spread > 0 ? (ab - (ax * bx + ay * by) / n) / Math.sqrt(spread) : -1
}

interface Spot {
  score: number
  x: number
  y: number
  p: Drawing
  q: Drawing
  zoom: number
}

export function sameness(first: Drawing, second: Drawing): number {
  const spots: Spot[] = []
  for (const zoom of ZOOMS) {
    const ways = [[first, second], [second, first]]
    for (const [p, q] of zoom === 1 ? ways.slice(0, 1) : ways) {
      const a = edgesOf(p, COARSE, 1)
      const b = edgesOf(q, COARSE, zoom)
      let best: Spot | null = null
      for (let dy = 1 - b.h; dy < a.h; dy++) {
        for (let dx = 1 - b.w; dx < a.w; dx++) {
          if (!covers(a, b, dx, dy)) continue
          const score = correlation(a, b, dx, dy)
          if (!best || score > best.score) best = { score, x: dx / a.w, y: dy / a.h, p, q, zoom }
        }
      }
      if (best) spots.push(best)
    }
  }
  let result = -1
  for (const { x, y, p, q, zoom } of spots.sort((s, t) => t.score - s.score).slice(0, SPOTS)) {
    const a = edgesOf(p, CELLS, 1)
    const b = edgesOf(q, CELLS, zoom)
    const cx = Math.round(x * a.w)
    const cy = Math.round(y * a.h)
    for (let dy = cy - 1; dy <= cy + 1; dy++) {
      for (let dx = cx - 2; dx <= cx + 2; dx++) {
        if (covers(a, b, dx, dy)) result = Math.max(result, correlation(a, b, dx, dy))
      }
    }
  }
  return result
}

// ---- picking
// How many pictures are asked about at a time: mostly the first will do, and the second saves a
// round when it doesn't.
const AHEAD = 2

// The first of `pictures` that isn't the same artwork as one of `taken`. One it isn't known of is
// passed over, and the next few of those go into `compare` for the stage to find out.
export function firstOther(pictures: readonly string[], taken: readonly string[], same: Same, compare: [string, string][]): string | undefined {
  let wanted = 0
  for (const one of pictures) {
    const known = taken.map((other) => same(other, one))
    if (known.includes(true)) continue
    if (!known.includes(undefined)) return one
    if (wanted++ < AHEAD) compare.push(...taken.filter((_, i) => known[i] === undefined).map((other): [string, string] => [other, one]))
  }
  return undefined
}

// ---- finding out
// Seconds without another small picture before the missing ones are done without.
const PATIENCE = 1.5
// Milliseconds of comparing before the page gets its turn: a pair takes about one.
const TURN = 8

// For as long as the app is open.
const answers = new Map<string, boolean>()
const pairOf = (a: string, b: string) => (a < b ? `${a} ${b}` : `${b} ${a}`)

// Compares what an edition wants compared while a year is prepared. The pictures it has read go with
// it; the answers stay.
export class Comparison {
  private landscapes: ReadonlySet<string>
  private drawings = new Map<string, Promise<Drawing | null>>()
  private tried = new Set<string>()
  private lastCame = 0

  constructor(story: WrappedStoryDto) {
    this.landscapes = new Set(story.anime.flatMap((one) => one.landscapes.map((landscape) => landscape.url)))
  }

  // A pair that couldn't be compared counts as the same: one picture less is better than one twice.
  same: Same = (a, b) => a === b || (answers.get(pairOf(a, b)) ?? (this.tried.has(pairOf(a, b)) || undefined))

  // Finds out what isn't known of these pairs. Null when there is nothing to do.
  compare(pairs: readonly [string, string][]): Promise<void> | null {
    const open = pairs.filter(([a, b]) => {
      if (this.same(a, b) !== undefined) return false
      this.tried.add(pairOf(a, b))
      return true
    })
    if (open.length === 0) return null
    this.lastCame = performance.now()
    const stalled = this.stalled()
    const both = open.map(async ([a, b]) => {
      const [one, other] = await Promise.all([this.drawing(a, stalled), this.drawing(b, stalled)])
      if (!one || !other) return
      await pageHasItsTurn()
      answers.set(pairOf(a, b), sameness(one, other) >= LIMIT)
    })
    return Promise.all(both).then(() => {})
  }

  private drawing(url: string, stalled: Promise<null>): Promise<Drawing | null> {
    const known = this.drawings.get(url)
    if (known) return known
    const came = readFrom(smallOf(url, this.landscapes.has(url))).then((drawing) => {
      this.lastCame = performance.now()
      return drawing
    })
    const drawing = Promise.race([came, stalled])
    this.drawings.set(url, drawing)
    return drawing
  }

  private async stalled(): Promise<null> {
    for (;;) {
      const left = this.lastCame + PATIENCE * 1000 - performance.now()
      if (left <= 0) return null
      await pause(left)
    }
  }
}

// The sizes it was measured with. No page draws them, and that matters: Chrome refuses to read a
// picture that it has in its cache from an ordinary request.
function smallOf(url: string, landscape: boolean): string {
  return tmdbRendition(url, landscape ? 'w300' : 'w154').replace(/^(https:\/\/cdn\.myanimelist\.net\/.*\d)l?\.\w+$/, '$1.jpg')
}

function readFrom(url: string): Promise<Drawing | null> {
  return new Promise((done) => {
    const image = new Image()
    image.crossOrigin = 'anonymous'
    image.onload = () => done(read(image))
    image.onerror = () => done(null)
    image.src = url
  })
}

const pause = (ms: number) => new Promise<void>((done) => setTimeout(done, ms))

let busySince = 0
let turn: Promise<void> | null = null

// Comes back at once, or, when comparing has kept the page for a while, after the page had its turn.
// A page nobody sees needs none, and its timers would be slow.
async function pageHasItsTurn(): Promise<void> {
  while (performance.now() - busySince > TURN && !document.hidden) {
    turn ??= pause(0).then(() => {
      busySince = performance.now()
      turn = null
    })
    await turn
  }
}
