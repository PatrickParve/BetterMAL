import type { Point } from './camera.ts'
import { P, cl, sm } from './curves.ts'
import { seeded } from './seeded.ts'
import type { Calendar, Comet, Nebula, Space, Thread } from './space.ts'

// The sky (design.md D5, ported from the design's engine): one canvas behind everything, drawn
// anew each frame. A far field that hardly moves, the Milky Way, the nebulae, stars in depth that
// streak when the camera is fast, and on them what some scenes tell in light: the top series'
// threads, the watching days' calendar, the streak's comet.
//
// It counts in the frame's px, as the design does: the frame is 1920 × 1080, its middle at
// 960, 540, and a window of another shape shows more of the sky around it.

// Where each scene stands in time, on the clock of `now()`; 0 for never.
export interface Times {
  // Entered, set off, left, completed by a press, and how far into the scene that press came.
  t0: number[]
  tOn: number[]
  tOut: number[]
  ffAt: number[]
  ffTau: number[]
  outDur: number[]
}

// What the sky follows of the show.
export interface Showing extends Times {
  cur: number
  keep: Record<number, number>
  rm: boolean
}

export type TextureUrls = Record<Nebula[0] | 'mw', string>

type Projected = [x: number, y: number, scale: number, depth: number]

// How long the clouds behind one scene take to give way to those behind another, in seconds.
const TURN = 1.2
const STARS = 2400
const R = 12000
// The most a window may be wider or taller than 16:9 and still have stars of its own out there.
const WIDEST = 4
const COL = ['#E9EEFF', '#FFE2C2', '#BCCBFF']

export class Sky {
  // The camera's place that stands for the middle of the stars. The sky is there before a story
  // is, so what its first scene looks at may not make every star jump.
  base: Point = [0, 0, 0]
  // How much of the sky the window shows beside and above the frame, in the frame's px.
  ex = 0
  ey = 0
  private ctx: CanvasRenderingContext2D
  private cv: HTMLCanvasElement
  // Canvas px for one px of the frame.
  private k = 1
  private imgs: Partial<Record<keyof TextureUrls, HTMLImageElement>> = {}
  private seen: Partial<Record<keyof TextureUrls, number>> = {}
  private space: Space = { scenes: [], nebulae: [], threads: {}, calendar: {}, comet: {} }
  private skyA = 1
  // From where the clouds are seen, beside the camera's own place, and how much each view of them shows:
  // 1 in all. The last is the scene's that plays.
  private views: { by: Point; share: number }[] = [{ by: [0, 0, 0], share: 1 }]
  private n = STARS
  private spread: 'wide' | 'tall' | null = null
  private SX = new Float32Array(STARS * WIDEST)
  private SY = new Float32Array(STARS * WIDEST)
  private SZ = new Float32Array(STARS * WIDEST)
  private SM = new Float32Array(STARS * WIDEST)
  private SK = new Uint8Array(STARS * WIDEST)
  private PX = new Float32Array(STARS * WIDEST)
  private PY = new Float32Array(STARS * WIDEST)
  private PV = new Uint8Array(STARS * WIDEST)
  private SPR = COL.map(sprite)
  private SPV = sprite('#FF6A48')
  private far = document.createElement('canvas')
  private panel = darkField()

  constructor(cv: HTMLCanvasElement, textures: TextureUrls) {
    this.cv = cv
    this.ctx = cv.getContext('2d')!
    const rnd = seeded(20261219)
    for (let i = 0; i < STARS; i++) this.star(i, rnd, (rnd() * 2 - 1) * 7200, (rnd() * 2 - 1) * 4200)
    this.far.width = 2040
    this.far.height = 1200
    const fg = this.far.getContext('2d')!
    for (let i = 0; i < 1900; i++) {
      const x = rnd() * 2040
      const y = rnd() * 1200
      const a = 0.1 + rnd() * rnd() * 0.62
      const r = rnd() < 0.93 ? 1 : 1.7
      fg.globalAlpha = a
      fg.fillStyle = COL[rnd() < 0.8 ? 0 : 2]
      fg.fillRect(x, y, r, r)
    }
    for (const [key, url] of Object.entries(textures) as [keyof TextureUrls, string][]) {
      const img = new Image()
      img.src = url
      // Decoded before it is first drawn, so drawing it never holds up a frame. Without it the
      // sky goes on as it is.
      img.decode().then(
        () => {
          this.imgs[key] = img
        },
        () => {},
      )
    }
  }

