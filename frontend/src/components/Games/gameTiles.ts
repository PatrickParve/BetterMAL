import { useSyncExternalStore } from 'react'
import type {
  GuessTheAnimeGameDto,
  GuessTheThemeGameDto,
  HigherOrLowerGameDto,
  TimelineGameDto,
} from '../../api/types.ts'
import { picturesArrived } from '../../utils/preloadPictures.ts'
import { GAMES, type GameId } from './games.ts'

// What this browser holds of the Games page between visits, so the page is whole in its
// first frame and waits for nothing (add-my-top-anime-studio-search-and-instant-games
// design.md D2, D3): how far each game has got, and the posters for the next visit, which
// the visit before it downloaded. Both sit in one per-browser entry. The pair last shown
// is remembered beside them, in memory only, so a game's setup screen shows the two
// posters its tile does.
//
// Guess the Opening/Ending promises that its hidden anime is never on its tile or its
// setup screen. The server leaves that anime out of the posters it picks, but a pair held
// from before the song was drawn can't have been. So a new song drops every pair of that
// game and raises `drops`, and a pair is good only while the count it was picked under
// still stands: one still downloading, or restored by Back, is as dropped as a stored one
// (design.md D5).

export type TileProgress = { streak: number } | { guess: number; of: number } | 'playing'

export type TilePair = {
  pictures: string[]
  /** The value of `drops` it was picked under, and 0 for a game that never drops any. */
  drops: number
}

export type TilePairs = Record<GameId, TilePair | null>

type HeldTiles = {
  /** A game with no entry has nothing in progress. */
  progress: Partial<Record<GameId, TileProgress>>
  /** The next visit's posters, by `pairKey`. */
  pairs: Record<string, string[]>
  /** How many times a new song has dropped Guess the Opening/Ending's pairs. */
  drops: number
  /** The last song this browser heard of, so one drawn on another device is noticed. */
  song: string | null
}

const STORAGE_KEY = 'bettermal.games.tiles'

// Nothing waits for the next visit's posters, so this only settles when to give up on a
// pair that isn't coming.
const ARRIVAL_LIMIT_MS = 30_000

const NOTHING: HeldTiles = { progress: {}, pairs: {}, drops: 0, song: null }

// Posters picked with Hide NSFW off never stand in for ones picked with it on.
const pairKey = (game: GameId, hideHentai: boolean) => `${game}:${hideHentai ? 'hideNsfw' : 'all'}`

const isCount = (value: unknown): value is number => typeof value === 'number' && Number.isInteger(value) && value >= 0

function asProgress(game: GameId, value: unknown): TileProgress | null {
  if (game === 'guessTheTheme' || game === 'timeline') return value === 'playing' ? value : null
  if (value === null || typeof value !== 'object') return null
  const { streak, guess, of } = value as Record<string, unknown>
  if (game === 'higherOrLower') return isCount(streak) ? { streak } : null
  return isCount(guess) && isCount(of) && guess >= 1 && guess <= of ? { guess, of } : null
}

function asPictures(value: unknown): string[] | null {
  const whole = Array.isArray(value) && value.length > 0 && value.length <= 2 && value.every((url) => typeof url === 'string' && url !== '')
  return whole ? (value as string[]) : null
}

// Read field by field, as the settings are (gameSettings.ts), so a damaged entry costs
// only what is damaged in it.
function parseTiles(raw: string | null): HeldTiles {
  if (raw === null) return NOTHING
  let stored: Record<string, unknown>
  try {
    const value: unknown = JSON.parse(raw)
    if (value === null || typeof value !== 'object') return NOTHING
    stored = value as Record<string, unknown>
  } catch {
    return NOTHING
  }
  const progressIn = (stored.progress ?? {}) as Record<string, unknown>
  const pairsIn = (stored.pairs ?? {}) as Record<string, unknown>
  const held: HeldTiles = {
    progress: {},
    pairs: {},
    drops: isCount(stored.drops) ? stored.drops : 0,
    song: typeof stored.song === 'string' ? stored.song : null,
  }
  for (const { id } of GAMES) {
    const progress = asProgress(id, progressIn[id])
    if (progress !== null) held.progress[id] = progress
    for (const key of [pairKey(id, true), pairKey(id, false)]) {
      const pictures = asPictures(pairsIn[key])
      if (pictures !== null) held.pairs[key] = pictures
    }
  }
  return held
}

