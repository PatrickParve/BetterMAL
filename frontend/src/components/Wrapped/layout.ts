import { formatCount, type WrappedPicture, type WrappedSlide } from './slides.ts'
import { paintFor, type SlidePaint } from './palette.ts'
import { wrappedSignature } from '../../utils/wrapped.ts'

// One scene per slide (add-year-wrapped design.md D8): a background and a list of positioned
// nodes on a fixed 1080 x 1920 grid. It is what makes "the image shows what the card shows"
// hold: lines are broken and clamped here, once, so the DOM renderer (WrappedCard) and the
// canvas renderer (paintScene) draw the same lines in the same places and differ only in how
// they rasterise them. Pure but for `measure`, the text-width function a canvas 2D context
// provides in the browser and a fake provides in a Node check.

export const CARD_W = 1080
export const CARD_H = 1920

// Both renderers set this family. Text is the app's system font, as everywhere else.
export const FONT_FAMILY = 'system-ui, sans-serif'

// What `measure` reads a width with: a CSS font shorthand, without a line height.
export function fontOf(weight: number, size: number): string {
  return `${weight} ${size}px ${FONT_FAMILY}`
}

export type Measure = (text: string, font: string) => number

export type Entrance = { kind: 'rise' | 'fade' | 'pop'; delay: number }

type NodeBase = { x: number; y: number; w: number; h: number; enter: Entrance | null }

export type RectNode = NodeBase & { type: 'rect'; radius: number; fill: string }

// `lines` are already broken. `count` marks the node as a figure that counts up to `to`
// in the card and reads `lines[0]` once settled.
export type TextNode = NodeBase & {
  type: 'text'
  lines: string[]
  weight: number
  size: number
  lineHeight: number
  color: string
  align: 'left' | 'center' | 'right'
  count: { to: number } | null
}

// `src` is the picture's identity; null draws the placeholder.
export type PictureNode = NodeBase & {
  type: 'picture'
  radius: number
  src: string | null
  alt: string
  placeholder: string
}

export type SceneNode = RectNode | TextNode | PictureNode

export type SceneBackground = {
  base: string
  from: string
  to: string
  // The linear gradient's angle in CSS degrees.
  angle: number
  // The glow: a radial gradient from `glow` at `alpha` to nothing over `radius`.
  glow: [number, number, number]
  glowAlpha: number
  glowX: number
  glowY: number
  glowRadius: number
}

export type Scene = {
  key: WrappedSlide['key']
  year: number
  background: SceneBackground
  nodes: SceneNode[]
}

// The grid every slide sits on.
const MARGIN = 90
const CONTENT_W = CARD_W - MARGIN * 2
const CENTER_X = CARD_W / 2
const LABEL_Y = 130
const BODY_TOP = 250
const BODY_BOTTOM = 1720
const SIGNATURE_Y = 1778

// ---- text fitting -----------------------------------------------------------------------

function graphemesOf(text: string): string[] {
  if (typeof Intl !== 'undefined' && 'Segmenter' in Intl) {
    const segmenter = new Intl.Segmenter(undefined, { granularity: 'grapheme' })
    return Array.from(segmenter.segment(text), (part) => part.segment)
  }
  return Array.from(text)
}

// `text` broken once into lines no wider than `maxWidth`, and clamped to `maxLines`: the
// last line that stays ends in an ellipsis. A word wider than a line is broken between its
// characters, so a title with no spaces still fits. `clamped` says whether anything was cut.
export function fitLines(
  text: string,
  font: string,
  maxWidth: number,
  maxLines: number,
  measure: Measure,
): { lines: string[]; clamped: boolean } {
  const words = text.split(/\s+/).filter((word) => word.length > 0)
  const all: string[] = []
  let current = ''
  for (const word of words) {
    const candidate = current ? `${current} ${word}` : word
    if (measure(candidate, font) <= maxWidth) {
      current = candidate
      continue
    }
    if (current) {
      all.push(current)
      current = ''
    }
    if (measure(word, font) <= maxWidth) {
      current = word
      continue
    }
    let piece = ''
    for (const glyph of graphemesOf(word)) {
      if (piece === '' || measure(piece + glyph, font) <= maxWidth) {
        piece += glyph
      } else {
        all.push(piece)
        piece = glyph
      }
    }
    current = piece
  }
  if (current) all.push(current)

  if (all.length <= maxLines) return { lines: all, clamped: false }

  const lines = all.slice(0, maxLines)
  const glyphs = graphemesOf(lines[maxLines - 1])
  while (glyphs.length > 0 && measure(`${glyphs.join('').trimEnd()}…`, font) > maxWidth) glyphs.pop()
  lines[maxLines - 1] = `${glyphs.join('').trimEnd()}…`
  return { lines, clamped: true }
}

