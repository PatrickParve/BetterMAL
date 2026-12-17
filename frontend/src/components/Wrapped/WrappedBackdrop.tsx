import { useEffect, useState, type CSSProperties } from 'react'
import { glowGeometry, type SceneBackground } from './layout.ts'
import './WrappedBackdrop.css'

// The slide's colours over the whole window (make-wrapped-a-full-screen-page design.md D6): the
// gradient over the base, and the glow over those in a layer of its own that drifts slowly. It
// is the player's and not the scene's, so it reaches every edge in a window of any shape; the
// image draws the same layers over 1920 x 1080 with the glow at rest, which is where this
// glow's animation starts. A new slide's background fades in over the one before it, since with
// the whole window changing colour a hard cut is a flash.

// How long a new background takes to fade in, and how far past the window the glow's layer reaches
// on each side, as a share of the window, so that the drift never shows its edge.
export const BACKDROP_FADE_MS = 300
const GLOW_OVERHANG = 0.2

type Layer = { id: number; background: SceneBackground }

function gradientCss(bg: SceneBackground): string {
  return `linear-gradient(${bg.angle}deg, ${bg.from}, ${bg.to}), ${bg.base}`
}

// The glow as CSS, in the pixels of its own layer, which starts `GLOW_OVERHANG` of the window
// above and to the left of the window.
function glowCss(bg: SceneBackground, width: number, height: number): string {
  const [r, g, b] = bg.glow
  const glow = glowGeometry(bg, width, height)
  const x = glow.x + width * GLOW_OVERHANG
  const y = glow.y + height * GLOW_OVERHANG
  return `radial-gradient(circle ${glow.radius}px at ${x}px ${y}px, rgba(${r}, ${g}, ${b}, ${bg.glowAlpha}), rgba(${r}, ${g}, ${b}, 0))`
}

export function WrappedBackdrop({ slideKey, background, width, height }: { slideKey: string; background: SceneBackground; width: number; height: number }) {
  // The backgrounds on screen, oldest first: the current slide's on top, and the ones it is
  // fading in over under it until the fade is done.
  const [layers, setLayers] = useState<Layer[]>(() => [{ id: 0, background }])
  const [shownKey, setShownKey] = useState(slideKey)
  if (shownKey !== slideKey) {
    setShownKey(slideKey)
    setLayers((previous) => [...previous, { id: previous[previous.length - 1].id + 1, background }])
  }

  useEffect(() => {
    if (layers.length < 2) return
    const timer = setTimeout(() => setLayers((previous) => previous.slice(-1)), BACKDROP_FADE_MS + 60)
    return () => clearTimeout(timer)
  }, [layers])

  const overhang = `${GLOW_OVERHANG * 100}%`
  const glowBox: CSSProperties = { left: `-${overhang}`, top: `-${overhang}`, width: `${(1 + 2 * GLOW_OVERHANG) * 100}%`, height: `${(1 + 2 * GLOW_OVERHANG) * 100}%` }

  return (
    <div className="wrapped-backdrop" aria-hidden="true">
      {layers.map((layer, index) => (
        <div key={layer.id} className={index === 0 ? 'wrapped-backdrop__layer' : 'wrapped-backdrop__layer wrapped-backdrop__layer--in'} style={{ background: gradientCss(layer.background) }}>
          <div className="wrapped-backdrop__glow" style={{ ...glowBox, background: glowCss(layer.background, width, height) }} />
        </div>
      ))}
    </div>
  )
}
