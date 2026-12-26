import { memo, useEffect, useState, useSyncExternalStore, type CSSProperties, type MouseEvent } from 'react'
import type { StageEngine } from '../engine/stage.ts'
import type { SongPlayer } from '../sound/songPlayer.ts'
import type { Song, StageScene } from './stageData.ts'

// The bottom line of a Wrapped (redesign-wrapped-engine design.md D2, D8): whose it is, the rail with
// a segment for each scene, the song that plays and the mute. Ordinary React, drawn again with every
// scene.
export const Hud = memo(function Hud({
  engine,
  scenes,
  signature,
  songs,
}: {
  engine: StageEngine
  scenes: readonly StageScene[]
  signature: string
  songs: SongPlayer
}) {
  const { cur, ready, takes } = useSyncExternalStore(engine.listen, () => engine.show)
  return (
    <div className={`hud${cur < 0 ? ' hide' : ''}${ready ? ' ready' : ''}`}>
      <div className="sig" aria-hidden={cur < 0}>
        {signature}
      </div>
      <div className="rail" aria-hidden="true" style={{ '--dur': `${Math.max(0.5, takes - 0.2)}s` } as CSSProperties}>
        {scenes.map((scene, i) => (
          <i key={scene.key} className={i < cur || (i === cur && ready) ? 'dn' : i === cur ? 'cu' : ''}>
            <b />
          </i>
        ))}
        <svg className="cue" width="16" height="16" viewBox="0 0 16 16">
          <path d="M5 2l6 6-6 6" fill="none" stroke="#f1eadb" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      </div>
      <Music songs={songs} />
    </div>
  )
})

// The mute, and beside it the name of the song that plays, which plays the scene's next one. The mute
// is the first of the two for the keyboard, and stands in the corner however long the name is.
const Music = memo(function Music({ songs }: { songs: SongPlayer }) {
  const sound = useSyncExternalStore(songs.listen, () => songs.show)
  const song = sound?.song ?? null
  const heard = sound?.heard ?? false
  // The name on the page. It fades before the next one takes its place, which it does once that
  // song is heard.
  const [named, setNamed] = useState<Song | null>(null)
  const next = song && !heard ? named : song
  useEffect(() => {
    if (next === named) return
    const timer = setTimeout(() => setNamed(next), named ? FADE_MS : 0)
    return () => clearTimeout(timer)
  }, [next, named])
  if (!sound) return null
  const name = named && [named.title, named.artists].filter(Boolean).join(' · ')
  const from = named && `${named.anime} · ${named.label}`
  return (
    <div className="music">
      <button
        type="button"
        className="mute"
        aria-label={sound.muted ? 'Unmute the music' : 'Mute the music'}
        onMouseDown={keepFocus}
        onClick={() => songs.setMuted(!sound.muted)}
      >
        <svg width="18" height="18" viewBox="0 0 18 18" fill="none" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M2 6.8v4.4h2.8L8.6 14V4L4.8 6.8z" />
          <path d={sound.muted ? 'M11.8 7l4 4M15.8 7l-4 4' : 'M11.4 6.7a3.2 3.2 0 0 1 0 4.6M13.6 4.6a6.2 6.2 0 0 1 0 8.8'} />
        </svg>
      </button>
      <button
        type="button"
        className={`song${named ? '' : ' none'}${heard && song === named ? '' : ' off'}`}
        aria-label={`${[name, from].filter(Boolean).join(', ')}. ${sound.others ? 'Play the next song' : 'Play it again'}`}
        onMouseDown={keepFocus}
        onClick={() => songs.another()}
      >
        <span className="name">
          {name && <span className="st">{name}</span>}
          {named && (
            <span className="sf">
              <span>{named.anime}</span> · {named.label}
            </span>
          )}
        </span>
      </button>
    </div>
  )
})

// As long as the stylesheet takes to fade a name.
const FADE_MS = 400

// The mouse leaves the focus where it is, so that Space goes on after a press on the mute.
const keepFocus = (e: MouseEvent) => e.preventDefault()