  setSpace(space: Space): void {
    this.space = space
  }

  // The canvas has the window's shape and its px, no more than two for one of CSS and no more than
  // a 4K screen has in all.
  resize(width: number, height: number, scale: number): void {
    const most = Math.sqrt((3840 * 2160) / (width * height))
    const dense = Math.min(2, Math.max(1, window.devicePixelRatio || 1), most)
    this.cv.width = Math.round(width * dense)
    this.cv.height = Math.round(height * dense)
    this.k = scale * dense
    this.ex = (width / scale - 1920) / 2
    this.ey = (height / scale - 1080) / 2
    this.populate(1 + this.ex / 960, 1 + this.ey / 540)
  }

  // Stars for what lies beyond 16:9, as many to a screenful as in the middle. They are ordered
  // from the middle out, so a window that grows only ever adds some at its edges.
  private populate(wide: number, tall: number): void {
    const more = Math.floor(STARS * (Math.min(WIDEST, Math.max(1, wide, tall)) - 1))
    const spread = wide > tall ? 'wide' : 'tall'
    if (more > 0 && spread !== this.spread) {
      this.spread = spread
      const rnd = seeded(20261220)
      for (let j = 0; j < STARS * (WIDEST - 1); j++) {
        const out = (rnd() < 0.5 ? -1 : 1) * (1 + (j + rnd()) / STARS)
        const across = rnd() * 2 - 1
        this.star(STARS + j, rnd, (spread === 'wide' ? out : across) * 7200, (spread === 'wide' ? across : out) * 4200)
        this.PV[STARS + j] = 0
      }
    }
    this.n = STARS + more
  }

  private star(i: number, rnd: () => number, x: number, y: number): void {
    this.SX[i] = x
    this.SY[i] = y
    this.SZ[i] = rnd() * R
    const m = rnd()
    this.SM[i] = 0.16 + 0.84 * m * m * m
    const c = rnd()
    this.SK[i] = c < 0.7 ? 0 : c < 0.86 ? 1 : 2
  }

  // A texture and how far it has come up: it may arrive after the sky is there.
  private texture(key: keyof TextureUrls, t: number): [img: HTMLImageElement, alpha: number] | null {
    const img = this.imgs[key]
    if (!img) return null
    const since = (this.seen[key] ??= t)
    return [img, cl((t - since) / 0.8)]
  }

  // A scene can stand elsewhere among the clouds than the one before it. From when the camera sets off
  // for it, one view of them gives way to the other, and with reduced motion at once.
  private turn(t: number, dt: number, { cur, tOn, rm }: Showing): void {
    const last = this.views[this.views.length - 1]
    const by = cur >= 0 && t >= tOn[cur] ? (this.space.scenes[cur].skyShift ?? [0, 0, 0]) : last.by
    const at = this.views.findIndex((view) => view.by.every((v, i) => Math.abs(v - by[i]) < 1))
    if (at === 0 && this.views.length === 1) return
    const [now] = at < 0 ? [{ by, share: 0 }] : this.views.splice(at, 1)
    for (const view of this.views) view.share -= rm ? 1 : dt / TURN
    this.views = this.views.filter(({ share }) => share > 0)
    now.share = 1 - this.views.reduce((sum, { share }) => sum + share, 0)
    this.views.push(now)
  }

  private proj(x: number, y: number, z: number, cam: Point): Projected | null {
    const d = cam[2] - z
    if (d < -1100) return null
    const s = P / (P + d)
    return [960 + (x - cam[0]) * s, 540 + (y - cam[1]) * s, s, d]
  }

