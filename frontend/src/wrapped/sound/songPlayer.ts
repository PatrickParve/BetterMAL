import { now } from '../engine/curves.ts'
import type { SceneEvent } from '../engine/stage.ts'
import type { Song } from '../stage/stageData.ts'
import { STAYING, songAfter, songAhead, songOf, songPlan, type Music, type SceneSongs } from './songPlan.ts'
import { audioElements, wakeSound } from './wakeSound.ts'

// Plays a Wrapped's songs (redesign-wrapped-engine design.md D8). It follows the engine's scenes,
// asks `songPlan.ts` what each does to the music, and does it on two <audio> elements that take
// turns: one plays while the other fades out, or has the next scene's song on its way. No Web Audio:
// real Safari can report it as running while nothing is heard.

const VOLUME = 0.8
// All in seconds. A scene switches on this long after the press that leads to it, and its song with it.
const SWITCH_ON = 0.55
const FADE = 1.6
// How fast a song that was fading comes back when it plays on after all.
const BACK = 0.4
const LEAVING = 0.25
// How long a scene has been at rest when the next one's song is loaded.
const AHEAD = 2
// How long no volume is touched once a song was let go (`Deck.start`).
const UNTOUCHED = 0.15

// What the bottom line shows: `song` once some of it is `heard`, and whether pressing its name plays
// another one or the same again.
export interface Sound {
  muted: boolean
  song: Song | null
  heard: boolean
  others: boolean
}

export class SongPlayer {
  // Null until the first scene, and in a Wrapped that has no songs at all.
  show: Sound | null = null
  private scenes: SceneSongs[] = []
  private failed = new Set<string>()
  private muted = false
  // The scene that is on, and whether it has come to rest.
  private scene = -1
  private resting = false
  // The deck whose song is the music, heard or still on its way, and the scene that song is of: a
  // scene with no songs goes on with it.
  private on: Deck | null = null
  private of = 0
  // The change a scene brings, while it can still be called off.
  private due = 0
  private ahead = 0
  private listeners = new Set<() => void>()

  open(scenes: readonly { songs: readonly Song[] }[]): void {
    this.scenes = scenes.map(({ songs }) => ({ songs }))
    this.of = 0
    this.tell()
    for (const deck of decks()) {
      // What the last Wrapped left behind.
      if (deck.song) deck.empty()
      deck.audio.addEventListener('ended', this.onEnded)
      deck.audio.addEventListener('error', this.onError)
    }
  }

  // The Wrapped is over: the music goes quickly, and nothing stays on either element.
  close(): void {
    this.callOff()
    clearTimeout(this.ahead)
    for (const deck of decks()) {
      deck.audio.removeEventListener('ended', this.onEnded)
      deck.audio.removeEventListener('error', this.onError)
      if (deck.heard) deck.fade(0, LEAVING, () => deck.empty())
      else deck.empty()
    }
    this.on = null
    this.scene = -1
  }

  listen = (fn: () => void): (() => void) => {
    this.listeners.add(fn)
    return () => this.listeners.delete(fn)
  }

  // What the engine tells, with `StageEngine.apart`.
  follow(event: SceneEvent, scene: number, apart: number): void {
    if (event === 'scene') {
      this.scene = scene
      this.resting = false
      clearTimeout(this.ahead)
      this.turn(apart)
      this.tell()
    } else if (event === 'completed') {
      if (this.due) this.turn(apart)
    } else if (event === 'atRest') {
      this.resting = true
      this.lookAhead(AHEAD)
    } else if (event === 'ended') {
      this.end()
    }
  }

  setMuted(muted: boolean): void {
    this.callOff()
    clearTimeout(this.ahead)
    this.muted = muted
    if (muted) {
      // A song that was still to come is the one to come back to.
      this.of = this.whose()
      for (const deck of decks()) deck.empty()
      this.tell()
      return
    }
    wakeSound()
    this.play(songOf(this.scenes[this.whose()], this.music()))
    if (this.resting) this.lookAhead(AHEAD)
  }

  // The scene's next song, which it keeps from then on.
  another(): void {
    const scene = this.scenes[this.whose()]
    const song = songAfter(scene.songs, this.on?.song?.url ?? null, this.failed)
    // Just muted, the name is still fading away.
    if (this.muted || !song) return
    scene.chosen = song.url
    this.play(song)
    if (this.resting) this.lookAhead(AHEAD)
  }