// The entry as last read or written. It is parsed again only when its text has changed, so
// the same contents are the same object, which is what useSyncExternalStore needs. Where
// storage is blocked or full this is all there is, and it serves for the session.
let known: { raw: string | null; held: HeldTiles } = { raw: null, held: NOTHING }
let storageWorks = true

const lastShown = new Map<string, string[]>()

// The next visit's pictures themselves, by `pairKey`. A browser may forget a picture
// nothing refers to, and that visit would then draw it a frame or two after its tile.
const ready = new Map<string, HTMLImageElement[]>()

// How many times each game's own page has recorded its progress, in this tab.
const recorded = new Map<GameId, number>()

const listeners = new Set<() => void>()

// Another tab writing the entry counts as a change too: a song drawn there takes the
// posters off a Games page open here.
function subscribe(listener: () => void): () => void {
  listeners.add(listener)
  window.addEventListener('storage', listener)
  return () => {
    listeners.delete(listener)
    window.removeEventListener('storage', listener)
  }
}

const changed = () => listeners.forEach((listener) => listener())

export function getTiles(): HeldTiles {
  if (storageWorks) {
    try {
      const raw = window.localStorage.getItem(STORAGE_KEY)
      if (raw !== known.raw) known = { raw, held: parseTiles(raw) }
    } catch {
      storageWorks = false
    }
  }
  return known.held
}

function setTiles(held: HeldTiles): void {
  const raw = JSON.stringify(held)
  if (raw === known.raw) return
  known = { raw, held }
  try {
    window.localStorage.setItem(STORAGE_KEY, raw)
  } catch {
    storageWorks = false
  }
  changed()
}

export function useTiles(): HeldTiles {
  return useSyncExternalStore(subscribe, getTiles)
}

const dropsOf = (game: GameId) => (game === 'guessTheTheme' ? getTiles().drops : 0)

/** Whether no new song has dropped this pair since it was picked. */
export function isCurrent(game: GameId, pair: TilePair): boolean {
  return pair.drops === dropsOf(game)
}

export const streakProgress = (game: HigherOrLowerGameDto | null): TileProgress | null =>
  game === null ? null : { streak: game.streak }

// The guess a game in progress is on: one past the rows made.
export const guessProgress = (game: GuessTheAnimeGameDto | null): TileProgress | null =>
  game === null ? null : { guess: game.rows.length + 1, of: game.maxGuesses }

// Guess the Opening/Ending and Timeline keep no count.
export const playingProgress = (game: GuessTheThemeGameDto | TimelineGameDto | null): TileProgress | null =>
  game === null ? null : 'playing'

export const songOf = (game: GuessTheThemeGameDto | null): string | null => (game === null ? null : `${game.id}:${game.round}`)

function setProgress(game: GameId, progress: TileProgress | null): void {
  const tiles = getTiles()
  const next = { ...tiles.progress }
  if (progress === null) delete next[game]
  else next[game] = progress
  setTiles({ ...tiles, progress: next })
}

/** How far a game has got, from its own page, the moment the server has said so. Null once nothing is in progress. */
export function recordProgress(game: GameId, progress: TileProgress | null): void {
  recorded.set(game, (recorded.get(game) ?? 0) + 1)
  setProgress(game, progress)
}

function dropThemePairs(song: string | null): void {
  const tiles = getTiles()
  const pairs = { ...tiles.pairs }
  for (const key of [pairKey('guessTheTheme', true), pairKey('guessTheTheme', false)]) {
    delete pairs[key]
    ready.delete(key)
    lastShown.delete(key)
  }
  setTiles({ ...tiles, pairs, drops: tiles.drops + 1, song })
}