  draw(t: number, dt: number, cam: Point, show: Showing): void {
    const g = this.ctx
    const { ex, ey } = this
    const { scenes: SC, nebulae: NEB, threads: THR, calendar: CAL, comet: STK } = this.space
    g.setTransform(this.k, 0, 0, this.k, ex * this.k, ey * this.k)
    g.globalCompositeOperation = 'source-over'
    g.globalAlpha = 1
    g.fillStyle = '#05060C'
    g.fillRect(-ex, -ey, 1920 + 2 * ex, 1080 + 2 * ey)
    g.globalCompositeOperation = 'lighter'
    const cur = show.cur
    const skyT = cur >= 0 ? SC[cur].sky || 1 : 1
    // With reduced motion it is as bright as its scene says at once.
    this.skyA = show.rm ? skyT : this.skyA + (skyT - this.skyA) * Math.min(1, dt * 1.8)
    const K = this.skyA
    const from: Point = [cam[0] - this.base[0], cam[1] - this.base[1], cam[2] - this.base[2]]
    this.turn(t, dt, show)
    const [farX, farY] = [0, 1].map((i) => this.views.reduce((sum, { by, share }) => sum + share * by[i], from[i]))
    // The far field and the Milky Way are drawn as much larger as the window is wider or taller.
    const cover = 1 + Math.max(ex / 960, ey / 540)
    g.globalAlpha = K
    g.drawImage(
      this.far,
      960 - (1020 + ((farX * 0.003) % 40)) * cover,
      540 - (600 + ((farY * 0.003) % 40)) * cover,
      2040 * cover,
      1200 * cover,
    )
    const mw = this.texture('mw', t)
    if (mw) {
      g.save()
      g.globalAlpha = 0.5 * K * mw[1]
      g.translate(960 - farX * 0.012, 540 - farY * 0.012)
      g.rotate(-0.38 + (show.rm ? 0 : t * 0.0008))
      g.drawImage(mw[0], -1750 * cover, -985 * cover, 3500 * cover, 1970 * cover)
      g.restore()
    }
    for (const { by, share } of this.views) {
      for (const n of NEB) {
        const img = this.texture(n[0], t)
        if (!img) continue
        const d = cam[2] + by[2] - n[3]
        if (d < 500 || d > 42000) continue
        const s = P / (P + d)
        const w = n[4] * s
        const h = n[5] * s
        const x = 960 + (n[1] - cam[0] - by[0]) * s - w / 2
        const y = 540 + (n[2] - cam[1] - by[1]) * s - h / 2
        if (x > 1920 + ex || y > 1080 + ey || x + w < -ex || y + h < -ey) continue
        const a = K * share * n[6] * sm(500, 3600, d) * (1 - sm(30000, 42000, d)) * img[1]
        if (a <= 0.003) continue
        g.globalAlpha = a
        g.drawImage(img[0], x, y, w, h)
      }
    }
    this.drawStars(g, t, from, K, show.rm)
    for (let k2 = 0; k2 < SC.length; k2++) {
      if (!(Math.abs(k2 - cur) <= 1 || show.keep[k2]) || !show.t0[k2]) continue
      const key = SC[k2].key
      if (!THR[key] && !CAL[key] && !STK[key]) continue
      const aIn = show.rm && show.ffAt[k2] ? 1 : cl((t - show.tOn[k2]) / 0.5)
      const od = show.outDur[k2] || 0.6
      const aOut = show.tOut[k2] ? 1 - cl((t - show.tOut[k2]) / od) : 1
      const aOut2 = show.tOut[k2] ? 1 - cl((t - show.tOut[k2]) / (od * 1.6)) : 1
      if (aIn * aOut2 <= 0) continue
      let tau = t - show.t0[k2]
      if (show.ffAt[k2]) {
        const end = SC[k2].ready + 2
        const f0 = show.ffTau[k2]
        if (show.rm) tau = end
        else {
          const u = cl((t - show.ffAt[k2]) / 0.4)
          const e = 1 - Math.pow(1 - u, 3)
          tau = f0 + Math.max(0, end - f0) * e + Math.max(0, t - show.ffAt[k2] - 0.4)
        }
      }
      if (THR[key]) this.drawThreads(g, cam, THR[key], tau, aIn * aOut)
      if (CAL[key]) this.drawCal(g, cam, CAL[key], tau, aIn * aOut, aIn * aOut2)
      if (STK[key]) this.drawStreak(g, cam, STK[key], tau, aIn * aOut)
    }
  }

