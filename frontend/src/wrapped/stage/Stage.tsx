import { memo, use, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { LoadFailedNotice } from '../../components/LoadFailedNotice.tsx'
import { wrappedSignature } from '../../utils/wrapped.ts'
import milkyWay from '../assets/sky-milkyway.webp'
import ember from '../assets/sky-nebula-ember.webp'
import teal from '../assets/sky-nebula-teal.webp'
import violet from '../assets/sky-nebula-violet.webp'
import { StageEngine } from '../engine/stage.ts'
import { wake } from '../pictures/ahead.ts'
import { fitFar, holdFar } from '../pictures/far.ts'
import { videosOf } from '../pictures/videos.ts'
import { SongPlayer } from '../sound/songPlayer.ts'
import { wakeSound } from '../sound/wakeSound.ts'
import { keepFitted } from './fit.ts'
import { askForFullScreen, endWrapped } from './fullScreen.ts'
import { Hud } from './Hud.tsx'
import { Spoken } from './Spoken.tsx'
import type { Edition } from './stageData.ts'
import { StartScreen } from './StartScreen.tsx'
import { useWrapped, type LaidOut } from './useWrapped.ts'
import './stage.css'

const TEXTURES = { mw: milkyWay, v: violet, t: teal, e: ember }

// A year's Wrapped, whatever its edition (redesign-wrapped-engine design.md D1, D2). React draws the
// layers and, once, every scene into two elements of its own; from then on the engine alone puts
// those on the page, moves them and takes the presses. What stands around the scenes is ordinary
// React that follows the engine. `startedAt` is when the press that opened it came, in seconds, if
// that one starts it as well (D4): it has woken the sound and asked for the full screen already.
export function Stage({ year, edition, startedAt }: { year: number; edition: Promise<Edition>; startedAt: number | null }) {
  const layOut = use(edition)
  const rootRef = useRef<HTMLDivElement>(null)
  const frameRef = useRef<HTMLDivElement>(null)
  const [engine] = useState(() => new StageEngine())
  const [songs] = useState(() => new SongPlayer())
  const [start] = useState(oneTime)
  const [asked, setAsked] = useState<'early' | 'in time' | null>(startedAt === null ? null : 'early')
  const { scenes, ready, fetching, failed, retry } = useWrapped(year, layOut, start.happened)
  const readyRef = useRef(ready)
  readyRef.current = ready
  const signature = wrappedSignature(year)

  useLayoutEffect(() => {
    const root = rootRef.current!
    engine.onStart = () => {
      // In this order, in the press itself: asking for the full screen can use it up.
      wakeSound()
      askForFullScreen()
      start.happens()
      setAsked(readyRef.current ? 'in time' : 'early')
    }
    engine.onEnd = endWrapped
    if (startedAt !== null) {
      engine.start(startedAt)
      start.happens()
    }
    engine.mount(root, TEXTURES)
    const unfit = keepFitted(root, frameRef.current!, (width, height, scale) => {
      engine.resize(width, height, scale)
      fitFar(root)
    })
    return () => {
      unfit()
      engine.destroy()
    }
  }, [engine, start, startedAt])

  useLayoutEffect(() => {
    if (!scenes) return
    const { data, hosts, drawn } = scenes
    engine.load(data, hosts)
    songs.open(data.scenes)
    const videos = videosOf(hosts)
    drawn()
    const stop = engine.listen((event, scene) => {
      songs.follow(event, scene, engine.apart)
      videos.follow(event, scene)
      if (event === 'scene' || event === 'playing') holdFar()
      if (event === 'scene') void wake(hosts.slice(scene, scene + 2).flatMap(({ world, type }) => [world, type]))
    })
    return () => {
      stop()
      videos.close()
      songs.close()
    }
  }, [engine, songs, scenes])

  useLayoutEffect(() => {
    engine.blocked = failed
  }, [engine, failed])

  useLayoutEffect(() => {
    if (asked && ready) engine.begin()
  }, [engine, asked, ready])

  return (
    <div className="w-root" ref={rootRef}>
      <div className="w-fit" ref={frameRef}>
        <canvas className="w-sky" aria-hidden="true" />
        {/* What it says is told once a scene is at rest, by `Spoken`. */}
        <div className="w-view" aria-hidden="true">
          <div className="w-drift">
            <div className="w-cam" />
          </div>
          <div className="w-type" />
        </div>
        <div className="grain" aria-hidden="true" />
        {/* The first for the keyboard too. The press that starts it wakes the sound, on its way down
            and again as a click. */}
        <button type="button" className="hit" aria-label="Begin" disabled={failed} onPointerDown={asked ? undefined : wakeSound} />
        <Hud engine={engine} scenes={scenes?.data.scenes ?? NO_SCENES} signature={signature} songs={songs} />
        <StartScreen engine={engine} year={year} signature={signature} early={asked === 'early'} passedOver={startedAt !== null} fetching={fetching} failed={failed} />
        <div className="veil" />
        <Spoken engine={engine} scenes={scenes?.data.scenes ?? NO_SCENES} />
      </div>
      {scenes && <Scenes {...scenes} />}
      {failed && (
        <div className="wrapped-notice">
          <LoadFailedNotice what="this Wrapped" onRetry={retry} />
        </div>
      )}
    </div>
  )
}

const NO_SCENES: LaidOut['data']['scenes'] = []

// Every scene, drawn into its own two elements, once.
const Scenes = memo(function Scenes({ data, hosts }: LaidOut) {
  return data.scenes.map((scene, i) => [
    createPortal(scene.World, hosts[i].world, `${scene.key} world`),
    createPortal(scene.Type, hosts[i].type, `${scene.key} type`),
  ])
})

function oneTime(): { happened: Promise<void>; happens: () => void } {
  let happens = () => {}
  const happened = new Promise<void>((done) => {
    happens = done
  })
  return { happened, happens }
}
