import { formatCount, type WrappedPicture, type WrappedSlide } from './slides.ts'
import { paintFor, type SlidePaint } from './palette.ts'
import { wrappedSignature } from '../../utils/wrapped.ts'

// One scene per slide (add-year-wrapped design.md D8; make-wrapped-a-full-screen-page design.md
// D6, D7): a background and a list of positioned nodes on a fixed 1920 x 1080 grid. It is what
// makes "the image shows what the slide shows" hold: lines are broken and clamped here, once, so
// the DOM renderer (WrappedScene) and the canvas renderer (paintScene) draw the same lines in the
// same places and differ only in how they rasterise them. Pure but for `measure`, the text-width
// function a canvas 2D context provides in the browser and a fake provides in a Node check.

export const SCENE_W = 1920
export const SCENE_H = 1080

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
// in the scene and reads `lines[0]` once settled.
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

// The slide's colours over the whole window, not the 16:9 scene: `glowX` and `glowY` are the
// glow's centre as fractions of the box it is drawn over, and `glowRadius` its radius as a
// fraction of that box's longer side. The page resolves them against the window and the painter
// against 1920 x 1080, and the two agree exactly in a window of 16:9.
export type SceneBackground = {
  base: string
  from: string
  to: string
  // The linear gradient's angle in CSS degrees.
  angle: number
  // The glow: a radial gradient from `glow` at `alpha` to nothing over `glowRadius`.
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
  // Where the player's loading and failed-read notices stand while the Wrapped is not there: the
  // Opening's period line. Null on every other slide, and on an empty year's Opening.
  notice: { x: number; y: number; w: number } | null
  nodes: SceneNode[]
}

// The frame every slide sits in, in grid units. The bands keep a slide clear of the player's
// controls down to a scale of 0.53, a window of 1024 x 576 (design D7, D8): the label is
// centred at y 64-120, the body runs from y 170 to 960 between side margins of 140, and the
// signature sits at y 1004.
export const MARGIN = 140
export const CONTENT_W = SCENE_W - MARGIN * 2
export const BODY_TOP = 170
export const BODY_BOTTOM = 960
const BODY_H = BODY_BOTTOM - BODY_TOP
const LABEL_Y = 64
const LABEL_LINE = 56
const SIGNATURE_Y = 1004
const SIGNATURE_LINE = 40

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

