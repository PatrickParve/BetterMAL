import { density } from '../stage/fit.ts'

// The second drawing of a small card (`Small` in pieces/pieces.tsx), which shows once the view is far away: its
// picture once more, in twice the px it is seen with when its scene is at rest. A browser draws a card in many more,
// and when it shrinks such a drawing, thin lines break into dots. With fewer than twice they turn soft.
const TWICE = 2

// Hundreds can be due at once, so a frame is given a few of them, and no more than so many ms: Safari draws them in
// another process, whose time isn't seen here. None is made for so many ms after a change of scenes, which has enough to
// do. Safari never shows one that was made in the very frame its scene comes on in.
const A_FRAME = 4
const AT_MOST = 3
const CHANGE = 1000
const waiting = new Set<Element>()
let next = 0
let until = 0

// Draws it for this picture, if the picture has one that isn't drawn for this window yet.
export function drawFar(picture: Element): void {
  if (!(picture.nextElementSibling instanceof HTMLCanvasElement)) return
  waiting.add(picture)
  next ||= requestAnimationFrame(drawSome)
}

// Those that are due wait: the scenes are changing, or the window is.
export function holdFar(): void {
  until = performance.now() + CHANGE
}

function drawSome(): void {
  const from = performance.now()
  let made = 0
  if (from >= until) {
    for (const picture of waiting) {
      waiting.delete(picture)
      draw(picture as HTMLImageElement, picture.nextElementSibling as HTMLCanvasElement)
      if (++made === A_FRAME || performance.now() - from > AT_MOST) break
    }
  }
  next = waiting.size > 0 ? requestAnimationFrame(drawSome) : 0
}

function draw(picture: HTMLImageElement, far: HTMLCanvasElement): void {
  const card = far.parentElement!.style
  const px = TWICE * Number(card.getPropertyValue('--rest')) * density
  const [width, height] = [card.width, card.height].map((length) => Math.max(1, Math.round(parseFloat(length) * px)))
  if (far.width === width && far.height === height) return
  far.width = width
  far.height = height
  // The hint has the processor draw it. WebKit's graphics chip shrinks a picture as roughly as it does a layer.
  const drawing = far.getContext('2d', { willReadFrequently: true })
  if (!drawing) return
  // As `object-fit: cover` lays the picture into its card.
  const cover = Math.max(width / picture.naturalWidth, height / picture.naturalHeight)
  const [w, h] = [picture.naturalWidth * cover, picture.naturalHeight * cover]
  drawing.imageSmoothingQuality = 'high'
  drawing.drawImage(picture, (width - w) / 2, (height - h) / 2, w, h)
}

// Draws those on the page anew when the window has changed its size.
export function fitFar(root: Element): void {
  holdFar()
  for (const picture of root.querySelectorAll('.there:has(+ .far)')) drawFar(picture)
}