/** A song has been drawn in this browser: a game has started, gone on to its next song or replaced one. */
export function recordSongDrawn(game: GuessTheThemeGameDto): void {
  dropThemePairs(songOf(game))
  recordProgress('guessTheTheme', 'playing')
}

/** Where things stood when a read of the games' states was sent, for judging what it says once it lands. */
export type ReadStart = { drops: number; recorded: Map<GameId, number> }

export function beginRead(): ReadStart {
  return { drops: getTiles().drops, recorded: new Map(recorded) }
}

/** What a game's state says of its tile. `song` is Guess the Opening/Ending's alone. */
type TileState = { progress: TileProgress | null; pictures: string[]; song?: string | null }

// A move made here since the read was sent is newer than what the read says of the game's
// progress, and a song drawn here since then makes its posters as old as any other pair.
function land(began: ReadStart, game: GameId, state: TileState): TilePair | null {
  if (game === 'guessTheTheme' && getTiles().drops !== began.drops) return null
  if (recorded.get(game) === began.recorded.get(game)) {
    if (state.song != null && state.song !== getTiles().song) dropThemePairs(state.song)
    setProgress(game, state.progress)
  }
  return { pictures: state.pictures, drops: dropsOf(game) }
}

// Downloads a pair for the next visit. It takes the stored one's place only once both its
// pictures are here, so a visit cut short shows the last posters again, not half of the
// new ones.
function prepare(game: GameId, hideHentai: boolean, pair: TilePair): void {
  if (pair.pictures.length === 0) return
  void picturesArrived(pair.pictures, 'tile', ARRIVAL_LIMIT_MS).then((images) => {
    if (images === null || !isCurrent(game, pair)) return
    const tiles = getTiles()
    const key = pairKey(game, hideHentai)
    ready.set(key, images)
    setTiles({ ...tiles, pairs: { ...tiles.pairs, [key]: pair.pictures } })
  })
}

/** The Games page's read of one game: it corrects the progress, and its posters are for the next visit. */
export function landOnGamesPage(began: ReadStart, game: GameId, hideHentai: boolean, state: TileState): TilePair | null {
  const pair = land(began, game, state)
  if (pair !== null) prepare(game, hideHentai, pair)
  return pair
}

/** A game's own read. Its posters are used only where the browser holds none, and are then the tile's too. */
export function landOnGame(began: ReadStart, game: GameId, hideHentai: boolean, state: TileState): void {
  const pair = land(began, game, state)
  if (pair === null || setupPictures(game, hideHentai) !== null) return
  showPair(game, hideHentai, pair)
  prepare(game, hideHentai, pair)
}

/** The posters a visit to the Games page opens with. Reading them doesn't use them up. */
export function pairsForVisit(hideHentai: boolean): TilePairs {
  const { pairs } = getTiles()
  const pairFor = (game: GameId): TilePair | null => {
    const pictures = pairs[pairKey(game, hideHentai)] ?? lastShown.get(pairKey(game, hideHentai))
    return pictures === undefined ? null : { pictures, drops: dropsOf(game) }
  }
  return {
    higherOrLower: pairFor('higherOrLower'),
    guessTheAnime: pairFor('guessTheAnime'),
    guessTheTheme: pairFor('guessTheTheme'),
    timeline: pairFor('timeline'),
  }
}

/** Remembers the pair a tile is showing, for the game's setup screen. */
export function showPair(game: GameId, hideHentai: boolean, pair: TilePair): void {
  const key = pairKey(game, hideHentai)
  if (pair.pictures.length === 0 || !isCurrent(game, pair) || lastShown.get(key) === pair.pictures) return
  lastShown.set(key, pair.pictures)
  changed()
}

function setupPictures(game: GameId, hideHentai: boolean): string[] | null {
  const key = pairKey(game, hideHentai)
  return lastShown.get(key) ?? getTiles().pairs[key] ?? null
}

/** The posters a game's setup screen shows: the ones last on its tile, else the ones held for it. */
export function useSetupPictures(game: GameId, hideHentai: boolean): string[] | null {
  return useSyncExternalStore(subscribe, () => setupPictures(game, hideHentai))
}
