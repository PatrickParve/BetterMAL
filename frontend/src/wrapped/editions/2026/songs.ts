import type { WrappedStorySongDto } from '../../../api/types.ts'
import type { Song } from '../../stage/stageData.ts'
import { byRank, type Anime, type Cast } from './cast.ts'
import { arrange, type Block } from './order.ts'
import type { SceneKey } from './scene.ts'
import { titleOf } from './words.ts'

// Which songs each scene has, the one it starts on first, and in which order the scenes play
// (redesign-wrapped-scenes design.md D3, D19): a song plays on for as long as the scenes show its anime.
// Two anime can share a recording, so a song is known by its file.

export interface Track {
  anime: Anime
  song: WrappedStorySongDto
}

// The scenes a year has go in, in the design's order, and come out in theirs, each with its songs. Where
// there are none, the music plays on.
export function plan(cast: Cast, keys: readonly SceneKey[]): [SceneKey, Song[]][] {
  const { near, passing, far, movie, topShow, topFive } = cast
  const top = topShow ? [topShow.anime] : []
  // None of the top show's songs is heard before its own scene, not even with another anime.
  const kept = tracksOf(top).map(({ song }) => song.audioUrl)
  const before = (shown: readonly Anime[]) => tracksOf(shown).filter(({ song }) => !kept.includes(song.audioUrl))

  // ---- the first three scenes: the anime whose song it is stands nearest to the title
  const opening = before(animeOf([...near, ...passing, ...far]))
  const first = opening.find(({ song }) => song.kind === 'Opening') ?? opening[0]
  let playing = first?.song.audioUrl ?? null
  // It goes on after them where a scene tells its anime, which opened the year for want of others. One that
  // chance picked ends with them, so that everything after is the same each time.
  const ends = first?.anime.isAnswer ? null : playing

  // ---- those in the middle: what each is about, and all it shows
  const showing = (about: readonly Anime[], others: readonly Anime[] = []) => ({ about, shown: [...new Set([...about, ...others])] })
  const { series, namesake, busiest, streak, front, wall, studio, take, seasons, favourites, rewatched } = cast
  const middle: Partial<Record<SceneKey, ReturnType<typeof showing>>> = {
    series: showing(namesake ? [namesake] : [], series),
    days: showing([]),
    busiest: showing(animeOf(busiest).slice(0, 1), animeOf(busiest)),
    streak: showing(animeOf(streak).slice(0, 1), animeOf(streak)),
    genre: showing(animeOf(front).slice(0, 1), wall),
    studio: showing(studio.slice(0, 1), studio),
    take: showing(take ? [take.anime] : []),
    seasons: showing(animeOf(seasons)),
    favourites: showing(animeOf(favourites).sort(byRank)),
    rewatched: showing(animeOf(rewatched)),
    topMovie: showing(movie ? [movie.anime] : []),
  }
  const withSongs = (some: readonly Anime[]) => some.filter((one) => before([one]).length > 0)
  const blockOf = (key: SceneKey): Block => {
    const { about, shown } = middle[key] ?? showing([])
    const heard = withSongs(about)
    return { keys: [key], tracks: before(shown), about: heard.length > 0 ? heard : withSongs(shown).slice(0, 1) }
  }
  const blocks = keys.filter((key) => key in middle && key !== 'topMovie').map(blockOf)
  // The view flies through the busiest day's star out of the calendar.
  const day = blocks.findIndex(({ keys: [key] }) => key === 'busiest')
  if (blocks[day - 1]?.keys[0] === 'days') blocks.splice(day - 1, 2, { ...blocks[day], keys: ['days', 'busiest'] })

  // What scenes have started on, and whose.
  const started = new Set(first && [first.song.audioUrl])
  const heard = new Set(first && [first.anime])
  const told = arrange(blocks, keys.includes('topMovie') ? blockOf('topMovie') : null, ends ? null : playing).flatMap((run) => {
    const fresh = run.starts.filter(({ song }) => !started.has(song.audioUrl))
    const next = fresh.find(({ anime }) => !heard.has(anime)) ?? fresh[0] ?? run.starts[0]
    if (next) {
      playing = next.song.audioUrl
      started.add(playing)
      heard.add(next.anime)
    }
    return run.blocks.flatMap((block) => {
      const tracks = block.tracks.filter(({ song }) => song.audioUrl !== ends || ends === playing)
      return block.keys.map((key): [SceneKey, Song[]] => [key, key === 'days' ? [] : from(tracks, playing)])
    })
  })

  // ---- the end: the top show's first song plays on
  const reveal = tracksOf(top)
  const best = tracksOf([...top, ...topFive.slice(1)])
  playing = reveal[0]?.song.audioUrl ?? playing
  const all: [SceneKey, Song[]][] = [
    ['opening', from(opening, first?.song.audioUrl ?? null)],
    ['hours', []],
    ['months', []],
    ...told,
    ['topShow', from(reveal, playing)],
    ['topFive', from(best, playing)],
    ['summary', from(best, playing)],
  ]
  return all.filter(([key]) => keys.includes(key))
}

const animeOf = (placed: readonly { anime: Anime }[]) => placed.map(({ anime }) => anime)

// Each recording once, for the first of these anime that has it.
function tracksOf(shown: readonly Anime[]): Track[] {
  const found = new Map<string, Track>()
  for (const anime of shown) for (const song of anime.songs) if (!found.has(song.audioUrl)) found.set(song.audioUrl, { anime, song })
  return [...found.values()]
}

// From the song that plays there on and round.
function from(tracks: readonly Track[], url: string | null): Song[] {
  const at = Math.max(0, tracks.findIndex(({ song }) => song.audioUrl === url))
  return [...tracks.slice(at), ...tracks.slice(0, at)].map(songOf)
}

const songOf = ({ anime, song }: Track): Song => ({
  url: song.audioUrl,
  title: song.songTitle ?? '',
  artists: song.artists.join(' & '),
  anime: titleOf(anime),
  label: song.label,
})