  private drawStars(g: CanvasRenderingContext2D, t: number, cam: Point, K: number, rm: boolean): void {
    const { SX, SY, SZ, SM, SK, PX, PY, PV, ex, ey } = this
    const zc = cam[2] - (rm ? 0 : t * 24)
    const fast: number[] = []
    for (let i = 0; i < this.n; i++) {
      let d = (zc - SZ[i]) % R
      if (d < 0) d += R
      d -= 300
      if (d < 40) {
        PV[i] = 0
        continue
      }
      const s = P / (P + d)
      const x = 960 + (SX[i] - cam[0]) * s
      const y = 540 + (SY[i] - cam[1]) * s
      if (x < -30 - ex || x > 1950 + ex || y < -30 - ey || y > 1110 + ey) {
        PV[i] = 0
        continue
      }
      const a = K * SM[i] * Math.min(1, (d - 40) / 600) * Math.min(1, (R - 300 - d) / 2000)
      const r = (0.55 + SM[i] * 1.5) * (0.55 + 0.95 * s)
      if (PV[i] && !rm) {
        const px = PX[i]
        const py = PY[i]
        const ddx = x - px
        const ddy = y - py
        const l2 = ddx * ddx + ddy * ddy
        if (l2 > 6 && l2 < 40000) fast.push(px, py, x, y, a)
      }
      g.globalAlpha = a
      if (r > 1.5) {
        const q = r * 3
        g.drawImage(this.SPR[SK[i]], x - q, y - q, q * 2, q * 2)
      } else {
        g.fillStyle = COL[SK[i]]
        g.fillRect(x - r / 2, y - r / 2, r, r)
      }
      PX[i] = x
      PY[i] = y
      PV[i] = 1
    }
    if (fast.length) {
      g.lineCap = 'round'
      g.strokeStyle = '#E9EEFF'
      for (let b = 0; b < 3; b++) {
        g.globalAlpha = [0.18, 0.36, 0.6][b]
        g.lineWidth = [0.9, 1.3, 1.8][b]
        g.beginPath()
        for (let j = 0; j < fast.length; j += 5) {
          const a = fast[j + 4]
          const bin = a < 0.3 ? 0 : a < 0.6 ? 1 : 2
          if (bin !== b) continue
          g.moveTo(fast[j], fast[j + 1])
          g.lineTo(fast[j + 2], fast[j + 3])
        }
        g.stroke()
      }
    }
  }

  private drawThreads(g: CanvasRenderingContext2D, cam: Point, list: Thread[], tau: number, A: number): void {
    g.lineWidth = 1.2
    g.lineCap = 'round'
    g.strokeStyle = '#8EA2D4'
    for (let j = 0; j < list.length; j++) {
      const q = list[j]
      const p = cl((tau - q[6]) / 0.9)
      if (p <= 0) continue
      const a = this.proj(q[0], q[1], q[2], cam)
      const b = this.proj(q[3], q[4], q[5], cam)
      if (!a || !b || a[3] < -900 || b[3] < -900) continue
      const mx = (a[0] + b[0]) / 2
      const my = (a[1] + b[1]) / 2
      const ddx = b[0] - a[0]
      const ddy = b[1] - a[1]
      const bend = (j % 2 ? 1 : -1) * 0.17
      const cx = mx - ddy * bend
      const cy = my + ddx * bend
      const e = 1 - Math.pow(1 - p, 3)
      const q1x = a[0] + (cx - a[0]) * e
      const q1y = a[1] + (cy - a[1]) * e
      const r1x = cx + (b[0] - cx) * e
      const r1y = cy + (b[1] - cy) * e
      const px = q1x + (r1x - q1x) * e
      const py = q1y + (r1y - q1y) * e
      g.globalAlpha = 0.55 * A
      g.beginPath()
      g.moveTo(a[0], a[1])
      g.quadraticCurveTo(q1x, q1y, px, py)
      g.stroke()
      if (p < 1) {
        g.globalAlpha = A
        g.drawImage(this.SPR[2], px - 10, py - 10, 20, 20)
      }
    }
  }

