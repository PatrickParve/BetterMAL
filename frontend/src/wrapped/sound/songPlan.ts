import type { Song } from '../stage/stageData.ts'

// Which song plays when (redesign-wrapped-engine design.md D8): pure, so that every case can be
// read off a table. `songPlayer.ts` does what it answers. A song is known by its address.

// Seconds. Presses closer together than this leave the music alone, and a scene reached that way
// starts its song only once no press has come for as long.
export const STAYING = 0.8

export interface SceneSongs {
  // In their order. None: the music plays on.
  songs: readonly Song[]
  // The one I chose by pressing the song's name.
  chosen?: string
}

export interface Music {
  playing: string | null
  // Those that could not be played.
  failed: ReadonlySet<string>
  muted: boolean
}

// `song` is null when none of the scene's can be played: then the music ends.
export type Plan = 'carry on' | { song: Song | null; when: 'now' | 'once it stays' }

// On the way to a scene, and when a press completes it. `apart` is the time between that press and
// the one before it.
export function songPlan(scene: SceneSongs, music: Music, apart: number): Plan {
  if (music.muted || scene.songs.length === 0) return 'carry on'
  const song = songOf(scene, music)
  if ((song?.url ?? null) === music.playing) return 'carry on'
  return { song, when: apart < STAYING ? 'once it stays' : 'now' }
}

// The song a scene plays: the one I chose for it, or else the one that plays, when the scene has it too,
// or else its first.
export function songOf({ songs, chosen }: SceneSongs, music: Music): Song | null {
  const playable = songs.filter((song) => !music.failed.has(song.url))
  const known = (url: string | null = null) => playable.find((song) => song.url === url)
  return known(chosen) ?? known(music.playing) ?? playable[0] ?? null
}

// The one after `url`, and after the last the first again: the same one, when it is the only one.
export function songAfter(songs: readonly Song[], url: string | null, failed: ReadonlySet<string>): Song | null {
  const from = songs.findIndex((song) => song.url === url) + 1
  const playable = [...songs.slice(from), ...songs.slice(0, from)].filter((song) => !failed.has(song.url))
  return playable.find((song) => song.url !== url) ?? playable[0] ?? null
}

// What to load ahead for the scene that comes next, if anything.
export function songAhead(next: SceneSongs, music: Music): Song | null {
  if (music.muted) return null
  const song = songOf(next, music)
  return song?.url === music.playing ? null : song
}