// The largest size, from `max` down to `min` in steps of 2, at which `text` fits `maxWidth`
// on one line; `min` when none does.
export function fitFontSize(text: string, weight: number, max: number, min: number, maxWidth: number, measure: Measure): number {
  for (let size = max; size > min; size -= 2) {
    if (measure(text, fontOf(weight, size)) <= maxWidth) return size
  }
  return min
}

// ---- building blocks --------------------------------------------------------------------

type TextOptions = {
  x: number
  y: number
  w: number
  weight: number
  size: number
  lineHeight?: number
  color: string
  align?: 'left' | 'center' | 'right'
  enter?: Entrance | null
  count?: { to: number } | null
}

function textNode(lines: string[], options: TextOptions): TextNode {
  const lineHeight = options.lineHeight ?? Math.round(options.size * 1.2)
  return {
    type: 'text',
    x: options.x,
    y: options.y,
    w: options.w,
    h: lines.length * lineHeight,
    lines,
    weight: options.weight,
    size: options.size,
    lineHeight,
    color: options.color,
    align: options.align ?? 'left',
    enter: options.enter ?? null,
    count: options.count ?? null,
  }
}

function rectNode(x: number, y: number, w: number, h: number, radius: number, fill: string, enter: Entrance | null = null): RectNode {
  return { type: 'rect', x, y, w, h, radius, fill, enter }
}

function pictureNode(x: number, y: number, w: number, h: number, radius: number, picture: WrappedPicture, paint: SlidePaint, enter: Entrance | null): PictureNode {
  return { type: 'picture', x, y, w, h, radius, src: picture.src, alt: picture.alt, placeholder: paint.placeholder, enter }
}

// Entrances come one after another: each call takes the next place in the order, and
// `spreadEntrances` turns the places into delays once the whole scene is known.
function entranceClock() {
  let next = 0
  return (kind: Entrance['kind'] = 'rise'): Entrance => ({ kind, delay: next++ })
}

// The delays of a scene's entrances: its places in the order, spread from 80 ms to 880 ms at
// 100 ms apart or closer, so that the last starts by 880 ms however many there are and the
// card settles within about 1.6 s.
function spreadEntrances(nodes: SceneNode[]): void {
  const entrances = [...new Set(nodes.flatMap((node) => (node.enter ? [node.enter] : [])))]
  const step = entrances.length <= 1 ? 0 : Math.min(100, 800 / (entrances.length - 1))
  for (const entrance of entrances) entrance.delay = Math.round(80 + entrance.delay * step)
}

type Block = { h: number; gap?: number; make: (y: number) => SceneNode[] }

// Blocks stacked top to bottom with their gaps, centred in the space between `top` and
// `bottom` (or from `top` when they do not fit).
function stack(blocks: Block[], top: number, bottom: number): SceneNode[] {
  const total = blocks.reduce((sum, block, index) => sum + block.h + (index < blocks.length - 1 ? (block.gap ?? 0) : 0), 0)
  let y = top + Math.max(0, (bottom - top - total) / 2)
  const nodes: SceneNode[] = []
  for (const block of blocks) {
    nodes.push(...block.make(Math.round(y)))
    y += block.h + (block.gap ?? 0)
  }
  return nodes
}

