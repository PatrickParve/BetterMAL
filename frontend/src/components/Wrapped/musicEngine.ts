import type { WrappedSongDto } from '../../api/types.ts'
import { songKey } from './music.ts'

// The Wrapped's two <audio> elements and the rules for playing a song on them
// (add-year-wrapped design.md D16). Plain DOM, no React: useWrappedMusic decides which song
// should play and this plays it. Nothing uses Web Audio, so Safari's stopped clock cannot
// silence the show, and every song comes straight from AnimeThemes' audio host.
//
// The two elements are made once for the page and shared, because the press that opens a
// Wrapped has to unlock them (`unlockWrappedMusic`) before the player, and so the hook,
// exists. One is the *current* element and plays; the other is the *spare*, which preloads
// the coming song, or is fading out and being cleared.

// The volume a song plays at, and how long a song fades in and the one before it fades out.
export const MUSIC_VOLUME = 0.8
export const FADE_MS = 250
const FADE_STEP_MS = 25

// A silent WAV of a tenth of a second, made in code so there is no file to host: 8 kHz, 8-bit
// mono, every sample the middle value.
function makeSilentWavUrl(): string {
  const samples = 800
  const bytes = new Uint8Array(44 + samples)
  const view = new DataView(bytes.buffer)
  const text = (offset: number, value: string) => {
    for (let i = 0; i < value.length; i += 1) bytes[offset + i] = value.charCodeAt(i)
  }
  text(0, 'RIFF')
  view.setUint32(4, 36 + samples, true)
  text(8, 'WAVE')
  text(12, 'fmt ')
  view.setUint32(16, 16, true)
  view.setUint16(20, 1, true)
  view.setUint16(22, 1, true)
  view.setUint32(24, 8000, true)
  view.setUint32(28, 8000, true)
  view.setUint16(32, 1, true)
  view.setUint16(34, 8, true)
  text(36, 'data')
  view.setUint32(40, samples, true)
  bytes.fill(128, 44)
  let binary = ''
  bytes.forEach((byte) => {
    binary += String.fromCharCode(byte)
  })
  return `data:audio/wav;base64,${btoa(binary)}`
}

let sharedElements: [HTMLAudioElement, HTMLAudioElement] | null = null
let silentWavUrl: string | null = null
let unlocked = false

export function wrappedAudioElements(): [HTMLAudioElement, HTMLAudioElement] {
  if (!sharedElements) {
    sharedElements = [new Audio(), new Audio()]
    for (const element of sharedElements) element.preload = 'auto'
  }
  return sharedElements
}

// Called by every control that opens a Wrapped, in its press, before the player mounts, and
// from a `pointerdown` capture listener as well as `click`: Safari's activation can lapse
// between the two on a first press. It plays the silent WAV on both elements and pauses them
// again, so a later `play()` on the same elements is allowed without another press. Once an
// attempt has worked, it does nothing.
export function unlockWrappedMusic(): void {
  if (unlocked) return
  silentWavUrl ??= makeSilentWavUrl()
  const wav = silentWavUrl
  for (const element of wrappedAudioElements()) {
    // An element a song is on is already allowed: leave it alone.
    if (element.getAttribute('src')) continue
    element.src = wav
    const attempt = element.play()
    attempt
      ?.then(() => {
        // Pause only the silent file: a song may have taken the element since.
        if (element.getAttribute('src') === wav) element.pause()
        unlocked = true
      })
      .catch(() => {
        // Refused or interrupted: the next press tries again, and a refusal while a song
        // starts is the music player's own paused state.
      })
  }
}

type Slot = {
  element: HTMLAudioElement
  // The song this element holds, or null when it holds nothing.
  song: WrappedSongDto | null
  // True while the element fades out before it is cleared.
  fadingOut: boolean
  // A song to preload once a fade-out has cleared the element.
  pending: WrappedSongDto | null
  fadeTimer: ReturnType<typeof setTimeout> | null
}

export type MusicEngineEvents = {
  // The current song ran to its end.
  onEnded: (song: WrappedSongDto) => void
  // A song could not be loaded or played, current or preloaded.
  onFailed: (song: WrappedSongDto) => void
  // The browser refused to start the current song without a press.
  onRefused: (song: WrappedSongDto) => void
}

export class WrappedMusicEngine {
  private readonly slots: [Slot, Slot]
  private current = 0
  private readonly canFade: boolean
  private disposed = false
  private readonly events: MusicEngineEvents

  constructor(events: MusicEngineEvents) {
    this.events = events
    const [a, b] = wrappedAudioElements()
    this.slots = [this.makeSlot(a), this.makeSlot(b)]
    // iOS ignores `volume`: there the switch from one song to the next is a plain cut.
    const probe = this.slots[0].element
    const before = probe.volume
    probe.volume = 0.5
    this.canFade = probe.volume === 0.5
    probe.volume = before
  }

  private makeSlot(element: HTMLAudioElement): Slot {
    const slot: Slot = { element, song: null, fadingOut: false, pending: null, fadeTimer: null }
    element.addEventListener('ended', this.handleEnded)
    element.addEventListener('error', this.handleError)
    return slot
  }

  private slotOf(element: EventTarget | null): Slot | undefined {
    return this.slots.find((slot) => slot.element === element)
  }

  private handleEnded = (event: Event) => {
    const slot = this.slotOf(event.target)
    if (this.disposed || !slot?.song || slot.fadingOut || slot !== this.slots[this.current]) return
    this.events.onEnded(slot.song)
  }

