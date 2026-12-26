import { STAYING } from '../sound/songPlan.ts'
import { Camera, type Point } from './camera.ts'
import { now } from './curves.ts'
import { Pointer } from './pointer.ts'
import { fadeOut, grab, hurry, hurryAll, unscript } from './settle.ts'
import { Sky, type TextureUrls } from './sky.ts'
import type { SceneMotion, Space } from './space.ts'

// The engine of a Wrapped (design.md D1, D2, D6), ported from the design's: it knows no year and
// nothing of React. It puts the current scene, its neighbours and any scene still leaving on the
// page, switches their classes, moves the camera and draws the sky. The motion itself is CSS,
// timed by the custom properties every piece carries (`stage/stage.css`).
//
// Everything inside a scene's two hosts is drawn once by React and from then on belongs to this
// class: their `className`, their place, and every animation on their pieces. A re-render that
// wrote a class or a style in there would fight it.
//
// A host carries one of these: nothing while it waits, `on` while it plays, `on out` while it
// leaves (with `cut` when script fades all of it), `on ff` when it is complete at once, and `ff`
// for the moment in which it is set back to its start, to play again.

export interface SceneHosts {
  // The pictures and the words that stand among them, and the words fixed to the screen.
  world: HTMLElement
  type: HTMLElement
}

// A scene is entered, sets off, is completed by a press, has come to rest, is left, and is gone from
// the screen. The last one is left for the black that goes up now, and the Wrapped has ended.
export type SceneEvent = 'scene' | 'playing' | 'completed' | 'atRest' | 'leaving' | 'gone' | 'ended'

// What the page around the stage follows: a new object with every change.
export interface Show {
  cur: number
  ready: boolean
  // Seconds from entering the scene until it comes to rest by itself.
  takes: number
}

interface State {
  cur: number
  sc: string[]
  // The scenes still leaving, and until when they stay on the page.
  keep: Record<number, number>
  ready: boolean
  takes: number
  started: boolean
  veil: boolean
}

const CONTROLS = 'a, button, input, select, textarea, [role="button"]'
// Seconds the pointer stays without moving while a Wrapped plays.
const STILL = 3

export class StageEngine {
  show: Show = { cur: -1, ready: false, takes: 0 }
  // Told once, in the first press on the stage: `begin` answers it when the story is there.
  onStart: () => void = () => {}
  // Told once all is black, after the press that goes on from the last scene.
  onEnd: () => void = () => {}
  // While something else stands where the start screen does, presses are not for the stage.
  blocked = false
  // Seconds between the last two presses that counted, or Infinity for a scene that began with
  // none before it. The music goes by it (`sound/songPlan.ts`).
  apart = Infinity
  private state: State = { cur: -1, sc: [], keep: {}, ready: false, takes: 0, started: false, veil: false }
  private SC: SceneMotion[] = []
  private slots: SceneHosts[] = []
  private t0: number[] = []
  private tOn: number[] = []
  private tOut: number[] = []
  private ffAt: number[] = []
  private ffTau: number[] = []
  private outDur: number[] = []
  private timers: number[] = []
  private listeners = new Set<(event: SceneEvent, scene: number) => void>()
  private camera = new Camera()
  private pointer: Pointer | null = null
  private sky: Sky | null = null
  private root!: HTMLElement
  private driftEl!: HTMLElement
  private typeEl!: HTMLElement
  private hitEl!: HTMLElement
  private veilEl!: HTMLElement
  private mq: MediaQueryList | null = null
  private rm = false
  private raf = 0
  private lastDrift = ''
  private lastAct = -1
  // When the press came that starts it.
  private pressed: number | null = null
  private lastT = 0
  private keepT = 0
  private at: [x: number, y: number] = [-1, -1]
  private stillT = 0