// Where `count` 2:3 boxes go in `area`: one row up to three, two columns for four, else
// three across. The grid is as large as fits, never wider than `maxWidth` a box, and centred;
// a partial last row is centred too.
function pictureBoxes(
  count: number,
  area: { x: number; y: number; w: number; h: number },
  gap: number,
  maxWidth: number,
): { x: number; y: number; w: number; h: number }[] {
  if (count === 0) return []
  const columns = count <= 3 ? count : count === 4 ? 2 : 3
  const rows = Math.ceil(count / columns)
  const width = Math.floor(Math.min((area.w - gap * (columns - 1)) / columns, (area.h - gap * (rows - 1)) / (rows * 1.5), maxWidth))
  const height = Math.round(width * 1.5)
  const gridHeight = rows * height + (rows - 1) * gap
  const top = area.y + Math.max(0, (area.h - gridHeight) / 2)
  const boxes: { x: number; y: number; w: number; h: number }[] = []
  for (let index = 0; index < count; index++) {
    const row = Math.floor(index / columns)
    const inRow = row === rows - 1 ? count - row * columns : columns
    const rowWidth = inRow * width + (inRow - 1) * gap
    const left = area.x + (area.w - rowWidth) / 2
    boxes.push({ x: Math.round(left + (index - row * columns) * (width + gap)), y: Math.round(top + row * (height + gap)), w: width, h: height })
  }
  return boxes
}

// ---- the slides -------------------------------------------------------------------------

type Ctx = { measure: Measure; paint: SlidePaint; enter: ReturnType<typeof entranceClock> }

function labelNode(label: string, ctx: Ctx): TextNode {
  return textNode([label], { x: MARGIN, y: LABEL_Y, w: CONTENT_W, weight: 700, size: 46, lineHeight: 60, color: ctx.paint.dim, align: 'center', enter: ctx.enter('fade') })
}

// A big number that counts up, as wide as fits.
function figureNumber(value: number, maxSize: number, ctx: Ctx): Block {
  const text = formatCount(value)
  const size = fitFontSize(text, 900, maxSize, 96, CONTENT_W, ctx.measure)
  const lineHeight = Math.round(size * 1.05)
  return {
    h: lineHeight,
    make: (y) => [textNode([text], { x: MARGIN, y, w: CONTENT_W, weight: 900, size, lineHeight, color: ctx.paint.text, align: 'center', enter: ctx.enter('pop'), count: { to: value } })],
  }
}

// One centred line, clamped to `maxLines`.
function lineBlock(text: string, ctx: Ctx, options: { weight: number; size: number; lineHeight?: number; color?: string; maxLines?: number; gap?: number; kind?: Entrance['kind'] }): Block {
  const font = fontOf(options.weight, options.size)
  const lineHeight = options.lineHeight ?? Math.round(options.size * 1.2)
  const { lines } = fitLines(text, font, CONTENT_W, options.maxLines ?? 1, ctx.measure)
  return {
    h: lines.length * lineHeight,
    gap: options.gap,
    make: (y) => [
      textNode(lines, { x: MARGIN, y, w: CONTENT_W, weight: options.weight, size: options.size, lineHeight, color: options.color ?? ctx.paint.text, align: 'center', enter: ctx.enter(options.kind ?? 'rise') }),
    ],
  }
}

function pictureBlock(picture: WrappedPicture, width: number, ctx: Ctx, gap?: number): Block {
  const height = Math.round(width * 1.5)
  return { h: height, gap, make: (y) => [pictureNode(Math.round(CENTER_X - width / 2), y, width, height, 28, picture, ctx.paint, ctx.enter())] }
}

function picturesRowBlock(pictures: WrappedPicture[], ctx: Ctx, options: { gap?: number; maxWidth: number }): Block {
  const probe = pictureBoxes(pictures.length, { x: MARGIN, y: 0, w: CONTENT_W, h: 10_000 }, 30, options.maxWidth)
  const height = probe.length > 0 ? probe[0].h : 0
  return {
    h: height,
    gap: options.gap,
    make: (y) =>
      pictureBoxes(pictures.length, { x: MARGIN, y, w: CONTENT_W, h: height }, 30, options.maxWidth).map((box, index) =>
        pictureNode(box.x, box.y, box.w, box.h, 24, pictures[index], ctx.paint, ctx.enter()),
      ),
  }
}

