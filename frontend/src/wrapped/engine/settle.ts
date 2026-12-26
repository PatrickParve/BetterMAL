import { SETTLE, startNow } from './curves.ts'

// Leaving a scene and hurrying one to its end (design.md D7, ported from the design's engine). The
// motion itself stays in CSS; these only bend its timing. Whatever they read from the page they
// read first, before they change anything.

// A piece as it stood when its scene was left, and how its group did, for one in a group.
export type Left = [el: HTMLElement, opacity: number, transform: string, group: Element | null, stood: string]

// Words, and what is there only for them.
const isWord = (el: Element) => ['t', 'wt', 'pool', 'shade'].some((one) => el.classList.contains(one))
const PIECES = '.t,.e,.shade'
// A card that stands in depth never fades itself: its face does that for it (design.md D17,
// `stage/stage.css`). So where a card is, is read from it and moved on it, and how much of it is seen is
// read from its face and faded there.
const DEEP = '.cel,.mh,.wvh'
const FACES = '.tl,.mi,.wv'
const fades = (el: HTMLElement) => (el.matches(DEEP) ? (el.firstElementChild as HTMLElement) : el)
const pieceOf = (el: HTMLElement) => (el.matches(FACES) ? el.parentElement! : el)
const turns = (a: Animation) => a instanceof CSSTransition && a.transitionProperty === 'transform'
const effectOf = (a: Animation) => a.effect as KeyframeEffect | null

const running = (hosts: HTMLElement[]) => hosts.flatMap((h) => h.getAnimations({ subtree: true }))

// The words of a scene that is being left, or, with `all`, every piece of one that was still
// settling: what it settles with stops here, so that only `fadeOut` moves it. What moves inside a
// piece, such as a picture that has only just come, goes on.
export function grab(hosts: HTMLElement[], all: boolean): Left[] {
  const out: Left[] = []
  for (const h of hosts) {
    for (const el of h.querySelectorAll<HTMLElement>(all ? PIECES : '.t,.e.wt,.e.pool,.shade')) {
      const o = parseFloat(getComputedStyle(fades(el)).opacity)
      if (o <= 0.01) continue
      const group = el.closest('.w-grp')
      out.push([el, o, getComputedStyle(el).transform, group, group ? getComputedStyle(group).transform : ''])
    }
  }
  if (all) {
    for (const a of running(hosts)) {
      const el = effectOf(a)?.target
      if (el?.matches(PIECES) || (el?.matches(FACES) && !turns(a))) a.cancel()
    }
  }
  return out
}

export function fadeOut(list: Left[], ms: number): void {
  const places = list.map(([, , transform, group, stood]) => (group ? held(transform, stood, getComputedStyle(group).transform) : transform))
  list.forEach(([el, opacity], i) => {
    if (el.isConnected) fade(el, opacity, places[i], ms)
  })
}

// A group that turns as a whole while its scene is on, such as an edition's galaxy, is back at its start
// once that is set back. What is left of a piece in it stays where it was seen all the same: it is turned
// by as much itself, about the group's middle.
function held(transform: string, stood: string, stands: string): string {
  if (stood === stands || transform === 'none') return transform
  const by = new DOMMatrix(stands).inverse().multiply(new DOMMatrix(stood))
  return `translate(-50%, -50%) ${by.toString()} translate(50%, 50%) ${transform}`
}

function fade(el: HTMLElement, opacity: number, transform: string, duration: number): void {
  const tf = transform && transform !== 'none' ? { transform } : {}
  const face = fades(el)
  if (face === el) move(el, [{ opacity, ...tf }, { opacity: 0, ...tf }], { duration })
  else {
    move(face, [{ opacity }, { opacity: 0 }], { duration })
    move(el, [tf, tf], { duration })
  }
}

// One that has finished does nothing any more, but WebKit holds on to it until it is cancelled: some
// thousand of them, 8 MB, each time a Wrapped is played.
function move(el: Element, way: Keyframe[], timing: KeyframeAnimationOptions): void {
  const a = startNow(el.animate(way, { ...timing, easing: SETTLE }))
  a.onfinish = () => a.cancel()
}

function isCss(a: Animation): boolean {
  return a instanceof CSSAnimation || a instanceof CSSTransition
}

