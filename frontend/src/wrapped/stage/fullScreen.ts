import type { MouseEvent } from 'react'
import { wakeSound } from '../sound/wakeSound.ts'

// The full screen a Wrapped plays in, the press that starts one from another page, and the ways out
// (redesign-wrapped-engine design.md D4). Whatever starts a Wrapped brings this module along, so it
// knows nothing of the stage.

// What the Wrapped that is open has of the full screen. One that was left has none, also when what it
// asked for comes only then; and browsers take a moment to leave it, so its end may be told to the next.
let fullScreen: 'none' | 'asked for' | 'on' = 'none'
// Leaves the Wrapped that is open, if one is.
let leaveOpen: (() => void) | null = null

// To be called in the press itself, on a click or a key, once the sound was woken: asking can use the
// press up. It is the document that fills the screen, since it outlives the page the press was on.
// Refused, or where there is no such thing, the Wrapped plays in the window. So does one started while
// a browser is still busy ending the last one's full screen: that end could take this one's with it.
export function askForFullScreen(): void {
  if (fullScreen === 'none' && document.fullscreenElement) return
  fullScreen = 'asked for'
  document.documentElement.requestFullscreen?.({ navigationUI: 'hide' }).then(
    () => {
      if (fullScreen === 'none') giveBack()
      else fullScreen = 'on'
    },
    () => {},
  )
}

// Gives back what a Wrapped that was left still has, unless the next one has it by now.
function giveBack(): void {
  if (fullScreen === 'none' && document.fullscreenElement) document.exitFullscreen().catch(() => {})
}

// Calls `leave` when a Wrapped is to end: its full screen was left, in whatever way, or Escape pressed
// in the window. Browsers keep the Escape that leaves the full screen to themselves. And when Chrome's
// window is taken out of it, not the page, Chrome says so only by the display mode. What comes twice
// is no harm, since `leave` acts once. Returns how to stop, for when the Wrapped is over: the full
// screen goes with it.
export function watchWaysOut(leave: () => void): () => void {
  leaveOpen = leave
  let settling = 0
  const filled = matchMedia('(display-mode: fullscreen)')
  const onChange = () => {
    if (!document.fullscreenElement && fullScreen === 'on') leave()
  }
  const onMode = () => {
    if (filled.matches || fullScreen !== 'on') return
    // The window takes most of a second to leave. If the page gives the full screen back during that
    // time, Chrome never finishes, and the page can't end the next one either.
    settling = 2000
    leave()
  }
  const onKey = (e: KeyboardEvent) => {
    if (e.key === 'Escape') leave()
  }
  document.addEventListener('fullscreenchange', onChange)
  filled.addEventListener('change', onMode)
  document.addEventListener('keydown', onKey)
  return () => {
    document.removeEventListener('fullscreenchange', onChange)
    filled.removeEventListener('change', onMode)
    document.removeEventListener('keydown', onKey)
    leaveOpen = null
    // Not at once: in development React ends every effect and begins it again.
    queueMicrotask(() => {
      if (leaveOpen) return
      fullScreen = 'none'
      setTimeout(giveBack, settling)
    })
  }
}

// The end of a Wrapped, once all is black: it is left as Escape leaves it. Its full screen goes first, so
// that what shrinks to the window is black, and the end of that calls `leave` as ever. A browser that says
// nothing of it within a second isn't waited for.
export function endWrapped(): void {
  const leave = leaveOpen
  if (!leave) return
  if (fullScreen !== 'on' || !document.fullscreenElement) {
    leave()
    return
  }
  document.exitFullscreen().catch(() => {})
  setTimeout(leave, 1000)
}

// When the press came that starts the Wrapped it opens, in seconds, until that page is there. Not kept
// in the history: an entry there survives a reload, and a reload has no press to give the browser.
let pressedAt: number | null = null

// The page reads it while it is drawn, which can happen more than once, and forgets it once it is
// there: Back, Forward and a reload wait on the start screen.
export const startingPress = (): number | null => pressedAt
export const forgetStartingPress = (): void => {
  pressedAt = null
}

// What a link to a Wrapped does when its press is to start it. One that opens it in another tab or
// window starts nothing here.
export const startsWrapped = {
  onPointerDown: (e: MouseEvent) => {
    if (opensHere(e)) wakeSound()
  },
  onClick: (e: MouseEvent) => {
    if (!opensHere(e)) return
    const at = e.timeStamp / 1000
    // The second of a double click, before the first has led anywhere.
    if (pressedAt !== null && at - pressedAt < 0.4) {
      e.preventDefault()
      return
    }
    wakeSound()
    askForFullScreen()
    pressedAt = at
  },
}

const opensHere = (e: MouseEvent) => e.button === 0 && !(e.metaKey || e.ctrlKey || e.shiftKey || e.altKey)
