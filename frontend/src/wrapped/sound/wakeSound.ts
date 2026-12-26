// The two <audio> elements a Wrapped's songs play on, and how a press wakes them
// (redesign-wrapped-engine design.md D4, D8). Safari lets an element play by itself only after a
// press has played something on that very element. So the press that starts a Wrapped plays silence
// on both, and they are kept for as long as the app is open: it may have come on another page.
// Whatever starts a Wrapped brings this module along, so it knows nothing of the stage.

let elements: [HTMLAudioElement, HTMLAudioElement] | null = null

export function audioElements(): [HTMLAudioElement, HTMLAudioElement] {
  elements ??= [new Audio(), new Audio()]
  return elements
}

// To be called in the press itself, with nothing awaited before it: on pointer down and again on
// click, since in Safari a press can stop counting between the two.
export function wakeSound(): void {
  for (const element of audioElements()) {
    const src = element.getAttribute('src')
    // One with a song on it is awake.
    if (src && src !== SILENCE) continue
    if (!src) element.src = SILENCE
    // To be told to play is what wakes it. It stays at speed 0 and is paused at once: the first real
    // sound of a page would hold it up for a quarter of a second in WebKit (`Deck.start`).
    element.playbackRate = 0
    // Refused, the next press tries again, and a song that is refused says so itself.
    element.play().catch(() => {})
    element.pause()
  }
}

// A tenth of a second of silence, as a WAV file: 8 kHz, one channel, 8 bits.
const SILENCE = silence(800)

function silence(samples: number): string {
  const number = (value: number, bytes: number) => String.fromCharCode(...Array.from({ length: bytes }, (_, i) => (value >> (8 * i)) & 255))
  const format = number(16, 4) + number(1, 2) + number(1, 2) + number(8000, 4) + number(8000, 4) + number(1, 2) + number(8, 2)
  return `data:audio/wav;base64,${btoa(`RIFF${number(36 + samples, 4)}WAVEfmt ${format}data${number(samples, 4)}${'\x80'.repeat(samples)}`)}`
}