  // What the press that led to this scene, or completed it, does to the music. Until it is done, the
  // next press can still change it.
  private turn(apart: number): void {
    this.callOff()
    const here = this.scenes[this.scene]
    const plan = songPlan(here, this.music(), apart)
    const song = plan === 'carry on' ? null : plan.song
    // A song loaded ahead for a scene that was passed isn't wanted any more.
    for (const deck of decks()) if (deck !== this.on && !deck.going && deck.song && deck.song.url !== song?.url) deck.empty()
    if (plan === 'carry on') {
      this.of = this.whose()
      this.on?.stay()
      if (this.on?.audio.ended) this.onward()
      return
    }
    if (plan.when === 'now') this.on?.go(FADE)
    else this.on?.stay()
    // The first scene's begins at once: in the press itself, when nothing was waited for.
    if (apart === Infinity) {
      this.play(song)
      return
    }
    // One that isn't loaded yet waits as long as one of a scene I may not stay on: a scene that is
    // passed never asks for its song.
    const loaded = !song || decks().some((deck) => deck.song?.url === song.url && !deck.going)
    const wait = plan.when === 'now' && loaded ? SWITCH_ON : STAYING
    this.due = window.setTimeout(() => this.play(songOf(here, this.music())), wait * 1000)
  }

  private callOff(): void {
    clearTimeout(this.due)
    this.due = 0
  }

  // The screen goes black: the song fades with it, and no other starts or loads.
  private end(): void {
    this.callOff()
    clearTimeout(this.ahead)
    this.resting = false
    this.on?.go(FADE)
  }

  // A song from its beginning, while the one before fades away under it. Null is silence.
  private play(song: Song | null): void {
    this.callOff()
    this.of = this.whose()
    const before = this.on
    // Loaded ahead, still fading out, or the same once more.
    let deck = decks().find((one) => song !== null && one.song?.url === song.url) ?? null
    if (song && !deck) {
      // When nothing is left to hear of the one before, its place will do: the other may have the next
      // scene's song, or one that still fades.
      deck = before?.over ? before : (decks().find((one) => one !== before && !one.going) ?? decks().find((one) => one !== before)!)
      deck.put(song)
    }
    if (before !== deck) before?.go(FADE)
    this.on = deck
    if (deck) this.begin(deck)
    this.tell()
  }

  private begin(deck: Deck): void {
    const { song } = deck
    const wanted = () => deck === this.on && deck.song === song
    deck.fromStart().then(
      () => {
        if (!wanted()) return
        deck.letGo()
        this.tell()
      },
      (error: unknown) => {
        if (!wanted()) return
        const why = error instanceof Error ? error.name : ''
        // Another song came in between, or it was stopped.
        if (why === 'AbortError') return
        if (why === 'NotAllowedError') this.setMuted(true)
        else this.fail(deck)
      },
    )
  }

  // The song after the one that ended or failed. The next scene may have had that one, and not this.
  private onward(): void {
    this.play(songAfter(this.scenes[this.whose()].songs, this.on?.song?.url ?? null, this.failed))
    if (this.resting) this.lookAhead(AHEAD)
  }

  private fail(deck: Deck): void {
    if (!deck.song) return
    this.failed.add(deck.song.url)
    if (deck === this.on && !deck.going && !this.due) {
      this.onward()
      return
    }
    const wasAhead = deck !== this.on && !deck.going
    deck.empty()
    this.tell()
    if (wasAhead && this.resting) this.lookAhead(0)
  }

  private lookAhead(seconds: number): void {
    clearTimeout(this.ahead)
    this.ahead = window.setTimeout(() => {
      const next = this.scenes[this.scene + 1]
      const song = next ? songAhead(next, this.music()) : null
      const deck = decks().find((one) => one !== this.on)!
      if (!song) return
      if (deck.going) this.lookAhead(0.2)
      else if (deck.song?.url !== song.url) deck.put(song)
    }, seconds * 1000)
  }

