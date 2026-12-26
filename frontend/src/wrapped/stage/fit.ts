// How the stage fits a window of any shape (redesign-wrapped-engine design.md D5). The frame is
// 1920 × 1080, scaled to the largest size the window holds whole and centred in it: every word
// stands in it, and breaks where it breaks at any size. The sky, the view and the layer that
// takes the presses cover the window, so they are measured here too, in the frame's px.

export const FRAME_W = 1920
export const FRAME_H = 1080

export interface Fit {
  // CSS px for one px of the frame.
  scale: number
  // The window in the frame's px, and what it has beside and above the frame.
  width: number
  height: number
  ex: number
  ey: number
}

export function fit(width: number, height: number): Fit {
  const scale = Math.min(width / FRAME_W, height / FRAME_H)
  const w = width / scale
  const h = height / scale
  return { scale, width: w, height: h, ex: (w - FRAME_W) / 2, ey: (h - FRAME_H) / 2 }
}

// How many px of the screen one px of the frame is, as it is fitted now.
export let density = 1

// WebKit draws a layer in 3D once, at its own size, and stretches or shrinks that drawing to the size it is
// seen at. The other browsers draw it anew, but put the view together in the frame's px before they scale it.
const drawsOnce = () => navigator.vendor.startsWith('Apple')

// Whether the camera or a piece is on its way, or about to be. Those set 99 s ahead never are.
const moves = (frame: HTMLElement) =>
  frame.getAnimations({ subtree: true }).some((a) => {
    const effect = a.effect as KeyframeEffect
    return a.playState === 'running' && effect.target?.matches('.w-cam, .e, .t') && Number(effect.getTiming().delay) < 90_000
  })

// Keeps `frame` fitted to `root` as the window changes, on a change of screen as well, and says
// so each time. Returns how to stop.
export function keepFitted(root: HTMLElement, frame: HTMLElement, changed: (width: number, height: number, scale: number) => void): () => void {
  // Where a layer is drawn once, the words of a frame scaled up turn soft (measured at twice the size:
  // half the sharpness gone). CSS zoom lays the frame out at the size it is seen in, and the camera's px
  // stay the frame's all the same. Scaled down it is sharp, and zoom would keep small words from going
  // under 9 px.
  const zooms = drawsOnce()
  // Where the view is put together first, `stage.css` can take the frame's scale into it.
  frame.classList.toggle('inside', !zooms)
  let scale = 1
  let zoom = 1
  let waits = 0
  // What moves stays in the zoom it set off in, wherever it should be by now. So a new one waits
  // until nothing moves, and the frame is stretched meanwhile.
  const size = () => {
    clearTimeout(waits)
    const wanted = zooms && scale > 1 ? scale : 1
    if (wanted !== zoom && moves(frame)) waits = window.setTimeout(size, 200)
    else zoom = wanted
    if (zooms) frame.style.zoom = String(zoom)
    frame.style.transform = `scale(${scale / zoom})`
    frame.style.setProperty('--fit', String(scale / zoom))
  }
  const apply = () => {
    const { width, height } = root.getBoundingClientRect()
    if (width < 1 || height < 1) return
    const f = fit(width, height)
    frame.style.width = `${f.width}px`
    frame.style.height = `${f.height}px`
    frame.style.setProperty('--ex', `${f.ex}px`)
    frame.style.setProperty('--ey', `${f.ey}px`)
    scale = f.scale
    density = f.scale * window.devicePixelRatio
    size()
    changed(width, height, f.scale)
  }
  const observer = new ResizeObserver(apply)
  observer.observe(root)
  // A window moved to a denser screen keeps its size.
  let dense: MediaQueryList | null = null
  const watchDensity = () => {
    dense?.removeEventListener('change', watchDensity)
    if (dense) apply()
    dense = window.matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`)
    dense.addEventListener('change', watchDensity)
  }
  watchDensity()
  apply()
  return () => {
    clearTimeout(waits)
    observer.disconnect()
    dense?.removeEventListener('change', watchDensity)
  }
}
