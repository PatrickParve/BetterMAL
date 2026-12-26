import type { CameraPath, Point } from '../engine/camera.ts'
import { P } from '../engine/curves.ts'

// Where and when every piece of a scene stands (redesign-wrapped-engine design.md D1), from the
// helpers of the design's own script (`reference/build_wrapped.py` 186-364, its names in
// brackets). A scene is laid out by where its pieces are seen once its camera has come to rest,
// in the frame's px, and by how deep each stands; this turns that into the custom properties
// `stage/stage.css` moves them by. All of it is pure.
//
// Times are seconds after the scene was entered. Depth is negative away from the viewer, and the
// camera flies towards it.

// When the camera is where. It slows to a stop at the first key, at the last, and where `stop` says.
export interface Key {
  t: number
  at: Point
  stop?: boolean
}

// What a piece is moved by, as its element's style.
export type Place = { [property: `--${string}`]: string } & {
  width?: string
  height?: string
  fontSize?: string
  lineHeight?: number
}

// Where a piece is seen at rest, with its width on the screen, or where it stands in the scene's
// own space, with its width there.
export type At = { sx: number; sy: number; z: number; sw: number } | { x: number; y: number; z: number; w: number }
// `leading` is the height of a line for its size, where it isn't the typeface's own.
export type TextAt = (
  | { sx: number; sy: number; z: number; size: number; sw?: number }
  | { x: number; y: number; z: number; size: number; w?: number }
) & { leading?: number }

export interface When {
  // When it sets off, from how much deeper.
  t: number
  dz?: number
  // How opaque it becomes, when not wholly.
  o?: number
  // When it is gone again, because the camera passes it (`.fo`) or its words have been read (`.sxx`).
  gone?: number
  // Where it comes from, beside and above its place.
  off?: [x: number, y: number]
  // The second place it glides to, in the scene's own space, and when (`.mv`): never before it has
  // arrived at the first.
  to?: { x: number; y: number; z: number; t: number }
}

export interface Anchor {
  ax?: string
  ay?: string
}

// A card's height for its width, and a small picture's.
const CARD = 1.4113
const POSTER = 1.42
// How long a piece takes to arrive: the stylesheet's `--tm`.
const ARRIVAL = 1.6

const set = (size?: number, leading?: number): Place => ({
  ...(size === undefined ? {} : { fontSize: px(size) }),
  ...(leading === undefined ? {} : { lineHeight: leading }),
})
const cut = (v: number, digits = 2) => String(Number(v.toFixed(digits)))
const px = (v: number) => `${cut(v)}px`
const s = (v: number) => `${cut(v, 3)}s`

export class View {
  // Where the camera comes to rest.
  readonly final: Point
  private keys: readonly Key[]
  private on: number

  // `on` is when the scene sets off, as its `switchOn` says.
  constructor(keys: readonly Key[], on = 0.55) {
    this.keys = keys
    this.on = on
    this.final = keys[keys.length - 1].at
  }

  // The camera's way for the engine, in the world where the scene stands at `origin`.
  path(origin: Point): CameraPath {
    const way = this.sample(12)
    return {
      t: way.map((q) => Number(q.t.toFixed(3))),
      p: way.flatMap((q) => q.at.map((v, axis) => Number((v + origin[axis]).toFixed(1)))),
    }
  }

  // Where the camera is at `t` [cam_at], and when it first is as deep as `z` [time_cam_z].
  cameraAt(t: number): Point {
    const way = this.sample(60)
    return (way.find((q) => q.t >= t) ?? way[way.length - 1]).at
  }

  whenAt(z: number): number {
    const way = this.sample(60)
    return (way.find((q) => q.at[2] <= z) ?? way[way.length - 1]).t
  }

  // How long after the scene sets off [wd].
  delay(t: number): number {
    return Math.max(0, t - this.on)
  }

  // A spot on the screen at a depth, as a place in the scene [scr], and back [to_screen]. `scale`
  // is how large something is seen there. With `from`, as the camera sees it from another stop.
  spot(sx: number, sy: number, z: number, from: Point = this.final): { x: number; y: number; scale: number } {
    const scale = P / (P - (z - from[2]))
    return { x: from[0] + (sx - 960) / scale, y: from[1] + (sy - 540) / scale, scale }
  }

  seen(x: number, y: number, z: number, from: Point = this.final): { sx: number; sy: number; scale: number } {
    const scale = P / (P - (z - from[2]))
    return { sx: 960 + (x - from[0]) * scale, sy: 540 + (y - from[1]) * scale, scale }
  }