  // `root` holds the stage's layers, each known by its class (`stage/Stage.tsx`).
  mount(root: HTMLElement, textures: TextureUrls): void {
    const q = <E extends HTMLElement>(sel: string) => root.querySelector<E>(sel)!
    this.root = root
    this.camera.camEl = q('.w-cam')
    this.driftEl = q('.w-drift')
    this.typeEl = q('.w-type')
    this.hitEl = q('.hit')
    this.veilEl = q('.veil')
    this.sky = new Sky(q<HTMLCanvasElement>('.w-sky'), textures)
    this.sky.setSpace({ scenes: this.SC, nebulae: [], threads: {}, calendar: {}, comet: {} })
    this.pointer = new Pointer(this.hitEl, () => {
      const { cur, started, veil, ready } = this.state
      if (!started || veil || cur < 0) return null
      return { key: this.SC[cur].key, hosts: this.hosts(cur), ready, on: now() - this.tOn[cur] }
    })
    this.mq = window.matchMedia('(prefers-reduced-motion: reduce)')
    this.mq.addEventListener('change', this.onMq)
    this.setRm()
    this.hitEl.addEventListener('mousedown', this.onDown)
    this.hitEl.addEventListener('click', this.onHit)
    // On the root, so that moving over the controls above the stage counts too.
    root.addEventListener('pointermove', this.onMove)
    document.addEventListener('keydown', this.onKey)
    document.addEventListener('keyup', this.onKeyUp)
    const loop = () => {
      this.raf = requestAnimationFrame(loop)
      this.frame()
    }
    this.raf = requestAnimationFrame(loop)
  }

  destroy(): void {
    this.hitEl.removeEventListener('mousedown', this.onDown)
    this.hitEl.removeEventListener('click', this.onHit)
    this.root.removeEventListener('pointermove', this.onMove)
    clearTimeout(this.stillT)
    document.removeEventListener('keydown', this.onKey)
    document.removeEventListener('keyup', this.onKeyUp)
    this.mq?.removeEventListener('change', this.onMq)
    this.pointer?.destroy()
    cancelAnimationFrame(this.raf)
    this.clearTimers()
    this.camera.camAnim?.cancel()
  }

  // The scenes, before the first of them begins: `hosts[i]` belongs to `scenes[i]`.
  load(space: Space, hosts: SceneHosts[]): void {
    for (const { world, type } of this.slots) {
      world.remove()
      type.remove()
    }
    const n = space.scenes.length
    this.SC = space.scenes
    this.slots = hosts
    space.scenes.forEach((s, i) => {
      const { world, type } = hosts[i]
      world.dataset.scene = type.dataset.scene = s.key
      const [x, y, z] = s.origin
      world.style.transform = `translate3d(${x}px,${y}px,${z}px)`
    })
    this.state.sc = new Array<string>(n).fill('')
    this.forget()
    this.outDur = new Array<number>(n).fill(0.6)
    // The stars stay where they are, wherever in the world the first scene looks.
    const was = this.camera.camPos()
    this.camera.paths = space.scenes.map((s) => s.path)
    const from = this.camera.camAt(0, 0)
    const base = this.sky!.base
    this.sky!.base = [from[0] - was[0] + base[0], from[1] - was[1] + base[1], from[2] - was[2] + base[2]]
    this.camera.setCam(from)
    this.sky!.setSpace(space)
    this.pointer!.grid = space.wall
    this.render()
  }

  // The window's shape (`stage/fit.ts`). The sky is drawn anew at once, since a canvas that
  // changes its size is empty. No scene restarts.
  resize(width: number, height: number, scale: number): void {
    this.sky?.resize(width, height, scale)
    this.draw(now())
  }

  listen = (fn: (event: SceneEvent, scene: number) => void): (() => void) => {
    this.listeners.add(fn)
    return () => this.listeners.delete(fn)
  }

  private emit(event: SceneEvent, scene: number): void {
    const { cur, ready, takes } = this.state
    if (cur !== this.show.cur || ready !== this.show.ready) this.show = { cur, ready, takes }
    for (const fn of this.listeners) fn(event, scene)
  }

  private setRm(): void {
    this.rm = this.mq!.matches
    this.camera.rm = this.rm
    this.pointer!.rm = this.rm
  }

  // Switched on while it plays, at rest or not: the scene there is stands complete and keeps still.
  private onMq = (): void => {
    this.setRm()
    const { cur, ready } = this.state
    if (!this.rm || cur < 0) return
    this.pointer!.unhover()
    if (ready) this.stand(cur)
    else this.fastForward()
  }

  // With reduced motion: the scene is complete, and the view is at its end.
  private stand(k: number): void {
    const t = now()
    this.ffAt[k] = t
    this.tOn[k] = Math.min(this.tOn[k], t)
    this.setSc(k, 'on ff')
    this.camera.setCam(this.camera.camAt(k, this.SC[k].path.t.length - 1))
  }

