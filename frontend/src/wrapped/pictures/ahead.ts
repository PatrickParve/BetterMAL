// Pictures and videos ahead of time (redesign-wrapped-engine design.md D9). A piece carries the
// address in `data-src`, and gets it as its `src` only when its scene is on or is next. So the
// network and the decoder never see all scenes at once, and React has no part in it. What has come
// is `there`. One that can't be had is `gone`, and a place that nothing else can fill then is
// `none`: a card shows its title, a landscape gives way to what its scene has instead of it.
// `stage/stage.css` goes by these three.

import type { SceneHosts } from '../engine/stage.ts'
import { drawFar } from './far.ts'

type Shown = HTMLImageElement | HTMLVideoElement

const coming = new WeakMap<Element, Promise<void>>()

// Fetches and decodes what these scenes show. Settles when every one can be drawn or can't be
// had. One that couldn't is tried again the next time its scene comes near.
export function wakeScenes(scenes: readonly SceneHosts[]): Promise<void> {
  return wake(scenes.flatMap(({ world, type }) => [world, type]))
}

async function wake(within: readonly Element[]): Promise<void> {
  const all = within.flatMap((one) => [...one.querySelectorAll<Shown>('img[data-src], video[data-src]')])
  // What stands in for a landscape is asked for only without it.
  await Promise.all(all.filter((one) => !one.closest('.pl:not(.none) + .instead')).map(bringOnce))
}

function bringOnce(one: Shown): Promise<void> {
  const known = coming.get(one)
  // The window may have another size than when it came.
  if (known && one.classList.contains('there')) drawFar(one)
  if (known) return known
  const work = bring(one)
  coming.set(one, work)
  return work
}

// The size that fits its place, or else the picture itself, as everywhere in the app.
async function bring(one: Shown): Promise<void> {
  const { src, full } = one.dataset
  const fails = () => {
    coming.delete(one)
    return lost(one)
  }
  if ((await loads(one, src!)) || (full && full !== src && (await loads(one, full)))) {
    arrived(one)
    // A video can still fail while it plays.
    one.onerror = () => void fails()
  } else {
    await fails()
  }
}

// A video has come when its first picture can be drawn.
async function loads(one: Shown, url: string): Promise<boolean> {
  const loaded = await new Promise<boolean>((done) => {
    one.onload = one.onloadeddata = () => done(true)
    one.onerror = () => done(false)
    one.src = url
  })
  if (loaded && one instanceof HTMLImageElement) await one.decode().catch(() => {})
  return loaded
}

// Where a picture or a video belongs.
const placeOf = (one: Element) => one.closest('.a, .at, .pl')!

export function arrived(one: Element): void {
  one.classList.remove('gone')
  one.classList.add('there')
  placeOf(one).classList.remove('none')
  drawFar(one)
}

export async function lost(one: Element): Promise<void> {
  one.classList.remove('there')
  one.classList.add('gone')
  const place = placeOf(one)
  if (place.querySelector('img:not(.gone), video:not(.gone)')) return
  place.classList.add('none')
  const instead = place.nextElementSibling
  if (instead?.matches('.instead')) await wake([instead])
}
