import type { ReactNode } from 'react'
import type { WrappedStoryDto } from '../../api/types.ts'
import type { SceneMotion, Space } from '../engine/space.ts'

// What an edition hands to the stage (redesign-wrapped-engine design.md D3, D10, D12): a year's
// story goes in, and its scenes come out, with where each stands, how the view goes through it and
// what the sky does there.

// A song, and what stands in the corner while it plays: "title · artists", and under it the anime
// and the song's place there, such as "OP1".
export interface Song {
  url: string
  title: string
  artists: string
  anime: string
  label: string
}

export interface StageScene extends SceneMotion {
  name: string
  // The pictures with the words that stand among them, and the words fixed to the screen. Both are
  // drawn once, and from then on belong to the engine (design.md D2).
  World: ReactNode
  Type: ReactNode
  // The one that plays goes on when it is among them, or else the first starts. None means that the music
  // goes on.
  songs: Song[]
  // The scene's words for a screen reader.
  spoken: string
}

export interface StageData extends Space {
  scenes: StageScene[]
}

// Whether two pictures show the same artwork, or undefined while that isn't known.
export type Same = (a: string, b: string) => boolean | undefined

// `compare` lists the pairs of pictures it would like to know that about.
export type Edition = (story: WrappedStoryDto, same: Same) => { data: StageData; compare: [string, string][] }