  private later(fn: () => void, s: number): void {
    this.timers.push(window.setTimeout(fn, s * 1000))
  }

  private clearTimers(): void {
    for (const t of this.timers) clearTimeout(t)
    this.timers = []
  }

  private setSc(i: number, c: string): void {
    const sc = this.state.sc.slice()
    sc[i] = c
    this.setState({ sc })
  }

  // ---- input
  // Taps closer than 80 ms apart (140 ms for a held key) are let go, so fast input stays smooth.
  // They are timed by when the press happened, so presses that queue up behind a busy frame still
  // all count. A double click starts a Wrapped once.
  private gate(rep: boolean, e: Event): boolean {
    const t = e.timeStamp > 0 ? e.timeStamp / 1000 : now()
    if (this.pressed !== null && t - this.pressed < 0.4) return false
    if (Math.abs(t - this.lastAct) < (rep ? 0.14 : 0.08)) return false
    this.apart = t - this.lastAct
    this.lastAct = t
    return true
  }

  // The mouse doesn't give the stage the focus, or the next key would draw a frame around it.
  private onDown = (e: MouseEvent): void => e.preventDefault()

  private onHit = (e: MouseEvent): void => {
    if (this.gate(false, e)) this.next(e)
  }

  // Keys count wherever the focus is, except that Space and Enter on another control are its own.
  // One pressed together with Cmd, Ctrl or Alt is the browser's.
  private forStage(e: KeyboardEvent): 'next' | 'prev' | null {
    if (e.defaultPrevented || e.metaKey || e.ctrlKey || e.altKey) return null
    if (e.key === 'ArrowRight' || e.key === 'PageDown') return 'next'
    if (e.key === 'ArrowLeft' || e.key === 'PageUp') return 'prev'
    if (e.key !== ' ' && e.key !== 'Enter') return null
    const on = e.target instanceof Element ? e.target.closest(CONTROLS) : null
    return on && on !== this.hitEl ? null : 'next'
  }

  private onKey = (e: KeyboardEvent): void => {
    const way = this.forStage(e)
    if (!way) return
    e.preventDefault()
    if (!this.gate(e.repeat, e)) return
    if (way === 'next') this.next(e)
    else this.prev()
  }

  // Firefox presses the focused button when Space is let go, whatever became of the key's press.
  private onKeyUp = (e: KeyboardEvent): void => {
    if (e.key === ' ' && this.forStage(e)) e.preventDefault()
  }

  // ---- navigation
  private next(e: Event): void {
    const st = this.state
    if (!st.started) {
      if (this.pressed === null && !this.blocked) {
        this.start(e.timeStamp / 1000)
        this.onStart()
      }
      return
    }
    if (st.veil) return
    if (!st.ready) {
      this.emit('completed', st.cur)
      this.fastForward()
      return
    }
    if (st.cur >= this.SC.length - 1) {
      // Who races through, or holds a key, stops here (design.md D4).
      const held = e instanceof KeyboardEvent && e.repeat
      if (this.apart >= STAYING && !held) this.end()
      return
    }
    this.enter(st.cur + 1, st.cur)
  }

  private prev(): void {
    const st = this.state
    if (!st.started || st.veil || st.cur <= 0) return
    this.enter(st.cur - 1, st.cur)
  }

  // The press that starts it came at `at` seconds, on the stage or on what opened it. Until the first
  // scene begins, presses do nothing.
  start(at: number): void {
    this.pressed = at
  }

  // The first scene, once it was asked for and can begin.
  begin(): void {
    if (this.state.started || !this.SC.length) return
    this.setState({ started: true })
    this.enter(0, null)
    this.showPointer()
  }

  // ---- the pointer
  // While a Wrapped plays it goes after a while without moving, and it is back as soon as it moves
  // (design.md D14). A browser may report a move when only what lies under it has changed, so one to
  // the same place isn't one.
  private onMove = (e: PointerEvent): void => {
    if (e.clientX === this.at[0] && e.clientY === this.at[1]) return
    this.at = [e.clientX, e.clientY]
    this.showPointer()
  }

  private showPointer(): void {
    clearTimeout(this.stillT)
    this.root.classList.remove('idle')
    if (this.state.started) this.stillT = window.setTimeout(() => this.root.classList.add('idle'), STILL * 1000)
  }

