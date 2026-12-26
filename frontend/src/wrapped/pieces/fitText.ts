// Words in the space they have (redesign-wrapped-engine design.md D1). A title of any length is
// broken into as few lines as it needs, else made smaller, else cut. Every line's end is decided
// here, once, so the words break at the same places in every window and browser.

// A typeface as the stylesheet sets it, to be measured on a canvas.
export interface Face {
  // The canvas's `font` around the size, and what `letter-spacing` adds to each letter, in em.
  before: string
  family: string
  spacing: number
  caps?: boolean
}

export const DISPLAY: Face = { before: '400', family: "'Instrument Serif', Georgia, serif", spacing: -0.005 }
export const DISPLAY_ITALIC: Face = { ...DISPLAY, before: 'italic 400' }
export const LABEL: Face = {
  before: '600',
  family: "'Archivo Wide', 'Helvetica Neue', Arial, sans-serif",
  spacing: 0.28,
  caps: true,
}

export interface Box {
  width: number
  height: number
  // The size it is meant to have, and the smallest it may get before it is cut.
  size: number
  smallest: number
  // The height of a line for its size.
  leading: number
}

export interface Fitted {
  lines: string[]
  size: number
  // What the lines take of the box.
  width: number
  height: number
}

// Letters are measured at this size; their widths grow with it.
const MEASURED = 100
// A hair to spare, for rounding.
const SPARE = 0.998

let canvas: CanvasRenderingContext2D | null = null

// How wide a line is for a size of 1. Piece by piece, because WebKit draws no letters closer
// together across a space or a dash, and with every f kept apart from the next letter, because
// spaced letters are never joined into one while a canvas joins them. So a line may be drawn
// narrower than this, not wider.
function widthOf(line: string, face: Face): number {
  canvas ??= document.createElement('canvas').getContext('2d')!
  canvas.font = `${face.before} ${MEASURED}px ${face.family}`
  const shown = face.caps ? line.toUpperCase() : line
  let width = 0
  for (const piece of shown.replace(/f(?=[fijl])/g, 'f\u200c').split(/(?= )|(?<= )|(?<=[-–—])/)) width += canvas.measureText(piece).width
  return width / MEASURED + face.spacing * [...shown].length
}

// The typefaces must have loaded, or it measures the ones that stand in for them.
export function fitText(text: string, box: Box, face: Face): Fitted {
  // A dash that stands alone stays with the word before it, so that no line begins with one.
  const words = text.trim().split(/\s+(?![-–—](?:\s|$))/)
  for (let size = box.size; ; size = Math.max(box.smallest, size - Math.max(0.5, size * 0.02))) {
    const wide = (box.width * SPARE) / size
    const room = Math.max(1, Math.floor(box.height / (size * box.leading) + 1e-6))
    const lines = breakLines(words, wide, face)
    const fits = lines.length <= room && lines.every((line) => widthOf(line, face) <= wide)
    if (fits || size <= box.smallest) {
      const shown = fits ? evenLines(words, lines, wide, face) : cutLines(lines, room, wide, face)
      const width = Math.max(...shown.map((line) => widthOf(line, face))) * size
      return { lines: shown, size, width, height: shown.length * size * box.leading }
    }
  }
}

function breakLines(words: string[], wide: number, face: Face): string[] {
  const lines: string[] = []
  let line = ''
  for (const word of words) {
    const longer = line ? `${line} ${word}` : word
    if (line && widthOf(longer, face) > wide) {
      lines.push(line)
      line = word
    } else line = longer
  }
  return [...lines, line]
}

// As many lines, but all about as long, so that no word is left alone on the last one: those of
// the narrowest box that takes no more of them.
function evenLines(words: string[], lines: string[], wide: number, face: Face): string[] {
  if (lines.length === 1) return lines
  let best = lines
  let [narrow, enough] = [0, wide]
  for (let i = 0; i < 9; i++) {
    const middle = (narrow + enough) / 2
    const tried = breakLines(words, middle, face)
    if (tried.length <= lines.length && tried.every((line) => widthOf(line, face) <= middle)) [best, enough] = [tried, middle]
    else narrow = middle
  }
  return best
}

// The lines there is room for, each no wider than the box, the last ending in "…".
function cutLines(lines: string[], room: number, wide: number, face: Face): string[] {
  const shown = lines.slice(0, room)
  const short = (line: string) => {
    const letters = [...line]
    const cut = () => `${letters.join('').trimEnd()}…`
    while (letters.length > 1 && widthOf(cut(), face) > wide) letters.pop()
    return cut()
  }
  return shown.map((line, i) => (widthOf(line, face) > wide || (i === shown.length - 1 && lines.length > room) ? short(line) : line))
}