function layoutOpening(slide: Extract<WrappedSlide, { kind: 'opening' }>, ctx: Ctx): SceneNode[] {
  const yearText = String(slide.year)
  const yearSize = fitFontSize(yearText, 900, 300, 120, CONTENT_W, ctx.measure)
  const nodes: SceneNode[] = [
    textNode([yearText], { x: MARGIN, y: 150, w: CONTENT_W, weight: 900, size: yearSize, lineHeight: yearSize, color: ctx.paint.text, align: 'center', enter: ctx.enter('pop') }),
    textNode(['Wrapped'], { x: MARGIN, y: 150 + yearSize, w: CONTENT_W, weight: 800, size: 132, lineHeight: 144, color: ctx.paint.text, align: 'center', enter: ctx.enter() }),
  ]
  if (slide.note) {
    const { lines } = fitLines(slide.note, fontOf(700, 56), CONTENT_W, 2, ctx.measure)
    nodes.push(textNode(lines, { x: MARGIN, y: 830, w: CONTENT_W, weight: 700, size: 56, lineHeight: 68, color: ctx.paint.dim, align: 'center', enter: ctx.enter() }))
    return nodes
  }
  // The period and the count have their places whether or not they are known yet.
  nodes.push(
    textNode(slide.period ? [slide.period] : [], { x: MARGIN, y: 690, w: CONTENT_W, weight: 600, size: 44, lineHeight: 56, color: ctx.paint.dim, align: 'center', enter: ctx.enter() }),
    textNode(slide.countText ? [slide.countText] : [], { x: MARGIN, y: 752, w: CONTENT_W, weight: 700, size: 54, lineHeight: 68, color: ctx.paint.text, align: 'center', enter: ctx.enter() }),
  )
  pictureBoxes(slide.pictures.length, { x: MARGIN, y: 880, w: CONTENT_W, h: 830 }, 30, 440).forEach((box, index) => {
    nodes.push(pictureNode(box.x, box.y, box.w, box.h, 24, slide.pictures[index], ctx.paint, ctx.enter()))
  })
  return nodes
}