  // The streak: a comet that travels day by day toward you, one bead for each, sized by its episodes.
  private drawStreak(g: CanvasRenderingContext2D, cam: Point, S: Comet, tau: number, A: number): void {
    const pts = S.pts
    const n = pts.length
    if (tau < S.t0) return
    const at = pts.map((one) => {
      const pr = this.proj(one[0], one[1], one[2], cam)
      return pr && pr[3] > -900 ? pr : null
    })
    // A single day has nowhere to travel.
    const span = (S.t1 - S.t0) / Math.max(1, n - 1)
    const h = Math.min(n - 1, (tau - S.t0) / span)
    const done = h >= n - 1
    g.lineCap = 'round'
    g.strokeStyle = '#DCE4FF'
    let prev = crp(at, 0)
    // Its light in pieces, twelve to a day. Beyond 40 days they get longer instead of more, or a streak of
    // a whole year would hold up every frame.
    const step = Math.max(0.08, n / 500)
    for (let u = step; u < h + step; u += step) {
      const q = crp(at, Math.min(u, h))
      const w = Math.exp(-(h - Math.min(u, h)) / 1.4)
      if (q && prev) {
        g.globalAlpha = A * (0.24 + 0.6 * w)
        g.lineWidth = (0.9 + 3.4 * w) * q[2]
        g.beginPath()
        g.moveTo(prev[0], prev[1])
        g.lineTo(q[0], q[1])
        g.stroke()
      }
      prev = q
    }
    for (let i = 0; i < n && i <= h + 1e-6; i++) {
      const q = at[i]
      if (!q) continue
      const hot = pts[i][4] === 1
      const since = tau - (S.t0 + i * span)
      const r = (2.4 + 4.8 * Math.sqrt(pts[i][3])) * q[2] * (1 + 0.9 * Math.exp(-Math.max(0, since) * 5))
      const RR = r * (hot ? 3.4 : 2.2)
      g.globalAlpha = A * (hot ? 0.95 : 0.85)
      g.drawImage(hot ? this.SPV : this.SPR[0], q[0] - RR, q[1] - RR, RR * 2, RR * 2)
      g.globalAlpha = A
      g.fillStyle = hot ? '#FF9A7E' : '#F6F7FF'
      g.beginPath()
      g.arc(q[0], q[1], Math.max(1.2, r * 0.42), 0, 6.2832)
      g.fill()
    }
    const hd = crp(at, Math.min(h, n - 1 - 1e-6))
    if (hd) {
      const RH = (done ? 16 + 2 * Math.sin(tau * 2.2) : 28) * hd[2]
      g.globalAlpha = A * (done ? 0.6 : 1)
      g.drawImage(this.SPR[0], hd[0] - RH, hd[1] - RH, RH * 2, RH * 2)
    }
  }

  private drawCal(g: CanvasRenderingContext2D, cam: Point, C: Calendar, tau: number, A: number, A2: number): void {
    const pts = C.pts
    if (!pts.length) return
    const b = [1e9, 1e9, -1e9, -1e9]
    for (const q of pts) {
      b[0] = Math.min(b[0], q[0])
      b[1] = Math.min(b[1], q[1])
      b[2] = Math.max(b[2], q[0])
      b[3] = Math.max(b[3], q[1])
    }
    // A dark field under the calendar, so its lights never compete with the stars.
    const c0 = this.proj(b[0], b[1], pts[0][2], cam)
    const c1 = this.proj(b[2], b[3], pts[0][2], cam)
    if (c0 && c1 && c0[3] > -900) {
      const pad = 150 * c0[2]
      const w = c1[0] - c0[0] + 2 * pad
      const h = c1[1] - c0[1] + 2 * pad
      g.save()
      g.globalCompositeOperation = 'source-over'
      g.globalAlpha = 0.8 * A * sm(0, 1.2, tau)
      g.drawImage(this.panel, c0[0] - pad - w / 6, c0[1] - pad - (h * 3) / 8, (w * 4) / 3, (h * 7) / 4)
      g.restore()
    }
    for (const q of pts) {
      const pr = this.proj(q[0], q[1], q[2], cam)
      if (!pr || pr[3] < -900) continue
      const ap = sm(q[4], q[4] + 0.3, tau)
      if (ap <= 0) continue
      const s = pr[2]
      if (q[3] <= 0) {
        g.globalAlpha = 0.5 * A * ap
        g.strokeStyle = '#8EA2D4'
        g.lineWidth = Math.max(1, 1.1 * s)
        g.beginPath()
        g.arc(pr[0], pr[1], Math.max(1.6, 4.2 * s), 0, 6.2832)
        g.stroke()
        continue
      }
      let r = (3.4 + 5 * Math.sqrt(q[3])) * s
      let spr = this.SPR[0]
      let core = '#F6F7FF'
      let a = A
      if (q[5] >= 1) {
        const h = sm(C.sun, C.sun + 0.6, tau)
        r *= 1 + 0.25 * h
        if (h > 0.5) {
          spr = this.SPR[1]
          core = '#FFE9D2'
        }
      }
      if (q[5] === 2) {
        a = A2
        const h = sm(C.bus, C.bus + 0.6, tau)
        if (h > 0) {
          g.globalAlpha = a * h * 0.9
          const RR = r * (4 + 0.5 * Math.sin(tau * 2.4))
          g.drawImage(this.SPV, pr[0] - RR, pr[1] - RR, RR * 2, RR * 2)
        }
      }
      g.globalAlpha = 0.9 * a * ap
      const RR = r * 1.85
      g.drawImage(spr, pr[0] - RR, pr[1] - RR, RR * 2, RR * 2)
      g.globalAlpha = a * ap
      g.fillStyle = core
      g.beginPath()
      g.arc(pr[0], pr[1], Math.max(1.2, r * 0.42), 0, 6.2832)
      g.fill()
    }
  }
}

