import { cl, now } from './curves.ts'
import type { Wall } from './space.ts'

// The pointer over a scene (design.md D1, ported from the design's engine): the card under it
// turns toward it, a month's card lifts out of its stack, and the wall ripples. Nothing opens and
// nothing plays.

// The scene that can be pointed at, if one can: while it plays in, only what has arrived moves.
export interface Pointed {
  key: string
  hosts: HTMLElement[]
  ready: boolean
  // Seconds since its pictures set off.
  on: number
}

interface WallCard {
  el: HTMLElement
  v: HTMLElement | null
  c: number
  r: number
}

// The design's wall stands on this grid. The wave is worked out on it, whatever this year's cards
// measure, and drawn as large as they are.
const PITCH = [132, 182]

export class Pointer {
  private ptr: [x: number, y: number] = [0, 0]
  ptrIn = false
  lastHov = 0
  private hovCel: HTMLElement | null = null
  private hovMh: HTMLElement | null = null
  wall: WallCard[] | null = null
  private wsrc: { x: number; y: number; t: number; amp: number }[] = []
  private wp: { x: number; y: number; on: boolean; lx: number; ly: number; lt: number } | null = null
  private wb = 0
  private wDirty = false
  rm = false
  grid: Wall | undefined
  private hitEl: HTMLElement
  private scene: () => Pointed | null
  private ptrRaf = 0

  // `hitEl` covers the stage and takes every press; `scene` says what lies under it.
  constructor(hitEl: HTMLElement, scene: () => Pointed | null) {
    this.hitEl = hitEl
    this.scene = scene
    hitEl.addEventListener('pointermove', this.onMove)
    hitEl.addEventListener('pointerleave', this.onLeave)
  }

  destroy(): void {
    this.hitEl.removeEventListener('pointermove', this.onMove)
    this.hitEl.removeEventListener('pointerleave', this.onLeave)
    cancelAnimationFrame(this.ptrRaf)
    this.unhover()
  }

  private onMove = (e: PointerEvent): void => {
    this.ptr = [e.clientX, e.clientY]
    this.ptrIn = true
    if (!this.ptrRaf) {
      this.ptrRaf = requestAnimationFrame(() => {
        this.ptrRaf = 0
        this.hover()
      })
    }
  }

  private onLeave = (): void => {
    this.ptrIn = false
    this.hover()
  }

  hover(): void {
    this.lastHov = now()
    const scene = this.ptrIn ? this.scene() : null
    let cel: HTMLElement | null = null
    let mh: HTMLElement | null = null
    let wall = false
    if (scene) {
      const c = this.pick()?.closest<HTMLElement>('.cel,.mh') ?? null
      if (c && scene.hosts.some((host) => host.contains(c))) {
        if (c.classList.contains('mh')) {
          if (scene.ready) mh = c
        } else if (!this.rm && parseFloat(getComputedStyle(c.firstElementChild!).opacity) >= 0.6) cel = c
      }
      wall = scene.key === this.grid?.scene && (scene.ready || scene.on > 3.6)
    }
    if (this.hovCel && this.hovCel !== cel) this.untilt(this.hovCel)
    this.hovCel = cel
    if (cel) this.tilt(cel)
    if (this.hovMh !== mh) {
      this.hovMh?.classList.remove('hov')
      mh?.classList.add('hov')
      this.hovMh = mh
    }
    this.wavePtr(wall ? scene : null)
  }

  // The frontmost card under the pointer. The layer that takes the presses steps aside for the
  // look, so depth is respected.
  private pick(): Element | null {
    const h = this.hitEl
    const pe = h.style.pointerEvents
    h.style.pointerEvents = 'none'
    const el = document.elementFromPoint(this.ptr[0], this.ptr[1])
    h.style.pointerEvents = pe
    return el
  }

  private tilt(c: HTMLElement): void {
    const tl = c.firstElementChild as HTMLElement | null
    const r = c.getBoundingClientRect()
    if (!tl || !r.width || !r.height) return
    const u = cl((this.ptr[0] - r.left) / r.width)
    const v = cl((this.ptr[1] - r.top) / r.height)
    tl.style.setProperty('--ry', `${((u * 2 - 1) * 10).toFixed(2)}deg`)
    tl.style.setProperty('--rx', `${((1 - v * 2) * 10).toFixed(2)}deg`)
    tl.style.setProperty('--gx', `${(u * 100).toFixed(1)}%`)
    tl.style.setProperty('--gy', `${(v * 100).toFixed(1)}%`)
    tl.style.setProperty('--gb', `${(96 - u * 64).toFixed(1)}%`)
    c.classList.add('hov')
  }

  private untilt(c: HTMLElement): void {
    const tl = c.firstElementChild as HTMLElement | null
    tl?.style.setProperty('--rx', '0deg')
    tl?.style.setProperty('--ry', '0deg')
    c.classList.remove('hov')
  }