  // ---- among the pictures, in the camera's world
  // A card [cel, cel_l].
  card(at: At, when: When): Place {
    const { x, y, z, w } = this.stand(at)
    return this.world(x, y, z, { dz: 900, ...when }, w, w * CARD)
  }

  // A month's card [mh]. Pointed at, it comes `lift` forward and grows, from the height that keeps
  // it and the title beneath it on the screen. That is `wide` on one line, and stands aside where the
  // screen ends.
  monthCard(at: At, lift: number, when: When, wide = 0): Place {
    const { x, y, z, w } = this.stand(at)
    const h = w * POSTER
    const grown = 2.3
    const top = this.seen(x, y - h / 2, z + lift)
    const high = h * top.scale
    const want = Math.min(Math.max(top.sy - ((grown - 1) * high) / 2, 236), 1080 - 190 - grown * high)
    const oy = Math.max(0, Math.min(1, (top.sy - want) / ((grown - 1) * high)))
    // The title has 7 px of its own on both sides, and 1.8 times the card's width at most.
    const half = (Math.min(wide + 14, 1.8 * w) / 2) * grown * top.scale
    const aside = Math.max(12 + half, Math.min(1908 - half, top.sx)) - top.sx
    return { ...this.world(x, y, z, { dz: 600, ...when }, w, h), '--lz': px(lift), '--oy': `${cut(100 * oy)}%`, '--aside': px(aside / (grown * top.scale)) }
  }

  // A wall's card [wv].
  wallCard(at: At, when: When): Place {
    const { x, y, z, w } = this.stand(at)
    return this.world(x, y, z, { dz: 1600, ...when }, w, w * POSTER)
  }

  // A small picture of a whole set [atl].
  small(at: At, when: When): Place {
    const { x, y, z, w } = this.stand(at)
    return this.world(x, y, z, { dz: 900, ...when }, w, w * POSTER)
  }

  // A landscape or a video, 16:9 [plate, plate_s].
  landscape(at: At, when: When): Place {
    const { x, y, z, w } = this.stand(at)
    return this.world(x, y, z, { dz: 900, ...when }, w, (w * 9) / 16)
  }

  // The dark in the lower left corner of the landscape `at` (design.md D15), for words there that
  // reach as far `right` and as high as `top` on the screen, seen from the stop `from`. It is as
  // dark all behind them, wherever the view drifts, and fades beyond them: to the right over 55 %
  // of their width, upward over 80 % of their height, both counted from the picture's corner. The
  // picture's own edges end it.
  shade(at: At, words: { right: number; top: number }, when: When, from: Point = this.final): Place {
    const { x, y, z, w } = this.stand(at)
    const corner = this.seen(x - w / 2, y + (w * 9) / 32, z, from)
    const wide = words.right - corner.sx
    const high = corner.sy - words.top
    return {
      '--sw': px((wide + 15) / corner.scale),
      '--so': px((1.55 * wide + 15) / corner.scale),
      '--sh': px((high + 10) / corner.scale),
      '--su': px((1.8 * high + 10) / corner.scale),
      ...this.timed(when),
    }
  }

  // Words that stand among the pictures [wtext, wtext_s].
  worldWords(at: TextAt, when: When, { ax = '-50%', ay = '-50%' }: Anchor = {}): Place {
    const { x, y, z, size, w } = this.standText(at)
    return { ...this.world(x, y, z, { dz: 300, ...when }, w), '--ax': ax, '--ay': ay, ...set(size, at.leading) }
  }

  // A line among them, down from where it says, as wide and high on the screen.
  worldLine(at: { sx: number; sy: number; z: number; sw: number; sh: number }, when: When): Place {
    const { x, y, scale } = this.spot(at.sx, at.sy, at.z)
    return { ...this.world(x, y, at.z, { dz: 300, ...when }, at.sw / scale, at.sh / scale), '--ay': '0' }
  }

  // A soft dark pool behind them [wpool].
  worldPool(at: { x: number; y: number; z: number; w: number; h: number }, when: When): Place {
    return this.world(at.x, at.y, at.z, { dz: 200, o: 0.8, ...when }, at.w, at.h)
  }

