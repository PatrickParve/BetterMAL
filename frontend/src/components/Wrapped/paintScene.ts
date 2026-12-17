import { pictureShapeOf } from '../../hooks/useLandscapePicture.ts'
import { displayPictureUrl } from '../../utils/anime.ts'
import {
  SCENE_H,
  SCENE_W,
  fontOf,
  glowGeometry,
  gradientLine,
  scenePictureSources,
  type Measure,
  type PictureNode,
  type RectNode,
  type Scene,
  type TextNode,
} from './layout.ts'

// The canvas renderer (add-year-wrapped design.md D8, D9; make-wrapped-a-full-screen-page
// design.md D6, D10): it draws a scene's settled state onto a 1920 x 1080 canvas, which is what
// Save image downloads. It draws the same lines in the same boxes as the DOM scene
// (WrappedScene) because both read one scene, and it never reads the DOM, a theme or the player.
// The background is drawn at rest, as the page draws it before its glow starts to drift.

// Text on a canvas is set the way the DOM scene sets it. Chrome's canvas, left at its default
// text rendering, does not kern a period against the space after it ("1. Title"), where the DOM
// does, so a line came out a little wider (2.7 px for each ". " at 46 px) in the image than on
// the scene. `geometricPrecision` shapes the whole line as the DOM does and the two agree.
// Browsers that do not know the property ignore it, and WebKit agrees without it.
function matchDomText(context: CanvasRenderingContext2D) {
  context.textRendering = 'geometricPrecision'
}

// The browser's own text measurer: a canvas 2D context's `measureText` set to the font the
// scene names, which is the font string the DOM scene sets, so a line the layout breaks to
// fit is a line the scene draws to fit.
export function createCanvasMeasure(): Measure {
  const context = document.createElement('canvas').getContext('2d')
  if (!context) throw new Error('The browser has no canvas to measure text with.')
  matchDomText(context)
  return (text, font) => {
    context.font = font
    return context.measureText(text).width
  }
}

const PICTURE_TIMEOUT_MS = 15_000

// One picture for the image, or null when it cannot be had (and the placeholder is drawn
// instead). It is fetched afresh, in CORS mode, and never from the cache: the scene's own
// <img> loaded the same picture without CORS, and Chrome would otherwise answer this request
// from that copy, which on TMDB's CDN (it sends `Access-Control-Allow-Origin` only to a
// request that carries an `Origin`) holds no such header and makes the canvas refuse it. It
// asks for the rendition the scene shows, then once more for the original, as the scene does.
export async function loadBitmap(src: string): Promise<ImageBitmap | null> {
  const urls = [...new Set([displayPictureUrl(src, 'hero'), src])]
  for (const url of urls) {
    const controller = new AbortController()
    const timer = setTimeout(() => controller.abort(), PICTURE_TIMEOUT_MS)
    try {
      const response = await fetch(url, { mode: 'cors', cache: 'no-store', signal: controller.signal })
      if (!response.ok) continue
      return await createImageBitmap(await response.blob())
    } catch {
      // Refused, unreachable, not a picture, or too slow: try the next address.
    } finally {
      clearTimeout(timer)
    }
  }
  return null
}

function roundedRect(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, radius: number) {
  const r = Math.min(radius, w / 2, h / 2)
  ctx.beginPath()
  ctx.moveTo(x + r, y)
  ctx.arcTo(x + w, y, x + w, y + h, r)
  ctx.arcTo(x + w, y + h, x, y + h, r)
  ctx.arcTo(x, y + h, x, y, r)
  ctx.arcTo(x, y, x + w, y, r)
  ctx.closePath()
}

function paintBackground(ctx: CanvasRenderingContext2D, scene: Scene) {
  const bg = scene.background
  ctx.fillStyle = bg.base
  ctx.fillRect(0, 0, SCENE_W, SCENE_H)

  const line = gradientLine(SCENE_W, SCENE_H, bg.angle)
  const linear = ctx.createLinearGradient(line.x0, line.y0, line.x1, line.y1)
  linear.addColorStop(0, bg.from)
  linear.addColorStop(1, bg.to)
  ctx.fillStyle = linear
  ctx.fillRect(0, 0, SCENE_W, SCENE_H)

  const [r, g, b] = bg.glow
  const glow = glowGeometry(bg, SCENE_W, SCENE_H)
  const radial = ctx.createRadialGradient(glow.x, glow.y, 0, glow.x, glow.y, glow.radius)
  radial.addColorStop(0, `rgba(${r}, ${g}, ${b}, ${bg.glowAlpha})`)
  radial.addColorStop(1, `rgba(${r}, ${g}, ${b}, 0)`)
  ctx.fillStyle = radial
  ctx.fillRect(0, 0, SCENE_W, SCENE_H)
}

function paintRect(ctx: CanvasRenderingContext2D, node: RectNode) {
  roundedRect(ctx, node.x, node.y, node.w, node.h, node.radius)
  ctx.fillStyle = node.fill
  ctx.fill()
}

