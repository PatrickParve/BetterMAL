import { useEffect, useState } from 'react'
import '../../wrapped/stage/typefaces.css'

// Once a typeface is there, it is for as long as the app is open, and the next words have it at once.
const here = new Set<string>()

// What words can be written in: null until their typefaces are there, for a second at most. After that
// they stay plain, so that nothing moves when the typefaces come after all.
export function useLettering(typefaces: string[]): 'theirs' | 'plain' | null {
  const [lettering, setLettering] = useState<'theirs' | 'plain' | null>(() => (typefaces.every((one) => here.has(one)) ? 'theirs' : null))
  useEffect(() => {
    const settle = (on: 'theirs' | 'plain') => setLettering((was) => was ?? on)
    const late = setTimeout(() => settle('plain'), 1000)
    Promise.all(typefaces.map((one) => document.fonts.load(one))).then(
      (found) => {
        // One that has already failed WebKit doesn't refuse: it finds none.
        if (!found.every((faces) => faces.length)) return settle('plain')
        typefaces.forEach((one) => here.add(one))
        settle('theirs')
      },
      () => settle('plain'),
    )
    return () => clearTimeout(late)
  }, [typefaces])
  return lettering
}
