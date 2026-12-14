import { useCallback, useEffect, useRef, useState } from 'react'
import type { WrappedSongDto } from '../../api/types.ts'
import { nextPlayableSong, playableSong, songKey } from './music.ts'
import { WrappedMusicEngine } from './musicEngine.ts'

// The player's music (add-year-wrapped design.md D16). `music.ts` decides which songs a slide
// has and which it starts on; this hook keeps what the person chose, which songs have failed
// and whether the music is paused or muted, and tells the engine what to play. The engine owns
// the two <audio> elements.

type Options = {
  // The Wrapped has been read: nothing plays before it.
  enabled: boolean
  // Each slide's songs, and the index in them each slide starts on (null: no songs).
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
  // Which of the slide's songs this is, when it has more than one and the song shown is its own.
  position: { index: number; count: number } | null
  // None of the slide's songs could be played.
  cannotPlay: boolean
  paused: boolean
  muted: boolean
  // Moves the slide to its next song.
  nextSong: () => void
  togglePaused: () => void
  toggleMuted: () => void
}

const NO_SONGS: WrappedSongDto[] = []

export function useWrappedMusic({ enabled, lists, starts, slideIndex }: Options): WrappedMusic {
  // The song chosen on each slide by pressing the song, kept for the playthrough.
  const [choices, setChoices] = useState<ReadonlyMap<number, number>>(() => new Map())
  const [failed, setFailed] = useState<ReadonlySet<string>>(() => new Set())
  const [muted, setMuted] = useState(false)
  // Pausing the music lasts for the slide it was pressed on, and the next slide plays as usual.
  const [paused, setPaused] = useState(false)
  const [pausedOnSlide, setPausedOnSlide] = useState(slideIndex)
  if (pausedOnSlide !== slideIndex) {
    setPausedOnSlide(slideIndex)
    setPaused(false)
  }
  // The last song started, which a slide with no songs of its own carries on.
  const [lastSong, setLastSong] = useState<WrappedSongDto | null>(null)

  const slideList = lists[slideIndex] ?? NO_SONGS
  const startFrom = choices.get(slideIndex) ?? starts[slideIndex] ?? 0
  const playableIndex = slideList.length > 0 ? playableSong(slideList, startFrom, failed) : null
  const target = playableIndex !== null ? slideList[playableIndex] : null
  const cannotPlay = slideList.length > 0 && target === null

  const engineRef = useRef<WrappedMusicEngine | null>(null)
  const latest = useRef({ lists, slideIndex, failed })
  latest.current = { lists, slideIndex, failed }

  useEffect(() => {
    const engine = new WrappedMusicEngine({
      onEnded: (song) => {
        const { lists: all, slideIndex: at, failed: failedNow } = latest.current
        const songs = all[at] ?? []
        const index = songs.findIndex((candidate) => songKey(candidate) === songKey(song))
        // A song carried over a slide that has none of its own just ends.
        if (index < 0) return
        const next = nextPlayableSong(songs, index, failedNow)
        if (next === null) return
        if (songKey(songs[next]) === songKey(song)) engine.restart()
        else setChoices((previous) => new Map(previous).set(at, next))
      },
      onFailed: (song) => {
        const key = songKey(song)
        setFailed((previous) => (previous.has(key) ? previous : new Set(previous).add(key)))
      },
      onRefused: () => setPaused(true),
    })
    engineRef.current = engine
    return () => {
      engine.dispose()
      engineRef.current = null
    }
  }, [])

  // The slide's song starts from its beginning whenever the slide, or the song it is on,
  // changes. A slide with songs that all failed lets the one before it go quiet; a slide with
  // none leaves it playing.
  useEffect(() => {
    const engine = engineRef.current
    if (!engine || !enabled || muted) return
    if (target) {
      engine.start(target)
      setLastSong(target)
    } else if (cannotPlay) {
      engine.silence()
    }
  }, [enabled, muted, slideIndex, target, cannotPlay])

  // One song ahead: the next slide that has songs, so its song starts as it appears.
  useEffect(() => {
    const engine = engineRef.current
    if (!engine || !enabled || muted) return
    let ahead: WrappedSongDto | null = null
    for (let index = slideIndex + 1; index < lists.length; index += 1) {
      const songs = lists[index]
      if (songs.length === 0) continue
      const at = playableSong(songs, choices.get(index) ?? starts[index] ?? 0, failed)
      ahead = at === null ? null : songs[at]
      break
    }
    engine.preload(ahead)
  }, [enabled, muted, slideIndex, lists, starts, choices, failed, target])

  const nextSong = useCallback(() => {
    if (slideList.length < 2) return
    const next = nextPlayableSong(slideList, playableIndex ?? startFrom, failed)
    if (next === null || next === playableIndex) return
    setChoices((previous) => new Map(previous).set(slideIndex, next))
    setPaused(false)
  }, [slideList, playableIndex, startFrom, failed, slideIndex])

  const togglePaused = useCallback(() => {
    const engine = engineRef.current
    if (!engine) return
    if (paused) {
      setPaused(false)
      if (!engine.resume() && target) engine.start(target)
    } else {
      engine.pause()
      setPaused(true)
    }
  }, [paused, target])

  const toggleMuted = useCallback(() => {
    const engine = engineRef.current
    if (!engine) return
    if (muted) {
      setMuted(false)
      setPaused(false)
      // The slide's own song starts from the effect above; a slide with none restarts the song
      // it carries.
      if (!target && !cannotPlay && lastSong) engine.start(lastSong)
    } else {
      engine.stopAll()
      setMuted(true)
    }
  }, [muted, target, cannotPlay, lastSong])

  const song = slideList.length > 0 ? (target ?? slideList[startFrom % slideList.length]) : lastSong

  return {
    hasMusic: lists.some((songs) => songs.length > 0),
    song,
    position: slideList.length > 1 && playableIndex !== null ? { index: playableIndex + 1, count: slideList.length } : null,
    cannotPlay,
    paused,
    muted,
    nextSong,
    togglePaused,
    toggleMuted,
  }
}
