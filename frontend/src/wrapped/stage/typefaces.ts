// A Wrapped's typefaces (redesign-wrapped-engine design.md D11). They have to be there before its
// scenes are laid out: `pieces/fitText.ts` measures with them.
import './typefaces.css'

const FACES = ["400 16px 'Instrument Serif'", "italic 400 16px 'Instrument Serif'", "600 16px 'Archivo'", "600 16px 'Archivo Wide'"]

// Loads the files that hold the letters of `text`. One that can't be had is done without.
export async function loadTypefaces(text: string): Promise<void> {
  const letters = [...new Set(`${text}${text.toUpperCase()}…`)].join('')
  await Promise.allSettled(FACES.map((face) => document.fonts.load(face, letters)))
}