  private enter(k: number, from: number | null): void {
    const t = now()
    const s = this.SC[k]
    if (from === null) this.apart = Infinity
    this.clearTimers()
    this.pointer!.unhover()
    const sc = this.state.sc.slice()
    const keep = { ...this.state.keep }
    // Whatever is still leaving from an earlier step finishes now, so quick steps never stack scenes.
    for (const one of Object.keys(keep)) {
      const i = Number(one)
      if (i !== k && i !== from) this.hurryOut(i, keep, t)
    }
    // The scene being left: its words go at once, where they are; its pictures fade as the camera
    // moves on. One left while it still plays or settles fades its pictures from where they are too.
    const settling = from !== null && (!this.state.ready || (this.ffAt[from] > 0 && t - this.ffAt[from] < 0.75))
    const left = from !== null && !this.rm ? grab(this.hosts(from), settling) : null
    if (from !== null) {
      sc[from] = settling ? 'on out cut' : 'on out'
      this.tOut[from] = t
      this.outDur[from] = 0.6
      keep[from] = t + 1.75
    }
    for (let i = 0; i < sc.length; i++) if (i !== k && i !== from && sc[i] && !(keep[i] > t)) sc[i] = ''
    // Going back to a scene that is still leaving: what is left of it fades from where it is, and it
    // plays again from its start.
    const again = sc[k] !== ''
    const rest = again && !this.rm ? grab(this.hosts(k), true) : null
    delete keep[k]
    sc[k] = again || this.rm ? 'ff' : ''
    // A path that starts at once (the opening) gets a push in front of it when you come back to it.
    const lead = from !== null && s.path.t[0] < 0.5 ? 1.6 : 0
    const takes = s.ready + lead
    this.t0[k] = t + lead
    this.tOn[k] = t + lead + s.switchOn
    this.tOut[k] = 0
    this.ffAt[k] = 0
    this.setState({ cur: k, sc, keep, ready: false, takes })
    if (left) fadeOut(left, 400)
    if (rest) fadeOut(rest, 400)
    this.camera.moveCam(k, from !== null, lead)
    if (from !== null) this.emit('leaving', from)
    this.emit('scene', k)
    if (this.rm) {
      this.later(() => {
        this.ffAt[k] = now()
        this.setSc(k, 'on ff')
        this.emit('playing', k)
        this.rest(k)
      }, 0.05)
      return
    }
    this.later(
      () => {
        this.setSc(k, 'on')
        this.emit('playing', k)
      },
      Math.max(again ? 0.08 : 0.03, s.switchOn + lead),
    )
    this.later(() => this.rest(k), takes)
  }

  private rest(k: number): void {
    this.setState({ ready: true })
    this.emit('atRest', k)
  }

  // A press while a scene plays: it settles into its last frame quickly, every piece going on
  // from where it is.
  private fastForward(): void {
    const k = this.state.cur
    const t = now()
    const c = this.SC[k]
    const last = this.camera.camAt(k, c.path.t.length - 1)
    const playing = this.state.sc[k].includes('on')
    this.clearTimers()
    if (this.rm) {
      this.stand(k)
    } else {
      this.ffTau[k] = Math.max(0, t - this.t0[k])
      this.ffAt[k] = t
      this.tOn[k] = Math.min(this.tOn[k], t)
      // What is still leaving goes now; the words here wait until the last words there are gone.
      let lastOut = 0
      const keep = { ...this.state.keep }
      for (const one of Object.keys(keep)) {
        lastOut = Math.max(lastOut, this.tOut[Number(one)])
        this.hurryOut(Number(one), keep, t)
      }
      const start = k === 0 ? this.root.querySelector('.start') : null
      if (start) hurryAll(start.getAnimations(), 400, 0)
      const sc = this.state.sc.slice()
      sc[k] = 'on'
      this.setState({ sc, keep })
      hurry(this.hosts(k), 400, Math.max(0, (lastOut + 0.22 - t) * 1000))
      this.camera.glide(last, 0.4)
    }
    if (!playing) this.emit('playing', k)
    this.rest(k)
  }

  private hurryOut(i: number, keep: Record<number, number>, t: number): void {
    hurry(this.hosts(i), 400, 0)
    this.outDur[i] = Math.min(this.outDur[i], 0.4)
    keep[i] = Math.min(keep[i], t + 0.45)
  }

