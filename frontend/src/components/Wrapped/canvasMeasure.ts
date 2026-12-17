import type { Measure } from './layout.ts'

// The browser's own text measurer: a canvas 2D context's `measureText` set to the font the
// scene names, which is the font string the DOM scene sets, so a line the layout breaks to
// fit is a line the scene draws to fit (add-year-wrapped design.md D8).
//
// Chrome's canvas, left at its default text rendering, does not kern a period against the space
// after it ("1. Title"), where the DOM does, so a line measured that way came out a little
// wider (2.7 px for each ". " at 46 px) than the DOM sets it. `geometricPrecision` shapes the
// whole line as the DOM does and the two agree. Browsers that do not know the property ignore
// it, and WebKit agrees without it.
export function createCanvasMeasure(): Measure {
  const context = document.createElement('canvas').getContext('2d')
  if (!context) throw new Error('The browser has no canvas to measure text with.')
  context.textRendering = 'geometricPrecision'
  return (text, font) => {
    context.font = font
    return context.measureText(text).width
  }
}
