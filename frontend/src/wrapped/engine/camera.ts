import { PUSH, now, startNow } from './curves.ts'

// The camera (design.md D1, ported from the design's engine). All scenes stand in one world, and
// the camera is the transform of the element that holds them, moved by Web Animations: from
// wherever it is to a scene's first point, then along the scene's path. When it is still moving
// from a quick skip it carries its speed on, and never stops dead between two scenes.

export type Point = [x: number, y: number, z: number]

// Times in seconds, and as many points, flattened: x, y, z, x, y, z, …
export interface CameraPath {
  t: readonly number[]
  p: readonly number[]
}

export class Camera {
  camEl: HTMLElement | null = null
  camAnim: Animation | null = null
  // Where it was in the last frames, as [time, x, y, z]: its speed comes from here.
  camH: [number, number, number, number][] = []
  paths: readonly CameraPath[] = []
  rm = false

  camAt(k: number, i: number): Point {
    const p = this.paths[k].p
    return [p[i * 3], p[i * 3 + 1], p[i * 3 + 2]]
  }

  tr(p: Point): string {
    return `translate3d(${(-p[0]).toFixed(1)}px,${(-p[1]).toFixed(1)}px,${(-p[2]).toFixed(1)}px)`
  }

  camPos(): Point {
    if (!this.camEl) return [0, 0, 0]
    const m = getComputedStyle(this.camEl).transform
    if (!m || m === 'none') return [0, 0, 0]
    const v = m.slice(m.indexOf('(') + 1, -1).split(',').map(Number)
    return v.length === 16 ? [-v[12], -v[13], -v[14]] : [-v[4], -v[5], 0]
  }

  setCam(p: Point): void {
    if (this.camAnim) {
      this.camAnim.cancel()
      this.camAnim = null
    }
    if (this.camEl) this.camEl.style.transform = this.tr(p)
  }

  runCam(kf: Keyframe[], T: number, last: Point): void {
    const el = this.camEl
    if (!el) return
    if (this.camAnim) this.camAnim.cancel()
    el.style.transform = String(kf[0].transform)
    const a = startNow(el.animate(kf, { duration: T * 1000, fill: 'forwards' }))
    this.camAnim = a
    a.onfinish = () => {
      if (this.camAnim !== a) return
      el.style.transform = this.tr(last)
      a.cancel()
      this.camAnim = null
    }
  }

  moveCam(k: number, push: boolean, lead: number): void {
    const c = this.paths[k]
    const n = c.t.length
    const last = this.camAt(k, n - 1)
    if (this.rm) {
      this.setCam(last)
      return
    }
    const T = c.t[n - 1] + lead
    const Tp = c.t[0] + lead
    const off = (ti: number) => Math.min(1, (ti + lead) / T)
    const kf: Keyframe[] = []
    const p0 = this.camPos()
    const v: Point = push ? this.camVel() : [0, 0, 0]
    if (push && n > 1 && Tp > 0.3 && Math.hypot(v[0], v[1], v[2]) > 60) {
      // Already moving (a quick skip): the push carries the camera's speed on instead of stopping it first.
      const a = this.camAt(k, 0)
      const b = this.camAt(k, 1)
      const dt = c.t[1] - c.t[0]
      const v1: Point = dt > 0 ? [(b[0] - a[0]) / dt, (b[1] - a[1]) / dt, (b[2] - a[2]) / dt] : [0, 0, 0]
      for (const f of this.hermite(p0, this.clampV(v, p0, a, Tp, 2.5), a, v1, Tp)) {
        kf.push({ transform: f.transform, offset: (f.offset * Tp) / T })
      }
      for (let i = 1; i < n; i++) kf.push({ transform: this.tr(this.camAt(k, i)), offset: off(c.t[i]) })
    } else {
      if (push) kf.push({ transform: this.tr(p0), offset: 0, easing: PUSH })
      for (let i = 0; i < n; i++) kf.push({ transform: this.tr(this.camAt(k, i)), offset: off(c.t[i]) })
      kf[0].offset = 0
    }
    this.runCam(kf, T, last)
  }

  // A short glide to a scene's last point that starts at the camera's present speed and comes to rest.
  glide(last: Point, T: number): void {
    const p0 = this.camPos()
    const v = this.clampV(this.camVel(), p0, last, T, 2.1)
    const v0 = at((d) => v[d] + (0.9 * (last[d] - p0[d])) / T)
    this.runCam(this.hermite(p0, v0, last, [0, 0, 0], T), T, last)
  }

  camVel(): Point {
    const H = this.camH
    if (H.length < 2) return [0, 0, 0]
    const a = H[H.length - 1]
    let b = H[0]
    for (let j = H.length - 2; j >= 0; j--) {
      b = H[j]
      if (a[0] - b[0] >= 0.045) break
    }
    const dt = a[0] - b[0]
    if (dt < 0.008 || now() - a[0] > 0.1) return [0, 0, 0]
    return [(a[1] - b[1]) / dt, (a[2] - b[2]) / dt, (a[3] - b[3]) / dt]
  }

  // Keeps a carried speed sensible: never so much along the way that the camera overshoots, nor
  // too much sideways.
  clampV(v: Point, a: Point, b: Point, T: number, kmax: number): Point {
    const d = at((i) => b[i] - a[i])
    const D = Math.hypot(d[0], d[1], d[2])
    if (D < 1) return [0, 0, 0]
    const e = at((i) => d[i] / D)
    const al = v[0] * e[0] + v[1] * e[1] + v[2] * e[2]
    const per = at((i) => v[i] - al * e[i])
    const ps = Math.hypot(per[0], per[1], per[2])
    const al2 = Math.max(-(D + 300) / T, Math.min((kmax * D) / T, al))
    const pl = (0.8 * D + 300) / T
    const pk = ps > pl ? pl / ps : 1
    return at((i) => e[i] * al2 + per[i] * pk)
  }

  hermite(p0: Point, v0: Point, p1: Point, v1: Point, T: number): { transform: string; offset: number }[] {
    const n = Math.max(2, Math.ceil(T * 40))
    const kf: { transform: string; offset: number }[] = []
    for (let j = 0; j <= n; j++) {
      const u = j / n
      const u2 = u * u
      const u3 = u2 * u
      const h00 = 2 * u3 - 3 * u2 + 1
      const h10 = u3 - 2 * u2 + u
      const h01 = 3 * u2 - 2 * u3
      const h11 = u3 - u2
      kf.push({ transform: this.tr(at((d) => h00 * p0[d] + h10 * T * v0[d] + h01 * p1[d] + h11 * T * v1[d])), offset: u })
    }
    return kf
  }
}

function at(of: (axis: 0 | 1 | 2) => number): Point {
  return [of(0), of(1), of(2)]
}