// Where a picture of `ratio` goes in its box: a poster fills the box, cropped at its
// edges, and any other shape is drawn whole, centred and as large as the box allows. The
// DOM scene chooses `object-fit` by the same rule (`pictureShapeOf`).
export function pictureFit(ratio: number, box: { w: number; h: number }): { fit: 'cover' | 'contain'; w: number; h: number } {
  const fit = pictureShapeOf(ratio) === 'poster' ? 'cover' : 'contain'
  const boxRatio = box.w / box.h
  const wider = ratio > boxRatio
  if ((fit === 'cover') === wider) return { fit, w: box.h * ratio, h: box.h }
  return { fit, w: box.w, h: box.w / ratio }
}

function paintPicture(ctx: CanvasRenderingContext2D, node: PictureNode, bitmap: ImageBitmap | null | undefined) {
  if (!bitmap) {
    roundedRect(ctx, node.x, node.y, node.w, node.h, node.radius)
    ctx.fillStyle = node.placeholder
    ctx.fill()
    return
  }
  const size = pictureFit(bitmap.width / bitmap.height, node)
  ctx.save()
  roundedRect(ctx, node.x, node.y, node.w, node.h, node.radius)
  ctx.clip()
  ctx.imageSmoothingEnabled = true
  ctx.imageSmoothingQuality = 'high'
  ctx.drawImage(bitmap, node.x + (node.w - size.w) / 2, node.y + (node.h - size.h) / 2, size.w, size.h)
  ctx.restore()
}

// Where the DOM puts a line's baseline, found by asking it: a hidden line box of the same font
// and line height with a zero-height inline-block sitting on its baseline. The canvas only
// reports rounded font metrics, and engines round a line box's half-leading differently (Chrome
// floors it, WebKit works from unrounded metrics and then draws on whole pixels), so a formula
// puts some lines a pixel from where the scene has them. One probe per font, kept.
const baselines = new Map<string, number | null>()
function domBaseline(weight: number, size: number, lineHeight: number): number | null {
  const key = `${weight} ${size} ${lineHeight}`
  const known = baselines.get(key)
  if (known !== undefined) return known
  let found: number | null = null
  if (typeof document !== 'undefined' && document.body) {
    const line = document.createElement('div')
    line.style.cssText = `position:absolute;left:-9999px;top:0;visibility:hidden;white-space:pre;font:${fontOf(weight, size)};line-height:${lineHeight}px;letter-spacing:normal`
    line.textContent = 'Hxg'
    const mark = document.createElement('span')
    mark.style.cssText = 'display:inline-block;width:0;height:0;vertical-align:baseline'
    line.appendChild(mark)
    document.body.appendChild(line)
    const top = mark.getBoundingClientRect().top - line.getBoundingClientRect().top
    line.remove()
    if (Number.isFinite(top) && top > 0) found = Math.round(top)
  }
  baselines.set(key, found)
  return found
}

// Each line sits on the baseline the DOM scene gives it. Without a DOM to ask, the baseline
// reproduces CSS's half-leading: a line box of `lineHeight` holds the font's ascent and descent
// in the middle, so it sits at `top + (lineHeight - (ascent + descent)) / 2 + ascent`.
function paintText(ctx: CanvasRenderingContext2D, node: TextNode) {
  if (node.lines.length === 0) return
  matchDomText(ctx)
  ctx.font = fontOf(node.weight, node.size)
  ctx.fillStyle = node.color
  ctx.textBaseline = 'alphabetic'
  ctx.textAlign = node.align
  const metrics = ctx.measureText(node.lines[0])
  const ascent = metrics.fontBoundingBoxAscent ?? node.size * 0.95
  const descent = metrics.fontBoundingBoxDescent ?? node.size * 0.25
  const offset = domBaseline(node.weight, node.size, node.lineHeight) ?? (node.lineHeight - (ascent + descent)) / 2 + ascent
  const x = node.align === 'left' ? node.x : node.align === 'center' ? node.x + node.w / 2 : node.x + node.w
  node.lines.forEach((line, index) => ctx.fillText(line, x, node.y + index * node.lineHeight + offset))
}

// A scene's settled state onto `ctx`, over a 1920 x 1080 area. `bitmaps` holds each
// picture's bitmap by its source; a missing or null one is drawn as the placeholder.
export function paintScene(ctx: CanvasRenderingContext2D, scene: Scene, bitmaps: Map<string, ImageBitmap | null>) {
  paintBackground(ctx, scene)
  for (const node of scene.nodes) {
    if (node.type === 'rect') paintRect(ctx, node)
    else if (node.type === 'picture') paintPicture(ctx, node, node.src ? bitmaps.get(node.src) : null)
    else paintText(ctx, node)
  }
}

// The image of a scene: its pictures fetched (each once, all at once), then painted. A
// picture that cannot be read is the placeholder, never a failure.
export async function renderSceneToCanvas(scene: Scene, load: (src: string) => Promise<ImageBitmap | null> = loadBitmap): Promise<HTMLCanvasElement> {
  const entries = await Promise.all(scenePictureSources(scene).map(async (src) => [src, await load(src)] as const))
  const canvas = document.createElement('canvas')
  canvas.width = SCENE_W
  canvas.height = SCENE_H
  const ctx = canvas.getContext('2d')
  if (!ctx) throw new Error('The browser could not make an image.')
  paintScene(ctx, scene, new Map(entries))
  for (const [, bitmap] of entries) bitmap?.close()
  return canvas
}