function widest(lines: string[], font: string, measure: Measure): number {
  return Math.ceil(lines.reduce((most, line) => Math.max(most, measure(line, font)), 0))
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
// slide settles within about 1.6 s.
function spreadEntrances(nodes: SceneNode[]): void {
  const entrances = [...new Set(nodes.flatMap((node) => (node.enter ? [node.enter] : [])))]
  const step = entrances.length <= 1 ? 0 : Math.min(100, 800 / (entrances.length - 1))
  for (const entrance of entrances) entrance.delay = Math.round(80 + entrance.delay * step)
}

type Ctx = { measure: Measure; paint: SlidePaint; enter: ReturnType<typeof entranceClock> }

// A block is one part of a column: `h` tall, `w` wide at its widest, and drawn into the column's
// box (`x`, `y`, and the column's width `w`) by `make`. A gap follows it when another comes after.
type Block = { h: number; w: number; gap?: number; make: (x: number, y: number, w: number) => SceneNode[] }

// A column of blocks, as wide as its widest block, drawn from its own top left.
type Column = { w: number; h: number; make: (x: number, y: number) => SceneNode[] }

function column(blocks: Block[], minWidth = 0): Column {
  const w = blocks.reduce((most, block) => Math.max(most, block.w), minWidth)
  const h = blocks.reduce((sum, block, index) => sum + block.h + (index < blocks.length - 1 ? (block.gap ?? 0) : 0), 0)
  return {
    w,
    h,
    make: (x, y) => {
      const nodes: SceneNode[] = []
      let top = y
      for (const block of blocks) {
        nodes.push(...block.make(x, Math.round(top), w))
        top += block.h + (block.gap ?? 0)
      }
      return nodes
    },
  }
}

// A column drawn at `x`, centred in the body between its bands (or from the top when it does not fit).
function placeColumn(col: Column, x: number, top = BODY_TOP, bottom = BODY_BOTTOM): SceneNode[] {
  return col.make(Math.round(x), top + Math.max(0, Math.round((bottom - top - col.h) / 2)))
}

// One column, centred across the slide.
function centred(col: Column): SceneNode[] {
  return placeColumn(col, (SCENE_W - col.w) / 2)
}

// Two columns side by side, centred as a pair, each centred in the body. A column that is not
// there (null) leaves the other centred alone.
function pair(left: Column | null, right: Column | null, gap: number): SceneNode[] {
  if (!left && !right) return []
  if (!left || !right) return centred((left ?? right) as Column)
  const x = (SCENE_W - (left.w + gap + right.w)) / 2
  return [...placeColumn(left, x), ...placeColumn(right, x + left.w + gap)]
}

type TextBlockOptions = {
  weight: number
  size: number
  lineHeight?: number
  color?: string
  align?: 'left' | 'center'
  gap?: number
  kind?: Entrance['kind']
}

// Lines already broken, as a block as wide as the widest of them.
function linesBlock(lines: string[], ctx: Ctx, options: TextBlockOptions): Block {
  const lineHeight = options.lineHeight ?? Math.round(options.size * 1.2)
  return {
    h: lines.length * lineHeight,
    w: widest(lines, fontOf(options.weight, options.size), ctx.measure),
    gap: options.gap,
    make: (x, y, w) => [
      textNode(lines, { x, y, w, weight: options.weight, size: options.size, lineHeight, color: options.color ?? ctx.paint.text, align: options.align ?? 'left', enter: ctx.enter(options.kind ?? 'rise') }),
    ],
  }
}

// `text` wrapped into at most `maxLines` lines of `maxWidth` and ending in an ellipsis if cut.
function textBlock(text: string, ctx: Ctx, maxWidth: number, maxLines: number, options: TextBlockOptions): Block {
  const { lines } = fitLines(text, fontOf(options.weight, options.size), maxWidth, maxLines, ctx.measure)
  return linesBlock(lines, ctx, options)
}

// A line that must not break or be cut (a fixed word, a date) at the largest size from `max` down
// to `min` at which it fits `maxWidth`, so that a wider font than expected shrinks it.
function fittedLine(text: string | null, ctx: Ctx, options: { weight: number; max: number; min: number; maxWidth: number; lineHeightRatio: number; color?: string; align?: 'left' | 'center'; gap?: number; kind?: Entrance['kind']; reserve?: boolean }): Block {
  const size = text ? fitFontSize(text, options.weight, options.max, options.min, options.maxWidth, ctx.measure) : options.max
  // A line that keeps its place has the line height of its largest size, whatever it was fitted to.
  const lineHeight = Math.round((options.reserve ? options.max : size) * options.lineHeightRatio)
  const block = linesBlock(text ? [text] : [], ctx, { weight: options.weight, size, lineHeight, color: options.color, align: options.align, gap: options.gap, kind: options.kind })
  // A line that is not known yet keeps its place (`reserve`), as the Opening's period does.
  return options.reserve ? { ...block, h: lineHeight, w: 0 } : block
}

// A name at the largest of `sizes` at which it needs no clamp and no word is broken between its
// characters, else the smallest, which may do both.
function fittedName(text: string, ctx: Ctx, options: { sizes: number[]; weight: number; maxWidth: number; maxLines: number; lineHeightRatio: number; align?: 'left' | 'center'; gap?: number; kind?: Entrance['kind'] }): Block {
  let size = options.sizes[options.sizes.length - 1]
  let lines: string[] = []
  for (const candidate of options.sizes) {
    const font = fontOf(options.weight, candidate)
    const fitted = fitLines(text, font, options.maxWidth, options.maxLines, ctx.measure)
    size = candidate
    lines = fitted.lines
    const wholeWords = text.split(/\s+/).every((word) => ctx.measure(word, font) <= options.maxWidth)
    if (!fitted.clamped && wholeWords) break
  }
  return linesBlock(lines, ctx, { weight: options.weight, size, lineHeight: Math.round(size * options.lineHeightRatio), align: options.align, gap: options.gap, kind: options.kind ?? 'pop' })
}

// A big number that counts up, as wide as fits `maxWidth`.
function figureBlock(value: number, ctx: Ctx, options: { maxSize: number; minSize?: number; maxWidth: number; align?: 'left' | 'center'; gap?: number }): Block {
  const text = formatCount(value)
  const size = fitFontSize(text, 900, options.maxSize, options.minSize ?? 80, options.maxWidth, ctx.measure)
  const lineHeight = Math.round(size * 1.05)
  return {
    h: lineHeight,
    w: widest([text], fontOf(900, size), ctx.measure),
    gap: options.gap,
    make: (x, y, w) => [textNode([text], { x, y, w, weight: 900, size, lineHeight, color: ctx.paint.text, align: options.align ?? 'left', enter: ctx.enter('pop'), count: { to: value } })],
  }
}

// One picture, `width` wide and 3:2 tall, aligned in its column.
function pictureBlock(picture: WrappedPicture, width: number, ctx: Ctx, options: { radius?: number; align?: 'left' | 'center'; gap?: number } = {}): Block {
  const height = Math.round(width * 1.5)
  return {
    h: height,
    w: width,
    gap: options.gap,
    make: (x, y, w) => [pictureNode(options.align === 'center' ? x + Math.round((w - width) / 2) : x, y, width, height, options.radius ?? 28, picture, ctx.paint, ctx.enter())],
  }
}

// Where `count` 2:3 boxes go in `area`: one row up to three, two columns for four, else three
// across. The grid is as large as fits, never wider than `maxWidth` a box, and centred; a
// partial last row is centred too.
export function pictureBoxes(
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

// Up to three posters in a row, `width` each; each rises on its own.
function postersRow(pictures: WrappedPicture[], width: number, gap: number, ctx: Ctx): Column | null {
  if (pictures.length === 0) return null
  const height = Math.round(width * 1.5)
  return {
    w: pictures.length * width + (pictures.length - 1) * gap,
    h: height,
    make: (x, y) => pictures.map((picture, index) => pictureNode(x + index * (width + gap), y, width, height, 24, picture, ctx.paint, ctx.enter())),
  }
}

// The slide's label, centred at the top.
function labelNode(label: string, ctx: Ctx): TextNode {
  return textNode([label], { x: MARGIN, y: LABEL_Y, w: CONTENT_W, weight: 700, size: 46, lineHeight: LABEL_LINE, color: ctx.paint.dim, align: 'center', enter: ctx.enter('fade') })
}

// A score as a line of its own, as large as fits `width`; none leaves the line empty.
function scoreNode(score: string, x: number, y: number, width: number, size: number, ctx: Ctx, enter: Entrance, align: 'center' | 'right' = 'center'): TextNode {
  return textNode(score ? [score] : [], { x, y, w: width, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align, enter })
}

// A score badge: a rounded plate with the score centred in it.
function scoreBadge(score: string, ctx: Ctx, options: { w?: number; h?: number; maxSize?: number; gap?: number } = {}): Block {
  const w = options.w ?? 260
  const h = options.h ?? 170
  return {
    h,
    w,
    gap: options.gap,
    make: (x, y) => {
      const size = fitFontSize(score, 900, options.maxSize ?? 120, 60, w - 40, ctx.measure)
      const enter = ctx.enter('pop')
      return [
        rectNode(x, y, w, h, 44, ctx.paint.badge, enter),
        textNode([score], { x, y: y + Math.round((h - size * 1.1) / 2), w, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align: 'center', enter }),
      ]
    },
  }
}

// ---- the slides -------------------------------------------------------------------------

function layoutOpening(slide: Extract<WrappedSlide, { kind: 'opening' }>, ctx: Ctx): { nodes: SceneNode[]; notice: Scene['notice'] } {
  const yearText = String(slide.year)
  const yearSize = fitFontSize(yearText, 900, 300, 120, 760, ctx.measure)
  const yearBlock = (align: 'left' | 'center'): Block =>
    linesBlock([yearText], ctx, { weight: 900, size: yearSize, lineHeight: yearSize, align, kind: 'pop' })
  const wrappedBlock = (align: 'left' | 'center', gap?: number): Block => linesBlock(['Wrapped'], ctx, { weight: 800, size: 140, lineHeight: 150, align, gap })

  if (slide.note) {
    const note = textBlock(slide.note, ctx, 1200, 2, { weight: 700, size: 56, lineHeight: 68, color: ctx.paint.dim, align: 'center' })
    return { nodes: centred(column([yearBlock('center'), wrappedBlock('center', 44), note])), notice: null }
  }

  // The words keep their place while the Wrapped is read: the period and the count have their
  // lines whether or not they are known yet, and the posters' area is the same whatever it holds.
  const wordsW = 760
  const gap = 82
  const areaW = CONTENT_W - wordsW - gap
  const words = column(
    [
      yearBlock('left'),
      wrappedBlock('left', 40),
      fittedLine(slide.period, ctx, { weight: 600, max: 44, min: 28, maxWidth: wordsW, lineHeightRatio: 1.27, color: ctx.paint.dim, reserve: true }),
      fittedLine(slide.countText, ctx, { weight: 700, max: 54, min: 32, maxWidth: wordsW, lineHeightRatio: 1.26, reserve: true }),
    ],
    wordsW,
  )
  const x = (SCENE_W - (wordsW + gap + areaW)) / 2
  const nodes = placeColumn(words, x)
  // The words' third node is the period line.
  const period = nodes[2]
  const notice = { x: period.x, y: period.y, w: wordsW }
  const count = slide.pictures.length
  const maxWidth = count === 1 ? 380 : count === 2 ? 330 : 250
  pictureBoxes(count, { x: x + wordsW + gap, y: BODY_TOP, w: areaW, h: BODY_H }, 24, maxWidth).forEach((box, index) => {
    nodes.push(pictureNode(box.x, box.y, box.w, box.h, 24, slide.pictures[index], ctx.paint, ctx.enter()))
  })
  return { nodes, notice }
}

function layoutHours(slide: Extract<WrappedSlide, { kind: 'hours' }>, ctx: Ctx): SceneNode[] {
  const blocks: Block[] = [
    figureBlock(slide.figure.value, ctx, { maxSize: 420, minSize: 96, maxWidth: CONTENT_W, align: 'center' }),
    linesBlock([slide.figure.unit], ctx, { weight: 800, size: 130, lineHeight: 144, align: 'center', gap: 40 }),
  ]
  if (slide.line) blocks.push(textBlock(slide.line, ctx, CONTENT_W, 2, { weight: 600, size: 56, lineHeight: 68, color: ctx.paint.dim, align: 'center' }))
  return [labelNode(slide.label, ctx), ...centred(column(blocks, CONTENT_W))]
}

function layoutSeries(slide: Extract<WrappedSlide, { kind: 'series' }>, ctx: Ctx): SceneNode[] {
  const textW = CONTENT_W - 460 - 100
  const words = column([
    fittedName(slide.name, ctx, { sizes: [92, 80, 68, 58], weight: 800, maxWidth: textW, maxLines: 2, lineHeightRatio: 1.12, gap: 40, kind: 'rise' }),
    figureBlock(slide.figure.value, ctx, { maxSize: 220, maxWidth: textW }),
    linesBlock([slide.figure.unit], ctx, { weight: 700, size: 68, lineHeight: 80, color: ctx.paint.dim, gap: 24 }),
    textBlock(slide.line, ctx, textW, 1, { weight: 600, size: 56, lineHeight: 68 }),
  ], 700)
  return [labelNode(slide.label, ctx), ...pair(column([pictureBlock(slide.picture, 460, ctx)]), words, 100)]
}

function layoutDay(slide: Extract<WrappedSlide, { kind: 'day' }>, ctx: Ctx): SceneNode[] {
  const leftW = 600
  const left = column(
    [
      figureBlock(slide.figure.value, ctx, { maxSize: 300, maxWidth: leftW }),
      linesBlock([slide.figure.unit], ctx, { weight: 800, size: 88, lineHeight: 100, gap: 16 }),
      textBlock(slide.date, ctx, leftW, 2, { weight: 700, size: 52, lineHeight: 64, color: ctx.paint.dim }),
    ],
    leftW,
  )
  const rowW = 900
  const rowH = 196
  const blocks: Block[] = slide.rows.map((row, index) => ({
    h: rowH,
    w: rowW,
    gap: index < slide.rows.length - 1 ? 20 : 28,
    make: (x, y) => {
      const textX = x + 14 + 120 + 30
      const textW = x + rowW - 30 - textX
      const { lines } = fitLines(row.title, fontOf(700, 44), textW, 2, ctx.measure)
      const textH = lines.length * 52 + 46
      const textY = y + Math.round((rowH - textH) / 2)
      const enter = ctx.enter()
      return [
        rectNode(x, y, rowW, rowH, 30, ctx.paint.tile, enter),
        pictureNode(x + 14, y + 8, 120, 180, 14, row.picture, ctx.paint, enter),
        textNode(lines, { x: textX, y: textY, w: textW, weight: 700, size: 44, lineHeight: 52, color: ctx.paint.text, enter }),
        textNode(row.detail ? [row.detail] : [], { x: textX, y: textY + lines.length * 52, w: textW, weight: 500, size: 38, lineHeight: 46, color: ctx.paint.dim, enter }),
      ]
    },
  }))
  if (slide.more) blocks.push(linesBlock([slide.more], ctx, { weight: 600, size: 44, lineHeight: 56, color: ctx.paint.dim, align: 'left' }))
  return [labelNode(slide.label, ctx), ...pair(left, column(blocks, rowW), 120)]
}

function layoutStreak(slide: Extract<WrappedSlide, { kind: 'streak' }>, ctx: Ctx): SceneNode[] {
  const posters = postersRow(slide.pictures, slide.pictures.length === 1 ? 320 : slide.pictures.length === 2 ? 290 : 260, 30, ctx)
  const leftW = posters ? CONTENT_W - posters.w - 100 : CONTENT_W
  const left = column(
    [
      figureBlock(slide.figure.value, ctx, { maxSize: 300, maxWidth: leftW }),
      fittedLine('days in a row', ctx, { weight: 800, max: 80, min: 50, maxWidth: leftW, lineHeightRatio: 1.15, gap: 28 }),
      textBlock(slide.dates, ctx, leftW, 2, { weight: 700, size: 52, lineHeight: 64, color: ctx.paint.dim, gap: 8 }),
      textBlock(slide.line, ctx, leftW, 1, { weight: 600, size: 52, lineHeight: 64 }),
    ],
    Math.min(leftW, 640),
  )
  return [labelNode(slide.label, ctx), ...pair(left, posters, 100)]
}

function layoutGroup(slide: Extract<WrappedSlide, { kind: 'group' }>, ctx: Ctx): SceneNode[] {
  const posters = postersRow(slide.pictures, 270, 30, ctx)
  const leftW = posters ? CONTENT_W - posters.w - 110 : CONTENT_W
  const left = column(
    [
      fittedName(slide.name, ctx, { sizes: [150, 124, 100, 80], weight: 900, maxWidth: leftW, maxLines: 2, lineHeightRatio: 1.1, gap: 32 }),
      textBlock(slide.line, ctx, leftW, 1, { weight: 700, size: 68, lineHeight: 80, color: ctx.paint.dim }),
    ],
    Math.min(leftW, 560),
  )
  return [labelNode(slide.label, ctx), ...pair(left, posters, 110)]
}

function layoutTake(slide: Extract<WrappedSlide, { kind: 'take' }>, ctx: Ctx): SceneNode[] {
  const tileW = 420
  const tileH = 300
  const tileGap = 40
  const rightW = tileW * 2 + tileGap
  const tile = (x: number, y: number, label: string, value: string): SceneNode[] => {
    const size = fitFontSize(value, 900, 150, 80, tileW - 40, ctx.measure)
    const enter = ctx.enter()
    return [
      rectNode(x, y, tileW, tileH, 36, ctx.paint.tile, enter),
      textNode([label], { x, y: y + 34, w: tileW, weight: 700, size: 40, lineHeight: 52, color: ctx.paint.dim, align: 'center', enter }),
      textNode([value], { x, y: y + 104, w: tileW, weight: 900, size, lineHeight: Math.round(size * 1.1), color: ctx.paint.text, align: 'center', enter }),
    ]
  }
  const right = column(
    [
      fittedName(slide.title, ctx, { sizes: [76, 66, 58], weight: 800, maxWidth: rightW, maxLines: 2, lineHeightRatio: 1.15, gap: 44, kind: 'rise' }),
      { h: tileH, w: rightW, gap: 44, make: (x, y) => [...tile(x, y, 'Me', slide.mine), ...tile(x + tileW + tileGap, y, 'MAL', slide.mal)] },
      fittedLine(slide.verdict, ctx, { weight: 800, max: 72, min: 48, maxWidth: rightW, lineHeightRatio: 1.17 }),
    ],
    rightW,
  )
  return [labelNode(slide.label, ctx), ...pair(column([pictureBlock(slide.picture, 440, ctx)]), right, 100)]
}

function layoutPick(slide: Extract<WrappedSlide, { kind: 'pick' }>, ctx: Ctx): SceneNode[] {
  const textW = CONTENT_W - 460 - 100
  const blocks: Block[] = [fittedName(slide.title, ctx, { sizes: [92, 80, 68, 58], weight: 900, maxWidth: textW, maxLines: 2, lineHeightRatio: 1.12, gap: 48, kind: 'rise' })]
  if (slide.score) blocks.push(scoreBadge(slide.score, ctx))
  return [labelNode(slide.label, ctx), ...pair(column([pictureBlock(slide.picture, 460, ctx)]), column(blocks, 640), 100)]
}

type Cell = { head: string | null; picture: WrappedPicture; title: string; score: string }

// The slides that set their anime in columns: each is a poster under an optional heading, with its
// title (two lines are always reserved, so every poster shares one top edge and every score
// another) and its score. The poster is as large as the body's height allows after the parts above
// and below the columns.
function cellColumns(
  cells: Cell[],
  ctx: Ctx,
  options: { colW: number; gap: number; posterW: number; headSize: number; headWeight: number; titleSize: number; titleWeight: number; scoreSize: number; above: Block[]; below: Block[]; aboveGap: number; belowGap: number },
): SceneNode[] {
  const headH = cells.some((cell) => cell.head !== null) ? Math.round(options.headSize * 1.25) + 18 : 0
  const titleLine = Math.round(options.titleSize * 1.2)
  const titleH = titleLine * 2
  const scoreH = Math.round(options.scoreSize * 1.1)
  const above = column(options.above)
  const below = column(options.below)
  const fixed = above.h + (above.h > 0 ? options.aboveGap : 0) + headH + 18 + titleH + 8 + scoreH + (below.h > 0 ? options.belowGap : 0) + below.h
  // Fewer columns are wider, and their posters larger.
  const colW = Math.min(options.colW, Math.floor((CONTENT_W - options.gap * (cells.length - 1)) / cells.length))
  const wanted = cells.length >= 5 ? options.posterW : cells.length === 4 ? options.posterW * 1.1 : options.posterW * 1.22
  const posterW = Math.min(Math.round(wanted), colW, Math.floor((BODY_H - fixed) / 1.5))
  const posterH = Math.round(posterW * 1.5)
  const total = cells.length * colW + (cells.length - 1) * options.gap
  const row: Block = {
    h: headH + posterH + 18 + titleH + 8 + scoreH,
    w: total,
    make: (x, y) => {
      const nodes: SceneNode[] = []
      cells.forEach((cell, index) => {
        const left = x + index * (colW + options.gap)
        const enter = ctx.enter()
        let top = y
        if (headH > 0) {
          nodes.push(textNode(cell.head ? [cell.head] : [], { x: left, y: top, w: colW, weight: options.headWeight, size: options.headSize, lineHeight: Math.round(options.headSize * 1.25), color: ctx.paint.dim, align: 'center', enter }))
          top += headH
        }
        nodes.push(pictureNode(left + Math.round((colW - posterW) / 2), top, posterW, posterH, Math.round(posterW / 14), cell.picture, ctx.paint, enter))
        top += posterH + 18
        const { lines } = fitLines(cell.title, fontOf(options.titleWeight, options.titleSize), colW, 2, ctx.measure)
        nodes.push(textNode(lines, { x: left, y: top, w: colW, weight: options.titleWeight, size: options.titleSize, lineHeight: titleLine, color: ctx.paint.text, align: 'center', enter }))
        top += titleH + 8
        nodes.push(scoreNode(cell.score, left, top, colW, options.scoreSize, ctx, enter))
      })
      return nodes
    },
  }
  const blocks = [...options.above.map((block, index) => (index === options.above.length - 1 ? { ...block, gap: options.aboveGap } : block)), row]
  if (options.below.length > 0) {
    row.gap = options.belowGap
    blocks.push(...options.below)
  }
  return centred(column(blocks, total))
}

function layoutSeasons(slide: Extract<WrappedSlide, { kind: 'seasons' }>, ctx: Ctx): SceneNode[] {
  const cells = slide.rows.map((row) => ({ head: row.season, picture: row.picture, title: row.title, score: row.score }))
  return [
    labelNode(slide.label, ctx),
    ...cellColumns(cells, ctx, { colW: 420, gap: 30, posterW: 280, headSize: 42, headWeight: 700, titleSize: 46, titleWeight: 800, scoreSize: 72, above: [], below: [], aboveGap: 0, belowGap: 0 }),
  ]
}

function layoutRewatched(slide: Extract<WrappedSlide, { kind: 'rewatched' }>, ctx: Ctx): SceneNode[] {
  const cells = slide.rows.map((row) => ({ head: null, picture: row.picture, title: row.title, score: row.score }))
  const count = figureBlock(slide.figure.value, ctx, { maxSize: 150, maxWidth: 700, align: 'center' })
  const unit = linesBlock([slide.figure.unit], ctx, { weight: 800, size: 60, lineHeight: 72, align: 'center' })
  // The count and its word share one line, as a pair centred on the slide.
  const headline: Block = {
    h: count.h,
    w: count.w + 24 + unit.w,
    make: (x, y, w) => {
      const left = x + Math.round((w - (count.w + 24 + unit.w)) / 2)
      const [countNode] = count.make(left, y, count.w)
      const [unitNode] = unit.make(left + count.w + 24, y + count.h - unit.h - 12, unit.w)
      return [countNode, unitNode]
    },
  }
  const below: Block[] = slide.more ? [linesBlock([slide.more], ctx, { weight: 600, size: 44, lineHeight: 56, color: ctx.paint.dim, align: 'center' })] : []
  return [
    labelNode(slide.label, ctx),
    ...cellColumns(cells, ctx, { colW: 420, gap: 28, posterW: 240, headSize: 0, headWeight: 700, titleSize: 42, titleWeight: 700, scoreSize: 64, above: [headline], below, aboveGap: 30, belowGap: 20 }),
  ]
}

function layoutTopFive(slide: Extract<WrappedSlide, { kind: 'topFive' }>, ctx: Ctx): SceneNode[] {
  const cells = slide.rows.map((row) => ({ head: String(row.place), picture: row.picture, title: row.title, score: row.score }))
  return [
    labelNode(slide.label, ctx),
    ...cellColumns(cells, ctx, { colW: 420, gap: 28, posterW: 270, headSize: 56, headWeight: 900, titleSize: 42, titleWeight: 800, scoreSize: 68, above: [], below: [], aboveGap: 0, belowGap: 0 }),
  ]
}

function layoutSummary(slide: Extract<WrappedSlide, { kind: 'summary' }>, ctx: Ctx): SceneNode[] {
  const yearText = `${slide.year} Wrapped`
  const yearSize = fitFontSize(yearText, 900, 108, 80, CONTENT_W, ctx.measure)
  const header = column(
    [
      linesBlock([yearText], ctx, { weight: 900, size: yearSize, lineHeight: Math.round(yearSize * 1.06), align: 'center', kind: 'pop', gap: 10 }),
      linesBlock([slide.period], ctx, { weight: 600, size: 40, lineHeight: 50, color: ctx.paint.dim, align: 'center' }),
      linesBlock([slide.countText], ctx, { weight: 700, size: 44, lineHeight: 56, align: 'center' }),
    ],
    CONTENT_W,
  )

  // The Top show's picture, with the column beside it: its name, then the Top 5's titles.
  let left: Column | null = null
  if (slide.topShow || slide.topFive.length > 0) {
    const posterW = 220
    const posterH = Math.round(posterW * 1.5)
    const textW = 470
    const x0 = slide.topShow ? posterW + 36 : 0
    const parts: Block[] = []
    if (slide.topShow) {
      parts.push(
        linesBlock(['Top show'], ctx, { weight: 700, size: 34, lineHeight: 44, color: ctx.paint.dim }),
        { ...textBlock(slide.topShow.title, ctx, textW, 2, { weight: 800, size: 48, lineHeight: 58 }), gap: 24 },
      )
    }
    if (slide.topFive.length > 0) {
      parts.push(linesBlock([`Top ${slide.topFive.length}`], ctx, { weight: 700, size: 34, lineHeight: 44, color: ctx.paint.dim }))
      slide.topFive.forEach((title, index) => {
        parts.push(textBlock(`${index + 1}. ${title}`, ctx, textW, 1, { weight: 600, size: 38, lineHeight: 50 }))
      })
    }
    const text = column(parts)
    const picture = slide.topShow
    left = {
      w: x0 + text.w,
      h: Math.max(text.h, picture ? posterH : 0),
      make: (x, y) => [
        ...(picture ? [pictureNode(x, y, posterW, posterH, 22, picture.picture, ctx.paint, ctx.enter())] : []),
        ...text.make(x + x0, y),
      ],
    }
  }

  // The year's figures, two across.
  let right: Column | null = null
  if (slide.figures.length > 0) {
    const cellW = 400
    const cellH = 156
    const cellGap = 18
    const rows = Math.ceil(slide.figures.length / 2)
    const columns = slide.figures.length === 1 ? 1 : 2
    right = {
      w: columns * cellW + (columns - 1) * cellGap,
      h: rows * cellH + (rows - 1) * cellGap,
      make: (x, y) =>
        slide.figures.flatMap((figure, index) => {
          const cellX = x + (index % 2) * (cellW + cellGap)
          const cellY = y + Math.floor(index / 2) * (cellH + cellGap)
          const { lines } = fitLines(figure.value, fontOf(800, 42), cellW - 48, 2, ctx.measure)
          const enter = ctx.enter()
          return [
            rectNode(cellX, cellY, cellW, cellH, 28, ctx.paint.tile, enter),
            textNode([figure.label], { x: cellX + 24, y: cellY + 14, w: cellW - 48, weight: 700, size: 30, lineHeight: 38, color: ctx.paint.dim, enter }),
            textNode(lines, { x: cellX + 24, y: cellY + 14 + 38 + (lines.length === 1 ? 14 : 0), w: cellW - 48, weight: 800, size: 42, lineHeight: 50, color: ctx.paint.text, enter }),
          ]
        }),
    }
  }

  const rest = left || right ? 34 : 0
  const body = { h: Math.max(left?.h ?? 0, right?.h ?? 0) }
  const total = header.h + rest + body.h
  const top = BODY_TOP + Math.max(0, Math.round((BODY_H - total) / 2))
  const nodes = header.make(MARGIN, top)
  const lower = top + header.h + rest
  const lowerCol = (col: Column | null, x: number) => (col ? col.make(Math.round(x), lower + Math.round((body.h - col.h) / 2)) : [])
  if (left && right) {
    const x = (SCENE_W - (left.w + 90 + right.w)) / 2
    nodes.push(...lowerCol(left, x), ...lowerCol(right, x + left.w + 90))
  } else if (left || right) {
    const only = (left ?? right) as Column
    nodes.push(...lowerCol(only, (SCENE_W - only.w) / 2))
  }
  return nodes
}

// ---- the scene --------------------------------------------------------------------------

// A slide on the 1920 x 1080 grid, signed at the foot.
export function layoutSlide(slide: WrappedSlide, measure: Measure): Scene {
  const paint = paintFor(slide.key)
  const ctx: Ctx = { measure, paint, enter: entranceClock() }
  let nodes: SceneNode[]
  let notice: Scene['notice'] = null
  switch (slide.kind) {
    case 'opening': {
      const opening = layoutOpening(slide, ctx)
      nodes = opening.nodes
      notice = opening.notice
      break
    }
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
    textNode([wrappedSignature(slide.year)], { x: MARGIN, y: SIGNATURE_Y, w: CONTENT_W, weight: 600, size: 30, lineHeight: SIGNATURE_LINE, color: paint.dim, align: 'center', enter: { kind: 'fade', delay: 300 } }),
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
      glowX: 0.84,
      glowY: 0.14,
      glowRadius: 0.55,
    },
    notice,
    nodes,
  }
}

// Every text line of a scene in drawing order, which is what the slide must show line for line.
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

// The glow's centre and radius in pixels over a box of `width` x `height`.
export function glowGeometry(bg: SceneBackground, width: number, height: number): { x: number; y: number; radius: number } {
  return { x: bg.glowX * width, y: bg.glowY * height, radius: bg.glowRadius * Math.max(width, height) }
}