  // The scene whose songs the mute and the name are about: the one that is on, or when it has none,
  // the one whose music it goes on with.
  private whose(): number {
    return this.scenes[this.scene].songs.length > 0 ? this.scene : this.of
  }

  private music(): Music {
    return { playing: this.on?.song?.url ?? null, failed: this.failed, muted: this.muted }
  }

  private onEnded = (e: Event): void => {
    if (this.on?.audio === e.target && this.on?.song && !this.on.going && !this.due) this.onward()
  }

  private onError = (e: Event): void => {
    const deck = decks().find((one) => one.audio === e.target)!
    // Not one about a song whose place another has taken since.
    if (deck.audio.error) this.fail(deck)
  }

  private tell(): void {
    if (this.scene < 0 || !this.scenes.some(({ songs }) => songs.length > 0)) {
      this.show = null
    } else {
      const song = this.on?.song ?? null
      const after = song && songAfter(this.scenes[this.whose()].songs, song.url, this.failed)
      this.show = { muted: this.muted, song, heard: this.on?.heard ?? false, others: after?.url !== song?.url }
    }
    for (const fn of this.listeners) fn()
  }
}

// One of the two elements, with what is on it.
class Deck {
  readonly audio: HTMLAudioElement
  song: Song | null = null
  // Some of its song was heard.
  heard = false
  // Its song is fading out for good, unless it is told to stay.
  going = false
  // Settles when enough of its song is there, or with what is wrong with it.
  private ready = Promise.resolve()
  private frame = 0
  private last = 0

  constructor(audio: HTMLAudioElement) {
    this.audio = audio
  }

  // Nothing is left to hear of its song, or nothing was heard yet.
  get over(): boolean {
    return !this.heard || this.audio.ended || this.audio.error !== null
  }

  // A song, on its way from the network.
  put(song: Song): void {
    this.holdStill()
    this.song = song
    this.heard = this.going = false
    this.audio.src = song.url
    this.audio.volume = VOLUME
    this.start()
  }

  empty(): void {
    this.holdStill()
    this.song = null
    this.heard = this.going = false
    this.audio.pause()
    // This also drops what is still being downloaded.
    this.audio.removeAttribute('src')
    this.audio.load()
  }

  // Done when it can be let go.
  fromStart(): Promise<void> {
    this.holdStill()
    this.going = false
    this.audio.volume = VOLUME
    if (this.audio.currentTime > 0) this.audio.currentTime = 0
    if (this.audio.paused) this.start()
    return this.ready
  }

  letGo(): void {
    this.audio.playbackRate = 1
    this.heard = true
    letGoAt = now()
  }

  // WebKit holds the whole page up for a tenth of a second when a song starts, in the middle of the
  // flight to its scene. It doesn't when one that plays at speed 0 gets its speed, as long as nothing
  // changes the other's volume just then.
  private start(): void {
    this.audio.playbackRate = 0
    this.ready = this.audio.play()
    // Whoever begins it hears of it.
    this.ready.catch(() => {})
  }

  go(seconds: number): void {
    if (this.going) return
    if (this.over) {
      this.empty()
      return
    }
    this.going = true
    this.fade(0, seconds, () => this.empty())
  }

  stay(): void {
    if (!this.going) return
    this.going = false
    this.fade(VOLUME, BACK)
  }

  fade(to: number, seconds: number, then?: () => void): void {
    this.holdStill()
    const from = this.audio.volume
    const start = now()
    const end = () => {
      this.holdStill()
      this.audio.volume = to
      then?.()
    }
    const step = () => {
      const part = (now() - start) / seconds
      if (part >= 1) {
        end()
        return
      }
      if (now() - letGoAt > UNTOUCHED) this.audio.volume = from + (to - from) * part
      this.frame = requestAnimationFrame(step)
    }
    step()
    // A window nobody sees draws no frames.
    this.last = window.setTimeout(end, seconds * 1000 + 100)
  }

  private holdStill(): void {
    cancelAnimationFrame(this.frame)
    clearTimeout(this.last)
  }
}

// When a song was let go last, on either.
let letGoAt = -Infinity
// They belong to the elements, not to one Wrapped: one that is left still fades while the next opens.
let both: Deck[] | null = null
const decks = (): Deck[] => (both ??= audioElements().map((audio) => new Deck(audio)))