  // ---- fixed to the screen, in front of the world
  // Words [T]. `z` sets them back in their own small depth; where they are seen stays the same.
  words(
    at: { sx: number; sy: number; z?: number; size?: number; leading?: number; w?: number; h?: number },
    when: When,
    { ax = '0', ay = '0' }: Anchor = {},
  ): Place {
    const z = at.z ?? 0
    const scale = P / (P - z)
    return {
      ...this.piece((at.sx - 960) / scale, (at.sy - 540) / scale, z, { dz: 240, ...when }, at.w, at.h),
      '--ax': ax,
      '--ay': ay,
      ...set(at.size, at.leading),
    }
  }

  // A pool behind them [Tpool], as large on the screen as it says.
  pool(at: { sx: number; sy: number; w: number; h: number; z?: number }, when: When): Place {
    const z = at.z ?? -20
    const k = (P - z) / P
    return this.words({ ...at, z, w: at.w * k, h: at.h * k }, { dz: 60, o: 0.85, ...when }, { ax: '-50%', ay: '-50%' })
  }

  // A card fixed to the screen, by its upper left corner [Tcel].
  heldCard(at: { sx: number; sy: number; w: number }, when: When): Place {
    return this.words({ ...at, h: at.w * CARD }, { dz: 200, ...when })
  }

  // The dark under the bottom line (design.md D15), while a landscape lies there.
  foot(when: When): Place {
    return this.timed(when)
  }

  private stand(at: At): { x: number; y: number; z: number; w: number } {
    if (!('sx' in at)) return at
    const { x, y, scale } = this.spot(at.sx, at.sy, at.z)
    return { x, y, z: at.z, w: at.sw / scale }
  }

  private standText(at: TextAt): { x: number; y: number; z: number; size: number; w?: number } {
    if (!('sx' in at)) return at
    const { x, y, scale } = this.spot(at.sx, at.sy, at.z)
    return { x, y, z: at.z, size: at.size / scale, w: at.sw === undefined ? undefined : at.sw / scale }
  }

  private world(x: number, y: number, z: number, when: When, w?: number, h?: number): Place {
    const place = this.piece(x, y, z, when, w, h)
    if (when.off) Object.assign(place, { '--sx': px(when.off[0]), '--sy': px(when.off[1]) })
    if (when.to) {
      const { to } = when
      Object.assign(place, { '--mx': px(to.x), '--my': px(to.y), '--mz': px(to.z), '--mt': s(this.delay(Math.max(to.t, when.t + ARRIVAL))) })
    }
    return place
  }

  private piece(x: number, y: number, z: number, when: When, w?: number, h?: number): Place {
    return {
      '--x': px(x),
      '--y': px(y),
      '--z': px(z),
      '--dz': px(when.dz ?? 0),
      ...this.timed(when),
      ...(w === undefined ? {} : { width: px(w) }),
      ...(h === undefined ? {} : { height: px(h) }),
    }
  }

  private timed(when: When): Place {
    return {
      '--d': s(this.delay(when.t)),
      ...(when.o === undefined ? {} : { '--o': cut(when.o) }),
      // One of the two counts, by the piece's class.
      ...(when.gone === undefined ? {} : { '--fo': s(this.delay(when.gone)), '--x2': s(this.delay(when.gone)) }),
    }
  }

  // The camera's way through its keys, `hz` times a second [sample_path]: a curve that passes
  // through each at the speed its neighbours give it.
  private sample(hz: number): { t: number; at: Point }[] {
    const K = this.keys
    const n = K.length
    if (n === 1) return [{ t: K[0].t, at: K[0].at }]
    const speed = K.map((key, i): Point => {
      if (i === 0 || i === n - 1 || key.stop) return [0, 0, 0]
      const time = K[i + 1].t - K[i - 1].t
      return axes((a) => (K[i + 1].at[a] - K[i - 1].at[a]) / time)
    })
    const times: number[] = []
    for (let tt = K[0].t; tt < K[n - 1].t - 1e-6; tt += 1 / hz) times.push(tt)
    times.push(K[n - 1].t)
    let k = 0
    return times.map((t) => {
      while (k < n - 2 && t > K[k + 1].t) k++
      const h = K[k + 1].t - K[k].t
      const u = (t - K[k].t) / h
      const u2 = u * u
      const u3 = u2 * u
      const at = axes(
        (a) =>
          (2 * u3 - 3 * u2 + 1) * K[k].at[a] +
          (u3 - 2 * u2 + u) * h * speed[k][a] +
          (3 * u2 - 2 * u3) * K[k + 1].at[a] +
          (u3 - u2) * h * speed[k + 1][a],
      )
      return { t, at }
    })
  }
}

function axes(of: (axis: 0 | 1 | 2) => number): Point {
  return [of(0), of(1), of(2)]
}