  unhover(): void {
    if (this.hovCel) this.untilt(this.hovCel)
    this.hovMh?.classList.remove('hov')
    this.hovCel = null
    this.hovMh = null
    this.waveReset()
  }

  private wallEls(scene: Pointed): WallCard[] {
    if (this.wall?.length && this.wall[0].el.isConnected) return this.wall
    this.wall = scene.hosts.flatMap((host) =>
      [...host.querySelectorAll<HTMLElement>('.wvh')].map((el) => ({
        el,
        v: el.firstElementChild as HTMLElement | null,
        c: Number(el.dataset.c),
        r: Number(el.dataset.r),
      })),
    )
    return this.wall
  }

  private wavePtr(scene: Pointed | null): void {
    if (this.rm || !scene || !this.grid) {
      if (this.wp) this.wp.on = false
      return
    }
    // Where on the wall the pointer is, in cards: counted from the first card, which stands in every
    // wall, by how large it is drawn.
    const { columns, rows, pitch } = this.grid
    const a = this.wallEls(scene).find((w) => w.c === 0 && w.r === 0)
    if (!a) return
    const ra = a.el.getBoundingClientRect()
    const px = ra.width / parseFloat(getComputedStyle(a.el).width)
    if (!(px > 0)) return
    const gc = (this.ptr[0] - ra.left - ra.width / 2) / (px * pitch[0])
    const gr = (this.ptr[1] - ra.top - ra.height / 2) / (px * pitch[1])
    const x = gc * PITCH[0]
    const y = gr * PITCH[1]
    const t = now()
    const inside = gc > -1.2 && gc < columns + 0.2 && gr > -1.2 && gr < rows + 0.2
    if (!this.wp) this.wp = { x, y, on: false, lx: x, ly: y, lt: 0 }
    this.wp.x = x
    this.wp.y = y
    this.wp.on = inside
    if (!inside) return
    const d = Math.hypot(x - this.wp.lx, y - this.wp.ly)
    if (d > 150 || (d > 30 && t - this.wp.lt > 0.3)) {
      this.wsrc.push({ x, y, t, amp: Math.min(1, 0.45 + d / 400) })
      if (this.wsrc.length > 10) this.wsrc.shift()
      this.wp.lx = x
      this.wp.ly = y
      this.wp.lt = t
    }
  }

  // The wave, a frame further: a swell under the pointer, and a ring from every place it passed.
  waveStep(t: number, dt: number): void {
    const W = this.wall
    if (!W?.length || !this.grid) return
    this.wsrc = this.wsrc.filter((s) => t - s.t < 2.8)
    this.wb += ((this.wp?.on ? 1 : 0) - this.wb) * Math.min(1, dt * 5)
    if (!this.wsrc.length && this.wb < 0.004) {
      if (this.wDirty) {
        for (const w of W) if (w.v) w.v.style.transform = ''
        this.wDirty = false
      }
      return
    }
    const large = this.grid.pitch[0] / PITCH[0]
    const px0 = this.wp ? this.wp.x : 0
    const py0 = this.wp ? this.wp.y : 0
    const S2 = 210 * 210
    const K2 = 140 * 140
    for (const w of W) {
      if (!w.v) continue
      const px = w.c * PITCH[0]
      const py = w.r * PITCH[1]
      let z = 0
      let gx = 0
      let gy = 0
      if (this.wb > 0.004) {
        const dx = px - px0
        const dy = py - py0
        const g = 110 * this.wb * Math.exp(-(dx * dx + dy * dy) / (2 * S2))
        z += g
        gx -= (dx / S2) * g
        gy -= (dy / S2) * g
      }
      for (const s of this.wsrc) {
        const a = t - s.t
        const dx = px - s.x
        const dy = py - s.y
        const d = Math.hypot(dx, dy) || 1
        const k = d - 820 * a
        const env = 90 * s.amp * Math.exp(-a / 0.85) * Math.exp((-k * k) / (2 * K2))
        const c = Math.cos(k / 70)
        const sn = Math.sin(k / 70)
        const dk = env * ((-k / K2) * c - sn / 70)
        z += env * c
        gx += (dk * dx) / d
        gy += (dk * dy) / d
      }
      const ry = Math.max(-34, Math.min(34, -Math.atan(gx) * 57.3))
      const rx = Math.max(-34, Math.min(34, Math.atan(gy) * 57.3))
      w.v.style.transform = `translateZ(${(z * large).toFixed(1)}px) rotateX(${rx.toFixed(1)}deg) rotateY(${ry.toFixed(1)}deg)`
    }
    this.wDirty = true
  }

  private waveReset(): void {
    for (const w of this.wall ?? []) if (w.v) w.v.style.transform = ''
    this.wall = null
    this.wsrc = []
    this.wp = null
    this.wb = 0
    this.wDirty = false
  }
}
