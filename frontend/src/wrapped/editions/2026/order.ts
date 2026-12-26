import type { Anime } from './cast.ts'
import type { SceneKey } from './scene.ts'
import type { Track } from './songs.ts'

// In which order the scenes in the middle play, and where the song changes (redesign-wrapped-scenes
// design.md D19). A song plays on into every scene that has it, so scenes that show the same anime stand
// next to each other: in the order that needs the fewest songs, and of those in the one nearest to the
// design's.

// A scene, or two that stay together.
export interface Block {
  keys: SceneKey[]
  // Its songs, first those of the anime it is about. With none, the music plays on.
  tracks: Track[]
  about: Anime[]
}

// Blocks that follow each other with one song, and the songs that would play on through just these: none
// where the song before them goes on.
export interface Run {
  blocks: Block[]
  starts: Track[]
}

// Which blocks have a song, and which are about an anime it is of: bits by the blocks' places.
interface Where {
  has: number
  about: number
}

interface Way {
  cost: number
  turns: { block: Block; starts: boolean }[]
}

// A song costs more than all pairs of ten blocks the other way round.
const SONG = 100
const PAIR = 1

// `blocks` come in the design's order. `last`, when there is one, stays last. `playing` is the song that
// plays when they begin.
export function arrange(blocks: readonly Block[], last: Block | null, playing: string | null): Run[] {
  const all = last ? [...blocks, last] : blocks
  const songs = new Map<string, Where>()
  all.forEach(({ tracks, about }, i) => {
    const told = new Set(about.flatMap((anime) => anime.songs.map(({ audioUrl }) => audioUrl)))
    for (const { song } of tracks) {
      const where = songs.get(song.audioUrl) ?? { has: 0, about: 0 }
      where.has |= 1 << i
      if (told.has(song.audioUrl)) where.about |= 1 << i
      songs.set(song.audioUrl, where)
    }
  })
  const whereOf = (url: string | null): Where => songs.get(url ?? '') ?? { has: 0, about: 0 }
  // Songs in the same places make no difference to the order.
  const kinds = all.map(({ tracks }) => [...new Map(tracks.map(({ song }) => whereOf(song.audioUrl)).map((where) => [`${where.has} ${where.about}`, where])).values()])

  // The best way through the blocks that are `left` while the song `on` plays, or null when there is none.
  // It is `owed` a scene about its anime as long as it has played in none.
  const known = new Map<string, Way | null>()
  const through = (left: number, on: Where, owed: boolean): Way | null => {
    if (left === 0) return owed ? null : { cost: 0, turns: [] }
    const key = `${left} ${on.has & left} ${on.about & left} ${owed}`
    const before = known.get(key)
    if (before !== undefined) return before

    let best: Way | null = null
    for (const [i, block] of all.entries()) {
      const here = 1 << i
      const next = left & ~here
      if (!(left & here) || (block === last && next)) continue
      const turned = all.filter((_, j) => j < i && next & (1 << j)).length
      const starts = !(on.has & here) && block.tracks.length > 0
      for (const song of !starts ? [on] : owed ? [] : kinds[i].filter(({ about }) => about & left)) {
        const rest = through(next, song, (owed || starts) && !(song.about & here))
        if (!rest) continue
        const cost = rest.cost + turned * PAIR + (starts ? SONG : 0)
        if (!best || cost < best.cost) best = { cost, turns: [{ block, starts }, ...rest.turns] }
      }
    }
    known.set(key, best)
    return best
  }

  const runs: Block[][] = [[]]
  for (const { block, starts } of through((1 << all.length) - 1, whereOf(playing), false)?.turns ?? []) {
    if (starts) runs.push([block])
    else runs[runs.length - 1].push(block)
  }
  const bitsOf = (some: readonly Block[]) => some.reduce((bits, block) => (block.tracks.length > 0 ? bits | (1 << all.indexOf(block)) : bits), 0)
  return runs.map((run, i) => {
    const [here, after] = [bitsOf(run), bitsOf(runs[i + 1]?.slice(0, 1) ?? [])]
    const plays = ({ song }: Track) => {
      const { has, about } = whereOf(song.audioUrl)
      return (has & here) === here && !(has & after) && (about & here) !== 0
    }
    return { blocks: run, starts: i === 0 ? [] : run[0].tracks.filter(plays) }
  })
}