function layoutHours(slide: Extract<WrappedSlide, { kind: 'hours' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [
    figureNumber(slide.figure.value, 420, ctx),
    lineBlock(slide.figure.unit, ctx, { weight: 800, size: 120, lineHeight: 134, gap: 44 }),
  ]
  if (slide.line) blocks.push(lineBlock(slide.line, ctx, { weight: 600, size: 54, lineHeight: 68, color: ctx.paint.dim, maxLines: 2 }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutSeries(slide: Extract<WrappedSlide, { kind: 'series' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [
    pictureBlock(slide.picture, 340, ctx, 40),
    lineBlock(slide.name, ctx, { weight: 800, size: 64, lineHeight: 74, maxLines: 2, gap: 34 }),
    figureNumber(slide.figure.value, 170, ctx),
    lineBlock(slide.figure.unit, ctx, { weight: 700, size: 64, lineHeight: 76, gap: 16, color: ctx.paint.dim }),
    lineBlock(slide.line, ctx, { weight: 600, size: 54, lineHeight: 68 }),
  ]
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutDay(slide: Extract<WrappedSlide, { kind: 'day' }>, ctx: Ctx): SceneNode[] {
  const rowH = 168
  const rowGap = 20
  const blocks: Block[] = [
    figureNumber(slide.figure.value, 280, ctx),
    lineBlock(slide.figure.unit, ctx, { weight: 800, size: 84, lineHeight: 96, gap: 10 }),
    lineBlock(slide.date, ctx, { weight: 700, size: 52, lineHeight: 64, color: ctx.paint.dim, gap: 56 }),
  ]
  slide.rows.forEach((row, index) => {
    const last = index === slide.rows.length - 1
    blocks.push({
      h: rowH,
      gap: last ? 24 : rowGap,
      make: (y) => {
        const titleFont = fontOf(700, 44)
        const textX = MARGIN + 16 + 100 + 28
        const { lines } = fitLines(row.title, titleFont, CONTENT_W - (textX - MARGIN) - 28, 2, ctx.measure)
        const textH = lines.length * 52 + 46
        const textY = y + Math.round((rowH - textH) / 2)
        const enter = ctx.enter()
        return [
          rectNode(MARGIN, y, CONTENT_W, rowH, 30, ctx.paint.tile, enter),
          pictureNode(MARGIN + 16, y + 9, 100, 150, 14, row.picture, ctx.paint, enter),
          textNode(lines, { x: textX, y: textY, w: CONTENT_W - (textX - MARGIN) - 28, weight: 700, size: 44, lineHeight: 52, color: ctx.paint.text, enter }),
          textNode(row.detail ? [row.detail] : [], { x: textX, y: textY + lines.length * 52, w: CONTENT_W - (textX - MARGIN) - 28, weight: 500, size: 38, lineHeight: 46, color: ctx.paint.dim, enter }),
        ]
      },
    })
  })
  if (slide.more) blocks.push(lineBlock(slide.more, ctx, { weight: 600, size: 44, lineHeight: 56, color: ctx.paint.dim }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutStreak(slide: Extract<WrappedSlide, { kind: 'streak' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [
    figureNumber(slide.figure.value, 300, ctx),
    lineBlock('days in a row', ctx, { weight: 800, size: 76, lineHeight: 90, gap: 22 }),
    lineBlock(slide.dates, ctx, { weight: 700, size: 52, lineHeight: 64, color: ctx.paint.dim, gap: 6 }),
    lineBlock(slide.line, ctx, { weight: 600, size: 50, lineHeight: 62, gap: 60 }),
  ]
  if (slide.pictures.length > 0) blocks.push(picturesRowBlock(slide.pictures, ctx, { maxWidth: slide.pictures.length === 1 ? 300 : 250 }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

// The largest hero size at which a name needs no clamp, else the smallest, clamped.
function heroName(text: string, ctx: Ctx, gap: number): Block {
  const sizes = [150, 124, 100, 80]
  let size = sizes[sizes.length - 1]
  let lines: string[] = []
  for (const candidate of sizes) {
    const fitted = fitLines(text, fontOf(900, candidate), CONTENT_W, 2, ctx.measure)
    size = candidate
    lines = fitted.lines
    if (!fitted.clamped) break
  }
  const lineHeight = Math.round(size * 1.1)
  return {
    h: lines.length * lineHeight,
    gap,
    make: (y) => [textNode(lines, { x: MARGIN, y, w: CONTENT_W, weight: 900, size, lineHeight, color: ctx.paint.text, align: 'center', enter: ctx.enter('pop') })],
  }
}

function layoutGroup(slide: Extract<WrappedSlide, { kind: 'group' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [heroName(slide.name, ctx, 30), lineBlock(slide.line, ctx, { weight: 700, size: 64, lineHeight: 78, gap: 70, color: ctx.paint.dim })]
  if (slide.pictures.length > 0) blocks.push(picturesRowBlock(slide.pictures, ctx, { maxWidth: 270 }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutTake(slide: Extract<WrappedSlide, { kind: 'take' }>, ctx: Ctx): SceneNode[] {
  const tileW = (CONTENT_W - 40) / 2
  const tileH = 330
  const tile = (x: number, y: number, label: string, value: string): SceneNode[] => {
    const size = fitFontSize(value, 900, 150, 80, tileW - 40, ctx.measure)
    const enter = ctx.enter()
    return [
      rectNode(x, y, tileW, tileH, 36, ctx.paint.tile, enter),
      textNode([label], { x, y: y + 34, w: tileW, weight: 700, size: 40, lineHeight: 52, color: ctx.paint.dim, align: 'center', enter }),
      textNode([value], { x, y: y + 104, w: tileW, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align: 'center', enter }),
    ]
  }
  const blocks: Block[] = [
    pictureBlock(slide.picture, 300, ctx, 36),
    lineBlock(slide.title, ctx, { weight: 800, size: 56, lineHeight: 66, maxLines: 2, gap: 44 }),
    {
      h: tileH,
      gap: 44,
      make: (y) => [...tile(MARGIN, y, 'Me', slide.mine), ...tile(MARGIN + tileW + 40, y, 'MAL', slide.mal)],
    },
    lineBlock(slide.verdict, ctx, { weight: 800, size: 64, lineHeight: 76 }),
  ]
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutPick(slide: Extract<WrappedSlide, { kind: 'pick' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [
    pictureBlock(slide.picture, 500, ctx, 44),
    lineBlock(slide.title, ctx, { weight: 900, size: 68, lineHeight: 78, maxLines: 2, gap: 40 }),
  ]
  if (slide.score) {
    blocks.push({
      h: 170,
      make: (y) => {
        const size = fitFontSize(slide.score, 900, 120, 80, 220, ctx.measure)
        const enter = ctx.enter('pop')
        return [
          rectNode(CENTER_X - 130, y, 260, 170, 44, ctx.paint.badge, enter),
          textNode([slide.score], { x: CENTER_X - 130, y: y + Math.round((170 - size * 1.1) / 2), w: 260, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align: 'center', enter }),
        ]
      },
    })
  }
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

// A score at the right end of a row, as wide as `width`.
function scoreNode(score: string, x: number, y: number, width: number, size: number, ctx: Ctx, enter: Entrance): TextNode {
  return textNode(score ? [score] : [], { x, y, w: width, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align: 'right', enter })
}

function layoutSeasons(slide: Extract<WrappedSlide, { kind: 'seasons' }>, ctx: Ctx): SceneNode[] {
  const rowH = 330
  const blocks: Block[] = slide.rows.map((row, index) => ({
    h: rowH,
    gap: index < slide.rows.length - 1 ? 26 : 0,
    make: (y) => {
      const textX = MARGIN + 30 + 160 + 36
      const textW = CARD_W - MARGIN - 30 - textX
      const { lines } = fitLines(row.title, fontOf(800, 52), textW, 1, ctx.measure)
      const enter = ctx.enter()
      return [
        rectNode(MARGIN, y, CONTENT_W, rowH, 36, ctx.paint.tile, enter),
        pictureNode(MARGIN + 30, y + 45, 160, 240, 18, row.picture, ctx.paint, enter),
        textNode([row.season], { x: textX, y: y + 62, w: textW - 150, weight: 700, size: 42, lineHeight: 52, color: ctx.paint.dim, enter }),
        scoreNode(row.score, CARD_W - MARGIN - 30 - 140, y + 46, 140, 72, ctx, enter),
        textNode(lines, { x: textX, y: y + 164, w: textW, weight: 800, size: 52, lineHeight: 62, color: ctx.paint.text, enter }),
      ]
    },
  }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutRewatched(slide: Extract<WrappedSlide, { kind: 'rewatched' }>, ctx: Ctx): SceneNode[] {
  const rowH = 168
  const blocks: Block[] = [figureNumber(slide.figure.value, 220, ctx), lineBlock(slide.figure.unit, ctx, { weight: 800, size: 64, lineHeight: 78, gap: 40 })]
  slide.rows.forEach((row, index) => {
    const last = index === slide.rows.length - 1
    blocks.push({
      h: rowH,
      gap: last ? 22 : 14,
      make: (y) => {
        const textX = MARGIN + 18 + 96 + 26
        const textW = CARD_W - MARGIN - 28 - 110 - textX
        const { lines } = fitLines(row.title, fontOf(700, 46), textW, 1, ctx.measure)
        const enter = ctx.enter()
        return [
          rectNode(MARGIN, y, CONTENT_W, rowH, 28, ctx.paint.tile, enter),
          pictureNode(MARGIN + 18, y + 12, 96, 144, 14, row.picture, ctx.paint, enter),
          textNode(lines, { x: textX, y: y + Math.round((rowH - 56) / 2), w: textW, weight: 700, size: 46, lineHeight: 56, color: ctx.paint.text, enter }),
          scoreNode(row.score, CARD_W - MARGIN - 28 - 100, y + Math.round((rowH - 66) / 2), 100, 60, ctx, enter),
        ]
      },
    })
  })
  if (slide.more) blocks.push(lineBlock(slide.more, ctx, { weight: 600, size: 44, lineHeight: 56, color: ctx.paint.dim }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutTopFive(slide: Extract<WrappedSlide, { kind: 'topFive' }>, ctx: Ctx): SceneNode[] {
  const rowH = 200
  const blocks: Block[] = slide.rows.map((row, index) => ({
    h: rowH,
    gap: index < slide.rows.length - 1 ? 22 : 0,
    make: (y) => {
      const textX = MARGIN + 22 + 70 + 18 + 110 + 28
      const textW = CARD_W - MARGIN - 28 - 100 - textX
      const { lines } = fitLines(row.title, fontOf(800, 48), textW, 1, ctx.measure)
      const enter = ctx.enter()
      return [
        rectNode(MARGIN, y, CONTENT_W, rowH, 34, ctx.paint.tile, enter),
        textNode([String(row.place)], { x: MARGIN + 22, y: y + Math.round((rowH - 70) / 2), w: 70, weight: 900, size: 64, lineHeight: 70, color: ctx.paint.dim, align: 'center', enter }),
        pictureNode(MARGIN + 22 + 70 + 18, y + 17, 110, 165, 16, row.picture, ctx.paint, enter),
        textNode(lines, { x: textX, y: y + Math.round((rowH - 58) / 2), w: textW, weight: 800, size: 48, lineHeight: 58, color: ctx.paint.text, enter }),
        scoreNode(row.score, CARD_W - MARGIN - 28 - 100, y + Math.round((rowH - 80) / 2), 100, 72, ctx, enter),
      ]
    },
  }))
  return [labelNode(slide.label, ctx), ...stack(blocks, BODY_TOP, BODY_BOTTOM)]
}

function layoutSummary(slide: Extract<WrappedSlide, { kind: 'summary' }>, ctx: Ctx): SceneNode[] {
  const yearText = String(slide.year)
  const yearSize = fitFontSize(yearText, 900, 190, 100, CONTENT_W, ctx.measure)
  const blocks: Block[] = [
    {
      h: yearSize,
      make: (y) => [textNode([yearText], { x: MARGIN, y, w: CONTENT_W, weight: 900, size: yearSize, lineHeight: yearSize, color: ctx.paint.text, align: 'center', enter: ctx.enter('pop') })],
    },
    lineBlock('Wrapped', ctx, { weight: 800, size: 96, lineHeight: 104, gap: 14 }),
    lineBlock(slide.period, ctx, { weight: 600, size: 40, lineHeight: 50, color: ctx.paint.dim }),
    lineBlock(slide.countText, ctx, { weight: 700, size: 46, lineHeight: 58, gap: slide.topShow || slide.topFive.length > 0 || slide.figures.length > 0 ? 56 : 0 }),
  ]

  if (slide.topShow || slide.topFive.length > 0) {
    const leftW = 270
    const leftH = Math.round(leftW * 1.5)
    const rightX = MARGIN + (slide.topShow ? leftW + 36 : 0)
    const rightW = CARD_W - MARGIN - rightX
    // The picture and the column beside it, drawn from `y` down. The column's height is found
    // by drawing it once at 0 on a spare clock, since it depends on how the titles break.
    const middle = (y: number, enter: Ctx['enter']): SceneNode[] => {
      const nodes: SceneNode[] = []
      let cursor = y
      if (slide.topShow) {
        nodes.push(pictureNode(MARGIN, y, leftW, leftH, 22, slide.topShow.picture, ctx.paint, enter()))
        const { lines } = fitLines(slide.topShow.title, fontOf(800, 50), rightW, 3, ctx.measure)
        nodes.push(textNode(['Top show'], { x: rightX, y: cursor, w: rightW, weight: 700, size: 36, lineHeight: 46, color: ctx.paint.dim, enter: enter() }))
        cursor += 46
        nodes.push(textNode(lines, { x: rightX, y: cursor, w: rightW, weight: 800, size: 50, lineHeight: 60, color: ctx.paint.text, enter: enter() }))
        cursor += lines.length * 60 + 26
      }
      if (slide.topFive.length > 0) {
        nodes.push(textNode([`Top ${slide.topFive.length}`], { x: rightX, y: cursor, w: rightW, weight: 700, size: 36, lineHeight: 46, color: ctx.paint.dim, enter: enter() }))
        cursor += 46
        slide.topFive.forEach((title, index) => {
          const { lines } = fitLines(`${index + 1}. ${title}`, fontOf(600, 38), rightW, 1, ctx.measure)
          nodes.push(textNode(lines, { x: rightX, y: cursor, w: rightW, weight: 600, size: 38, lineHeight: 52, color: ctx.paint.text, enter: enter() }))
          cursor += 52
        })
      }
      return nodes
    }
    const height = middle(0, entranceClock()).reduce((bottom, node) => Math.max(bottom, node.y + node.h), 0)
    blocks.push({ h: height, gap: slide.figures.length > 0 ? 56 : 0, make: (y) => middle(y, ctx.enter) })
  }

  if (slide.figures.length > 0) {
    const cellW = (CONTENT_W - 30) / 2
    const cellH = 168
    const rows = Math.ceil(slide.figures.length / 2)
    blocks.push({
      h: rows * cellH + (rows - 1) * 22,
      make: (y) =>
        slide.figures.flatMap((figure, index) => {
          const column = index % 2
          const row = Math.floor(index / 2)
          const x = MARGIN + column * (cellW + 30)
          const top = y + row * (cellH + 22)
          const { lines } = fitLines(figure.value, fontOf(800, 44), cellW - 48, 2, ctx.measure)
          const enter = ctx.enter()
          return [
            rectNode(x, top, cellW, cellH, 28, ctx.paint.tile, enter),
            textNode([figure.label], { x: x + 24, y: top + 18, w: cellW - 48, weight: 700, size: 32, lineHeight: 42, color: ctx.paint.dim, enter }),
            textNode(lines, { x: x + 24, y: top + 18 + 42 + (lines.length === 1 ? 14 : 0), w: cellW - 48, weight: 800, size: 44, lineHeight: 52, color: ctx.paint.text, enter }),
          ]
        }),
    })
  }

  return stack(blocks, 110, SIGNATURE_Y - 30)
}

// ---- the scene --------------------------------------------------------------------------

// A slide on the 1080 x 1920 grid, its card signed at the foot.
export function layoutSlide(slide: WrappedSlide, measure: Measure): Scene {
  const paint = paintFor(slide.key)
  const ctx: Ctx = { measure, paint, enter: entranceClock() }
  let nodes: SceneNode[]
  switch (slide.kind) {
    case 'opening':
      nodes = layoutOpening(slide, ctx)
      break
    case 'hours':
      nodes = layoutHours(slide, ctx)
      break
    case 'series':
      nodes = layoutSeries(slide, ctx)
      break
    case 'day':
      nodes = layoutDay(slide, ctx)
      break
    case 'streak':
      nodes = layoutStreak(slide, ctx)
      break
    case 'group':
      nodes = layoutGroup(slide, ctx)
      break
    case 'take':
      nodes = layoutTake(slide, ctx)
      break
    case 'pick':
      nodes = layoutPick(slide, ctx)
      break
    case 'seasons':
      nodes = layoutSeasons(slide, ctx)
      break
    case 'rewatched':
      nodes = layoutRewatched(slide, ctx)
      break
    case 'topFive':
      nodes = layoutTopFive(slide, ctx)
      break
    case 'summary':
      nodes = layoutSummary(slide, ctx)
      break
  }
  spreadEntrances(nodes)
  nodes.push(
    textNode([wrappedSignature(slide.year)], { x: MARGIN, y: SIGNATURE_Y, w: CONTENT_W, weight: 600, size: 34, lineHeight: 44, color: paint.dim, align: 'center', enter: { kind: 'fade', delay: 300 } }),
  )
  return {
    key: slide.key,
    year: slide.year,
    background: {
      base: paint.base,
      from: paint.from,
      to: paint.to,
      angle: 160,
      glow: paint.glow,
      glowAlpha: paint.glowAlpha,
      glowX: 900,
      glowY: 260,
      glowRadius: 1000,
    },
    nodes,
  }
}

// Every text line of a scene in drawing order, which is what the card must show line for line.
export function sceneLines(scene: Scene): string[] {
  return scene.nodes.flatMap((node) => (node.type === 'text' ? node.lines : []))
}

// The pictures a scene draws, each once, so the painter fetches each once.
export function scenePictureSources(scene: Scene): string[] {
  const sources = new Set<string>()
  for (const node of scene.nodes) if (node.type === 'picture' && node.src) sources.add(node.src)
  return [...sources]
}

// The line of a gradient at `angle` (CSS degrees) over a box, as CSS draws it: through the
// centre, long enough that its ends reach the corners' colours.
export function gradientLine(width: number, height: number, angle: number): { x0: number; y0: number; x1: number; y1: number } {
  const radians = (angle * Math.PI) / 180
  const dx = Math.sin(radians)
  const dy = -Math.cos(radians)
  const length = Math.abs(width * Math.sin(radians)) + Math.abs(height * Math.cos(radians))
  const cx = width / 2
  const cy = height / 2
  return { x0: cx - (dx * length) / 2, y0: cy - (dy * length) / 2, x1: cx + (dx * length) / 2, y1: cy + (dy * length) / 2 }
}