function rgba(hex: string, a: number): string {
  const v = parseInt(hex.slice(1), 16)
  return `rgba(${v >> 16},${(v >> 8) & 255},${v & 255},${a})`
}

function sprite(col: string): HTMLCanvasElement {
  const c = document.createElement('canvas')
  c.width = 64
  c.height = 64
  const g = c.getContext('2d')!
  const gr = g.createRadialGradient(32, 32, 0, 32, 32, 32)
  gr.addColorStop(0, rgba(col, 1))
  gr.addColorStop(0.16, rgba(col, 0.95))
  gr.addColorStop(0.3, rgba(col, 0.32))
  gr.addColorStop(1, rgba(col, 0))
  g.fillStyle = gr
  g.fillRect(0, 0, 64, 64)
  return c
}

// The soft dark field behind the calendar: a rectangle of 360 × 160 in the middle, its edges soft
// over 90 px. The design blurs it, which Safari's canvas can't, so two gradients draw it, one
// across and one down that cuts it out.
function darkField(): HTMLCanvasElement {
  const pn = document.createElement('canvas')
  pn.width = 480
  pn.height = 280
  const pg = pn.getContext('2d')!
  const soft = (length: number, line: [number, number, number, number]) => {
    const gr = pg.createLinearGradient(...line)
    for (let i = 0; i <= 40; i++) {
      const x = (i / 40) * length
      gr.addColorStop(i / 40, rgba('#05060C', sm(15, 105, x) * (1 - sm(length - 105, length - 15, x))))
    }
    pg.fillStyle = gr
    pg.fillRect(0, 0, 480, 280)
  }
  soft(480, [0, 0, 480, 0])
  pg.globalCompositeOperation = 'destination-in'
  soft(280, [0, 0, 0, 280])
  return pn
}

// A point of the curve through `at` (Catmull-Rom) at a fractional place: x, y, scale.
function crp(at: (Projected | null)[], u: number): [number, number, number] | null {
  const n = at.length
  const i = Math.max(0, Math.min(n - 2, Math.floor(u)))
  const f = Math.max(0, Math.min(1, u - i))
  const p1 = at[i]
  const p2 = at[i + 1]
  if (!p1 || !p2) return null
  const p0 = at[Math.max(0, i - 1)] ?? p1
  const p3 = at[Math.min(n - 1, i + 2)] ?? p2
  const f2 = f * f
  const f3 = f2 * f
  const c = (a: number, b: number, q: number, d: number) =>
    0.5 * (2 * b + (q - a) * f + (2 * a - 5 * b + 4 * q - d) * f2 + (3 * b - a - 3 * q + d) * f3)
  return [c(p0[0], p1[0], p2[0], p3[0]), c(p0[1], p1[1], p2[1], p3[1]), p1[2] + (p2[2] - p1[2]) * f]
}