  private handleError = (event: Event) => {
    const slot = this.slotOf(event.target)
    if (this.disposed || !slot?.song || slot.fadingOut) return
    this.events.onFailed(slot.song)
  }

  private cancelFade(slot: Slot) {
    if (slot.fadeTimer !== null) clearTimeout(slot.fadeTimer)
    slot.fadeTimer = null
  }

  private fadeTo(slot: Slot, target: number, done?: () => void) {
    this.cancelFade(slot)
    if (!this.canFade) {
      slot.element.volume = target
      done?.()
      return
    }
    const from = slot.element.volume
    const startedAt = performance.now()
    const step = () => {
      const progress = Math.min(1, (performance.now() - startedAt) / FADE_MS)
      slot.element.volume = Math.min(1, Math.max(0, from + (target - from) * progress))
      if (progress < 1) {
        slot.fadeTimer = setTimeout(step, FADE_STEP_MS)
      } else {
        slot.fadeTimer = null
        done?.()
      }
    }
    step()
  }

  // Stops an element and lets go of its file, so no download lingers: a cleared `src`, and a
  // `load()` that drops the request.
  private clear(slot: Slot) {
    this.cancelFade(slot)
    slot.element.pause()
    slot.element.removeAttribute('src')
    slot.element.load()
    slot.song = null
    slot.fadingOut = false
    const pending = slot.pending
    slot.pending = null
    if (pending && !this.disposed) this.load(slot, pending)
  }

  private load(slot: Slot, song: WrappedSongDto) {
    slot.song = song
    slot.element.preload = 'auto'
    slot.element.src = song.audioUrl
    slot.element.load()
  }

  private begin(slot: Slot, song: WrappedSongDto) {
    const attempt = slot.element.play()
    attempt?.catch((error: unknown) => {
      if (this.disposed || slot.song !== song || slot !== this.slots[this.current]) return
      const name = error instanceof Error ? error.name : ''
      // An interrupted play (a pause or a new source) is not a failure.
      if (name === 'AbortError') return
      if (name === 'NotAllowedError') this.events.onRefused(song)
      else this.events.onFailed(song)
    })
  }

  // Plays `song` from its beginning, and stops the one before it. The song already on the
  // spare element (preloaded) is used; anything else on it is dropped. The same song as the one
  // playing starts over on the same element.
  start(song: WrappedSongDto) {
    if (this.disposed) return
    const playing = this.slots[this.current]
    if (playing.song && songKey(playing.song) === songKey(song) && !playing.fadingOut) {
      this.cancelFade(playing)
      playing.element.currentTime = 0
      playing.element.volume = this.canFade ? 0 : MUSIC_VOLUME
      this.begin(playing, song)
      this.fadeTo(playing, MUSIC_VOLUME)
      return
    }
    const spareIndex = 1 - this.current
    const spare = this.slots[spareIndex]
    spare.pending = null
    if (!(spare.song && songKey(spare.song) === songKey(song) && !spare.fadingOut)) {
      this.clear(spare)
      this.load(spare, song)
    }
    this.current = spareIndex
    spare.element.currentTime = 0
    spare.element.volume = this.canFade ? 0 : MUSIC_VOLUME
    this.begin(spare, song)
    this.fadeTo(spare, MUSIC_VOLUME)
    if (playing.song) this.fadeOutAndClear(playing)
  }

  private fadeOutAndClear(slot: Slot) {
    slot.fadingOut = true
    this.fadeTo(slot, 0, () => this.clear(slot))
  }

  // Loads the coming slide's song on the spare element, ahead of its slide, or drops what
  // the spare holds when there is none. One song at a time: asking for another cancels the
  // load of the first.
  preload(song: WrappedSongDto | null) {
    if (this.disposed) return
    const spare = this.slots[1 - this.current]
    if (spare.fadingOut) {
      spare.pending = song
      return
    }
    if (!song) {
      if (spare.song) this.clear(spare)
      return
    }
    if (spare.song && songKey(spare.song) === songKey(song)) return
    this.clear(spare)
    this.load(spare, song)
  }

  // Pauses the song playing, keeping its place.
  pause() {
    const playing = this.slots[this.current]
    this.cancelFade(playing)
    playing.element.pause()
  }

  // Plays the song on from where it stopped. False when no song is loaded.
  resume(): boolean {
    const playing = this.slots[this.current]
    if (!playing.song || playing.fadingOut) return false
    playing.element.volume = MUSIC_VOLUME
    this.begin(playing, playing.song)
    return true
  }

  // Plays the current song again from its beginning.
  restart(): boolean {
    const playing = this.slots[this.current]
    if (!playing.song || playing.fadingOut) return false
    playing.element.currentTime = 0
    playing.element.volume = MUSIC_VOLUME
    this.begin(playing, playing.song)
    return true
  }

  // Lets the song playing fade out and go, with nothing to take its place.
  silence() {
    const playing = this.slots[this.current]
    if (playing.song && !playing.fadingOut) this.fadeOutAndClear(playing)
  }

  // Stops both elements and lets go of every file: muting, closing the player, leaving the page.
  stopAll() {
    for (const slot of this.slots) {
      slot.pending = null
      this.clear(slot)
    }
  }

  dispose() {
    this.stopAll()
    this.disposed = true
    for (const slot of this.slots) {
      slot.element.removeEventListener('ended', this.handleEnded)
      slot.element.removeEventListener('error', this.handleError)
    }
  }
}
