import { useCallback, useEffect, useRef, useState } from 'react'
import type { WrappedSongDto } from '../../api/types.ts'
import { useRestorableState } from '../../hooks/useRestorableState.ts'
import type { WrappedSlideKey } from '../../utils/wrapped.ts'
import { nextPlayableSong, playableSong, songKey } from './music.ts'
import { WrappedMusicEngine, unlockWrappedMusic } from './musicEngine.ts'

// The player's music (add-year-wrapped design.md D16; make-wrapped-a-full-screen-page design.md
// D4, D9). `music.ts` decides which songs a slide has and which it starts on; this hook keeps what
// the person chose, which songs have failed and whether the music is muted, and tells the engine
// what to play. The engine owns the two <audio> elements. Slides and songs are known by their keys,
// never by their objects or places: a restore refreshes the Wrapped in the background and replaces
// every object in it, which must not start a song over.

type Options = {
  // The Wrapped has been read: nothing plays before it.
  enabled: boolean
  // The slides' keys, and each slide's songs and the index in them it starts on (null: no
  // songs), all in the slides' order.
  keys: WrappedSlideKey[]
  lists: WrappedSongDto[][]
  starts: (number | null)[]
  slideIndex: number
}

export type WrappedMusic = {
  // Whether any slide of this Wrapped has a song: with none there is no music player.
  hasMusic: boolean
  // The song the music player names: the slide's own, or the one carried on from before it
  // when the slide has none.
  song: WrappedSongDto | null
  // The slide has more than one song, so pressing the song moves to the next.
  several: boolean
  // None of the slide's songs could be played.
  cannotPlay: boolean
  // Silent for the rest of the show: by my own choice, or because the browser refused to play.
  muted: boolean
  // Moves the slide to its next song.
  nextSong: () => void
  toggleMuted: () => void
}

const NO_SONGS: WrappedSongDto[] = []

