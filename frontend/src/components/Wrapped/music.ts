import type { WrappedDto, WrappedSongDto, WrappedSongGroupDto } from '../../api/types.ts'
import { pickDisplayTitle } from '../../utils/anime.ts'
import type { WrappedSlide } from './slides.ts'

// The songs of a Wrapped (add-year-wrapped design.md D16), as pure rules: which songs each
// slide has, which one it starts on, and which comes next. The player's two <audio>
// elements (useWrappedMusic) only play what these decide.

// A Wrapped's songs by anime, each anime's in the order the backend sent them.
export type SongsByAnime = Map<number, WrappedSongDto[]>

export function songsByAnime(groups: WrappedSongGroupDto[]): SongsByAnime {
  const byAnime: SongsByAnime = new Map()
  for (const group of groups) {
    const kept = byAnime.get(group.animeId) ?? []
    byAnime.set(group.animeId, [...kept, ...group.songs])
  }
  return byAnime
}

// A song's identity: AnimeThemes' own id names it within its anime.
export function songKey(song: WrappedSongDto): string {
  return `${song.animeId}:${song.themeId}`
}

// The songs of one anime with its openings before its endings, each kept in the order
// the catalogue numbers them.
function openingsFirst(songs: WrappedSongDto[]): WrappedSongDto[] {
  return [...songs.filter((song) => song.kind === 'Opening'), ...songs.filter((song) => song.kind !== 'Opening')]
}

// A slide's songs: the songs of the anime it draws from, those anime in order and each
// anime's openings before its endings (design D16's table; slides.ts decides the anime).
// A song that two of its sources would give twice is listed once.
export function slideSongs(slide: WrappedSlide, byAnime: SongsByAnime): WrappedSongDto[] {
  const seen = new Set<string>()
  const songs: WrappedSongDto[] = []
  for (const animeId of slide.songAnimeIds) {
    for (const song of openingsFirst(byAnime.get(animeId) ?? [])) {
      const key = songKey(song)
      if (seen.has(key)) continue
      seen.add(key)
      songs.push(song)
    }
  }
  return songs
}

// Which of its songs each slide starts on, as an index into `slideSongs(slide)`, or null
// for a slide with no songs. The Top show is given its first song before any other slide,
// so its songs stay off the slides before its reveal. Every other slide, in order and
// leaving the Summary till last, takes its first song from an anime nothing has started
// on yet, else its first song not yet given, else its first. The Summary reprises the Top
// show's song, and follows the same rule when the Top show has none.
export function assignStartingSongs(slides: WrappedSlide[], byAnime: SongsByAnime): (number | null)[] {
  const lists = slides.map((slide) => slideSongs(slide, byAnime))
  const starts: (number | null)[] = slides.map(() => null)
  const startedAnime = new Set<number>()
  const givenSongs = new Set<string>()

  function give(slideIndex: number, songIndex: number) {
    const song = lists[slideIndex][songIndex]
    starts[slideIndex] = songIndex
    startedAnime.add(song.animeId)
    givenSongs.add(songKey(song))
  }

  function giveByRule(slideIndex: number) {
    const list = lists[slideIndex]
    if (list.length === 0) return
    let songIndex = list.findIndex((song) => !startedAnime.has(song.animeId))
    if (songIndex < 0) songIndex = list.findIndex((song) => !givenSongs.has(songKey(song)))
    give(slideIndex, songIndex < 0 ? 0 : songIndex)
  }

  const topShowIndex = slides.findIndex((slide) => slide.key === 'top-show')
  if (topShowIndex >= 0 && lists[topShowIndex].length > 0) give(topShowIndex, 0)

  slides.forEach((slide, slideIndex) => {
    if (slide.key === 'summary' || slideIndex === topShowIndex) return
    giveByRule(slideIndex)
  })

  const summaryIndex = slides.findIndex((slide) => slide.key === 'summary')
  if (summaryIndex >= 0) {
    const topStart = topShowIndex >= 0 ? starts[topShowIndex] : null
    const reprise = topStart !== null ? lists[topShowIndex][topStart] : null
    const repriseIndex = reprise ? lists[summaryIndex].findIndex((song) => songKey(song) === songKey(reprise)) : -1
    if (repriseIndex >= 0) give(summaryIndex, repriseIndex)
    else giveByRule(summaryIndex)
  }

  return starts
}

// The song after `index` among a slide's `count`: the next one, wrapping round from the
// last to the first, and the same one again when there is only one.
export function nextSong(count: number, index: number): number {
  return count <= 1 ? 0 : (index + 1) % count
}

// The song a slide plays: the one at `from` in its list, or the first after it (wrapping
// round) that has not failed. Null when every one of its songs has failed.
export function playableSong(songs: WrappedSongDto[], from: number, failed: ReadonlySet<string>): number | null {
  for (let step = 0; step < songs.length; step += 1) {
    const index = (from + step) % songs.length
    if (!failed.has(songKey(songs[index]))) return index
  }
  return null
}

// The song after `index` that has not failed, wrapping round: the song itself again when it is
// the only one left. Null when every one of them has failed.
export function nextPlayableSong(songs: WrappedSongDto[], index: number, failed: ReadonlySet<string>): number | null {
  for (let step = 1; step <= songs.length; step += 1) {
    const next = (index + step) % songs.length
    if (!failed.has(songKey(songs[next]))) return next
  }
  return null
}

// The name a song carries in the music player: its own title, or its anime and label
// ("Tokyo Ghoul OP1") when none is stored.
export function songName(song: WrappedSongDto, animeTitle: string): string {
  const title = song.songTitle?.trim()
  return title ? title : `${animeTitle} ${song.label}`
}

// Every anime a Wrapped names, by id, under its display title: the anime a song is from is
// named in the music player. An anime that only the Top series' songs draw from has no
// title here, so the player names it by its series.
export function wrappedAnimeTitles(wrapped: WrappedDto): Map<number, string> {
  const titles = new Map<number, string>()
  const add = (anime: { animeId: number; title: string; englishTitle?: string | null }) => {
    if (!titles.has(anime.animeId)) titles.set(anime.animeId, pickDisplayTitle(anime.title, anime.englishTitle))
  }
  wrapped.openingPictures.forEach(add)
  wrapped.busiestDay?.anime.forEach(add)
  wrapped.longestStreak?.anime.forEach(add)
  wrapped.favouriteGenre?.posters.forEach(add)
  wrapped.topStudio?.posters.forEach(add)
  wrapped.hotTakes.forEach(add)
  if (wrapped.topShow) add(wrapped.topShow)
  wrapped.seasonFavourites.forEach((favourite) => add(favourite.anime))
  if (wrapped.favouriteMovie) add(wrapped.favouriteMovie)
  for (const favourite of wrapped.genreFavourites) {
    add(favourite.anime)
    favourite.others.forEach(add)
  }
  wrapped.rewatchedFavourites.forEach(add)
  wrapped.topFive.forEach(add)
  return titles
}