// Takes back everything `fadeOut` and `hurry` have put on a scene, before it plays again.
export function unscript(hosts: HTMLElement[]): void {
  for (const a of running(hosts)) if (!isCss(a)) a.cancel()
}

export function hurry(hosts: HTMLElement[], ms: number, wait: number): void {
  // Reading a style makes the browser start what the last change of class set off.
  for (const h of hosts) void getComputedStyle(h).opacity
  hurryAll(running(hosts), ms, wait)
}

// The way of a card that has arrived to its second place (`.mv`).
const isGlide = (a: Animation) => a instanceof CSSAnimation && a.animationName === 'mvl'

// Brings every running piece to its end within `ms`, each going on from where it is. The words
// set off after `wait`, and are quicker by as much, so that all of it ends together.
export function hurryAll(all: Animation[], ms: number, wait: number): void {
  // A CSS transition can't be hurried in WebKit, which ignores `updateTiming` on it. So in every
  // browser each is read, stopped, and replaced by an animation from where its piece is to where
  // it ends (reference/findings.md). For a card with a second place that is there, even while it
  // is still on its way to the first.
  const ways = all.filter((a) => a instanceof CSSTransition || (isGlide(a) && a.playState !== 'finished'))
  // A face has a place of its own only while it turns or lifts: otherwise the pointer may still move it.
  const turning = new Set(ways.filter(turns).map((a) => effectOf(a)?.target))
  const read = (el: Element) => {
    const { transform, opacity } = getComputedStyle(el)
    if (el.matches(DEEP)) return { transform }
    return el.matches(FACES) && !turning.has(el) ? { opacity } : { transform, opacity }
  }
  const from = new Map<Element, Keyframe>()
  for (const a of ways) {
    const ef = effectOf(a)
    if (!ef?.target || ef.pseudoElement) continue
    // A card and its face go together, also when only one of them is on its way.
    const el = pieceOf(ef.target as HTMLElement)
    for (const one of new Set([el, fades(el)])) if (!from.has(one)) from.set(one, read(one))
  }
  for (const a of ways) {
    if (isGlide(a)) a.finish()
    else a.cancel()
  }
  const to = new Map([...from.keys()].map((el) => [el, read(el)]))

  // Everything else keeps its own animation: what comes and goes, such as a title card, is at its
  // end, where it is gone, and the rest is retimed from where it is in its own time.
  const gone = new Map<HTMLElement, [opacity: number, transform: string]>()
  const jobs: [a: Animation, done: number, word: boolean][] = []
  for (const a of all) {
    const ef = effectOf(a)
    const el = ef?.target as HTMLElement | null | undefined
    if (!ef || !el || a instanceof CSSTransition || isGlide(a)) continue
    if (el.classList.contains('sxx') && a instanceof CSSAnimation) {
      if (!gone.has(el)) {
        const cs = getComputedStyle(el)
        gone.set(el, [parseFloat(cs.opacity), cs.transform])
      }
      jobs.push([a, -1, false])
      continue
    }
    const tm = ef.getComputedTiming()
    const D = Number(tm.delay)
    const Du = Number(tm.duration)
    if (!isFinite(Number(tm.endTime)) || !isFinite(Du) || tm.iterations !== 1) continue
    const lt = Number(a.currentTime ?? 0)
    if (lt >= D + Du) continue
    jobs.push([a, lt <= D || Du <= 0 ? 0 : (lt - D) / Du, wait > 0 && isWord(el)])
  }

  const tl = document.timeline.currentTime
  for (const [el, v] of from) {
    const delay = wait > 0 && isWord(pieceOf(el as HTMLElement)) ? wait : 0
    move(el, [v, to.get(el)!], { duration: ms - delay, delay, fill: 'backwards' })
  }
  for (const [a, f, word] of jobs) {
    if (f < 0) {
      a.finish()
      continue
    }
    const delay = f > 0 || !word ? 0 : wait
    a.effect!.updateTiming({ delay, duration: ms - delay, endDelay: 0 })
    if (a.playState === 'paused') a.play()
    if (tl !== null) a.startTime = Number(tl) - f * ms
    else a.currentTime = f * ms
  }
  // A title card that shows fades from where it is, and does not come back.
  for (const [el, [opacity, transform]] of gone) if (opacity > 0.01) fade(el, opacity, transform, Math.min(ms, 300))
}