export function useWrappedMusic({ enabled, keys, lists, starts, slideIndex }: Options): WrappedMusic {
  const slideKey = keys[slideIndex]
  // The song chosen on each slide by pressing the song (its key), kept for the visit.
  const [choices, setChoices] = useState<ReadonlyMap<string, string>>(() => new Map())
  const [failed, setFailed] = useState<ReadonlySet<string>>(() => new Set())
  // Muting is mine and comes back with the page; a browser's refusal is not and doesn't.
  const [mutedByMe, setMutedByMe] = useRestorableState('wrapped-muted', false)
  const [refused, setRefused] = useState(false)
  const muted = mutedByMe || refused
  // The last song started, which a slide with no songs of its own carries on.
  const [lastSong, setLastSong] = useState<WrappedSongDto | null>(null)

  const slideList = lists[slideIndex] ?? NO_SONGS
  const chosen = choices.get(slideKey)
  const chosenIndex = chosen === undefined ? -1 : slideList.findIndex((song) => songKey(song) === chosen)
  const startFrom = chosenIndex >= 0 ? chosenIndex : (starts[slideIndex] ?? 0)
  const playableIndex = slideList.length > 0 ? playableSong(slideList, startFrom, failed) : null
  const target = playableIndex !== null ? slideList[playableIndex] : null
  const targetKey = target ? songKey(target) : null
  const cannotPlay = slideList.length > 0 && target === null

  const engineRef = useRef<WrappedMusicEngine | null>(null)
  const latest = useRef({ lists, keys, slideKey, failed, target })
  latest.current = { lists, keys, slideKey, failed, target }
  // What the engine was last told to start, so the start that a press makes and the effect that
  // follows it do not start the same song twice.
  const startedRef = useRef<string | null>(null)

  useEffect(() => {
    const engine = new WrappedMusicEngine({
      onEnded: (song) => {
        const { lists: all, keys: slideKeys, slideKey: at, failed: failedNow } = latest.current
        const songs = all[slideKeys.indexOf(at)] ?? []
        const index = songs.findIndex((candidate) => songKey(candidate) === songKey(song))
        // A song carried over a slide that has none of its own just ends.
        if (index < 0) return
        const next = nextPlayableSong(songs, index, failedNow)
        if (next === null) return
        if (songKey(songs[next]) === songKey(song)) engine.restart()
        else setChoices((previous) => new Map(previous).set(at, songKey(songs[next])))
      },
      onFailed: (song) => {
        const key = songKey(song)
        setFailed((previous) => (previous.has(key) ? previous : new Set(previous).add(key)))
      },
      // The browser won't start the music without a press: it stays quiet and the player shows
      // it muted, and unmuting is the press that starts it.
      onRefused: () => {
        engine.stopAll()
        startedRef.current = null
        setRefused(true)
      },
    })
    engineRef.current = engine
    return () => {
      engine.dispose()
      engineRef.current = null
    }
  }, [])

  // The slide's song starts from its beginning whenever the slide, or the song it is on, changes.
  // A slide with songs that all failed lets the one before it go quiet; a slide with none leaves
  // it playing.
  useEffect(() => {
    const engine = engineRef.current
    if (!engine || !enabled || muted) return
    const { target: song, slideKey: at } = latest.current
    if (song) {
      const started = `${at}|${songKey(song)}`
      if (startedRef.current === started) return
      startedRef.current = started
      engine.start(song)
      setLastSong(song)
    } else {
      // A slide of its own with no song to start: coming back to a slide that has one starts it again.
      startedRef.current = cannotPlay ? null : `${at}|`
      if (cannotPlay) engine.silence()
    }
  }, [enabled, muted, slideKey, targetKey, cannotPlay])

  // One song ahead: the next slide that has songs, so its song starts as it appears.
  useEffect(() => {
    const engine = engineRef.current
    if (!engine || !enabled || muted) return
    let ahead: WrappedSongDto | null = null
    for (let index = slideIndex + 1; index < lists.length; index += 1) {
      const songs = lists[index]
      if (songs.length === 0) continue
      const wanted = choices.get(keys[index])
      const wantedIndex = wanted === undefined ? -1 : songs.findIndex((song) => songKey(song) === wanted)
      const at = playableSong(songs, wantedIndex >= 0 ? wantedIndex : (starts[index] ?? 0), failed)
      ahead = at === null ? null : songs[at]
      break
    }
    engine.preload(ahead)
  }, [enabled, muted, slideIndex, keys, lists, starts, choices, failed, targetKey])

  const nextSong = useCallback(() => {
    if (slideList.length < 2) return
    const next = nextPlayableSong(slideList, playableIndex ?? startFrom, failed)
    if (next === null || next === playableIndex) return
    setChoices((previous) => new Map(previous).set(slideKey, songKey(slideList[next])))
  }, [slideList, playableIndex, startFrom, failed, slideKey])

  const toggleMuted = useCallback(() => {
    const engine = engineRef.current
    if (!engine) return
    if (muted) {
      // A press. It lets both elements play from now on, and starts this slide's song in the
      // same handler: on a page opened by its address neither has ever been allowed to, and
      // Safari allows them one at a time.
      unlockWrappedMusic()
      setMutedByMe(false)
      setRefused(false)
      const song = target ?? (cannotPlay ? null : lastSong)
      if (song) {
        startedRef.current = target ? `${slideKey}|${songKey(target)}` : null
        engine.start(song)
        setLastSong(song)
      }
    } else {
      engine.stopAll()
      startedRef.current = null
      setMutedByMe(true)
    }
  }, [muted, target, cannotPlay, lastSong, slideKey, setMutedByMe])

  const song = slideList.length > 0 ? (target ?? slideList[startFrom % slideList.length]) : lastSong

  return {
    hasMusic: lists.some((songs) => songs.length > 0),
    song,
    several: slideList.length > 1 && playableIndex !== null,
    cannotPlay,
    muted,
    nextSong,
    toggleMuted,
  }
}