  // Going on from the last scene: black, and then the way out (design.md D4). The black takes the mouse's
  // presses, and nothing under it takes the keyboard's. With reduced motion it is there at once, and stays
  // for the second press of a double click.
  private end(): void {
    const { cur } = this.state
    this.clearTimers()
    this.setState({ veil: true })
    for (const el of this.root.querySelectorAll<HTMLElement>('.hit, .hud')) el.inert = true
    this.emit('leaving', cur)
    this.emit('ended', cur)
    this.later(() => this.onEnd(), this.rm ? 0.4 : 1.7)
  }

  private forget(): void {
    const n = this.SC.length
    this.t0 = new Array<number>(n).fill(0)
    this.tOn = new Array<number>(n).fill(0)
    this.tOut = new Array<number>(n).fill(0)
    this.ffAt = new Array<number>(n).fill(0)
    this.ffTau = new Array<number>(n).fill(0)
  }

  private hosts(i: number): HTMLElement[] {
    const slot = this.slots[i]
    return slot?.world.isConnected ? [slot.world, slot.type] : []
  }

  // ---- the frame
  private frame(): void {
    const t = now()
    const dt = this.lastT ? Math.min(0.1, Math.max(0, t - this.lastT)) : 0.016
    this.lastT = t
    const { pointer, camera } = this
    if (pointer!.ptrIn && t - pointer!.lastHov > 0.12) pointer!.hover()
    if (pointer!.wall) pointer!.waveStep(t, dt)
    camera.camH.push([t, ...this.draw(t, dt)])
    if (camera.camH.length > 10) camera.camH.shift()
    if (t - this.keepT > 0.1) {
      this.keepT = t
      const kept = Object.entries(this.state.keep)
      const staying = kept.filter(([, until]) => until > t)
      if (staying.length < kept.length) this.setState({ keep: Object.fromEntries(staying) })
      for (const [one, until] of kept) if (until <= t) this.emit('gone', Number(one))
    }
  }

  // Lets the view drift a little, draws the sky for it, and says where the camera stood.
  private draw(t: number, dt = 0): Point {
    const { cur, keep } = this.state
    const dx = this.rm ? 0 : 14 * Math.sin(t * 0.47)
    const dy = this.rm ? 0 : 9 * Math.sin(t * 0.36 + 1.3)
    const dr = `translate3d(${dx.toFixed(2)}px,${dy.toFixed(2)}px,0)`
    if (dr !== this.lastDrift) {
      this.driftEl.style.transform = dr
      this.lastDrift = dr
    }
    const cp = this.camera.camPos()
    const { rm, t0, tOn, tOut, ffAt, ffTau, outDur } = this
    this.sky?.draw(t, dt, [cp[0] - dx, cp[1] - dy, cp[2]], { cur, keep, rm, t0, tOn, tOut, ffAt, ffTau, outDur })
    return cp
  }

  // ---- the page
  private setState(p: Partial<State>): void {
    Object.assign(this.state, p)
    this.render()
  }

  // Puts the scenes that are needed on the page, in their order, and gives everything its class.
  private render(): void {
    const { cur, keep, sc, veil, started, ready } = this.state
    let nextWorld: HTMLElement | null = null
    let nextType: HTMLElement | null = null
    for (let i = this.slots.length - 1; i >= 0; i--) {
      const { world, type } = this.slots[i]
      const needed = cur < 0 ? i <= 1 : Math.abs(i - cur) <= 1 || i in keep
      if (needed && !world.isConnected) {
        this.camera.camEl!.insertBefore(world, nextWorld)
        this.typeEl.insertBefore(type, nextType)
      } else if (!needed && world.isConnected) {
        unscript([world, type])
        world.remove()
        type.remove()
      }
      if (!needed) continue
      set(world, `w-sc ${sc[i]}`)
      set(type, `w-tsc ${sc[i]}`)
      nextWorld = world
      nextType = type
    }
    set(this.veilEl, veil ? 'veil up' : 'veil')
    const label = !started ? 'Begin' : cur >= this.slots.length - 1 && ready ? 'Close' : 'Next'
    if (this.hitEl.getAttribute('aria-label') !== label) this.hitEl.setAttribute('aria-label', label)
  }
}

function set(el: HTMLElement, c: string): void {
  if (el.className !== c) el.className = c
}
