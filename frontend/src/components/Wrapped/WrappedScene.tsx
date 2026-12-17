import { useEffect, useState, type CSSProperties } from 'react'
import { useDisplayPicture } from '../../hooks/useDisplayPicture.ts'
import { usePictureShape } from '../../hooks/useLandscapePicture.ts'
import { SCENE_H, SCENE_W, type Entrance, type PictureNode, type Scene, type SceneNode, type TextNode } from './layout.ts'
import { formatCount } from './slides.ts'
import './WrappedScene.css'

// The DOM renderer (add-year-wrapped design.md D8, D11; make-wrapped-a-full-screen-page design.md
// D6): a slide's scene drawn as a 1920 x 1080 box with every node absolutely placed, then scaled
// to the width the player gives it with `transform: scale(k)`. A text line is its own
// `white-space: pre` span, so a line breaks where the layout broke it at every window size. The
// scene draws its nodes' settled state with entrances and a count-up on top, and no background:
// the player draws that over the whole window (WrappedBackdrop). The canvas renderer (paintScene)
// draws the settled state alone, background included.

const prefersReducedMotion = () => window.matchMedia('(prefers-reduced-motion: reduce)').matches

const COUNT_MS = 1000

function boxStyle(node: SceneNode): CSSProperties {
  return { left: node.x, top: node.y, width: node.w, height: node.h }
}

function entranceProps(enter: Entrance | null): { className: string; style: CSSProperties } {
  if (!enter) return { className: '', style: {} }
  return { className: ` wrapped-scene__enter wrapped-scene__enter--${enter.kind}`, style: { animationDelay: `${enter.delay}ms` } }
}

// A figure that counts up from zero to `to` in a second after its entrance begins, easing out.
// It reads its final value at once under reduced motion, and the box is as wide as the final
// string, so the number only breathes inside it while it counts.
function useCountUp(to: number, delay: number): number {
  const [value, setValue] = useState(() => (prefersReducedMotion() ? to : 0))
  useEffect(() => {
    if (prefersReducedMotion()) return
    let frame = 0
    let start: number | null = null
    const begin = performance.now() + delay
    function step(now: number) {
      start ??= begin
      const progress = Math.min(1, Math.max(0, (now - start) / COUNT_MS))
      setValue(Math.round(to * (1 - Math.pow(1 - progress, 3))))
      if (progress < 1) frame = requestAnimationFrame(step)
    }
    frame = requestAnimationFrame(step)
    return () => cancelAnimationFrame(frame)
  }, [to, delay])
  return value
}

function CountLine({ to, delay }: { to: number; delay: number }) {
  return <>{formatCount(useCountUp(to, delay))}</>
}

function TextView({ node }: { node: TextNode }) {
  const { className, style } = entranceProps(node.enter)
  return (
    <div
      className={`wrapped-scene__node wrapped-scene__text${className}`}
      style={{
        ...boxStyle(node),
        ...style,
        fontWeight: node.weight,
        fontSize: node.size,
        lineHeight: `${node.lineHeight}px`,
        color: node.color,
        textAlign: node.align,
      }}
    >
      {node.lines.map((line, index) => (
        <span key={index} className="wrapped-scene__line">
          {node.count && index === 0 ? <CountLine to={node.count.to} delay={(node.enter?.delay ?? 0) + 120} /> : line}
        </span>
      ))}
    </div>
  )
}

// A picture drawn whole or filling its box by its own shape (a poster fills, anything else is
// drawn whole and centred), over the slide's own colours: the box shows its placeholder only
// while the picture is not there, or when it has none or cannot be loaded.
function PictureView({ node }: { node: PictureNode }) {
  const { displaySrc, onError } = useDisplayPicture(node.src, 'hero')
  const [shapeRef, shape, arrival] = usePictureShape(displaySrc)
  const [failedFor, setFailedFor] = useState<string | null>(null)
  const { className, style } = entranceProps(node.enter)
  const failed = !node.src || failedFor === node.src

  function handleError() {
    if (node.src && displaySrc === node.src) setFailedFor(node.src)
    else onError()
  }

  return (
    <div
      className={`wrapped-scene__node wrapped-scene__picture${className}`}
      style={{ ...boxStyle(node), ...style, borderRadius: node.radius, background: failed || arrival === 'pending' ? node.placeholder : 'transparent' }}
    >
      {!failed && (
        <img
          ref={shapeRef}
          className={`wrapped-scene__art wrapped-scene__art--${shape === 'poster' ? 'cover' : 'contain'}${arrival === 'pending' ? ' wrapped-scene__art--pending' : ''}`}
          src={displaySrc}
          alt={node.alt}
          draggable={false}
          onError={handleError}
        />
      )}
    </div>
  )
}

function NodeView({ node }: { node: SceneNode }) {
  if (node.type === 'text') return <TextView node={node} />
  if (node.type === 'picture') return <PictureView node={node} />
  const { className, style } = entranceProps(node.enter)
  return (
    <div
      aria-hidden="true"
      className={`wrapped-scene__node wrapped-scene__rect${className}`}
      style={{ ...boxStyle(node), ...style, borderRadius: node.radius, background: node.fill }}
    />
  )
}

// One slide of a Wrapped. `width` is the scene's width in CSS pixels; its height is 9/16 of it.
export function WrappedScene({ scene, width }: { scene: Scene; width: number }) {
  return (
    <div className="wrapped-scene" data-slide={scene.key} style={{ width, height: (width * SCENE_H) / SCENE_W }}>
      <div className="wrapped-scene__stage" style={{ width: SCENE_W, height: SCENE_H, transform: `scale(${width / SCENE_W})` }}>
        {scene.nodes.map((node, index) => (
          <NodeView key={index} node={node} />
        ))}
      </div>
    </div>
  )
}
