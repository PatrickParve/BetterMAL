import { useRef } from 'react'
import { getWrappedStory, type ScoreSettings } from '../../api/client.ts'
import { useScoreVisibility } from '../../context/ScoreVisibilityContext.tsx'
import { wrappedSignature } from '../../utils/wrapped.ts'
import { openEdition } from '../../wrapped/editions/index.ts'
import { startsWrapped } from '../../wrapped/stage/fullScreen.ts'
import { useWrappedOffer } from './useWrappedOffer.ts'
import { WrappedLink } from './WrappedLink.tsx'
import './WrappedBar.css'

const TYPEFACES = ["600 16px 'Archivo'", "italic 400 16px 'Instrument Serif'"]

// Home's and the profile's way into the year's Wrapped (redesign-wrapped-scenes design.md D10): its
// start screen, small. A plain press starts the Wrapped itself, in the full screen and with its music;
// one that opens it in another tab is a link's, and leads to the start screen there.
export function WrappedBar() {
  const { year, offered } = useWrappedOffer()
  return offered ? <Bar year={year} /> : null
}

function Bar({ year }: { year: number }) {
  const scores = useScoreVisibility()
  const fetched = useRef(false)
  // Pointed at or focused, a press is likely.
  const fetchOnce = () => {
    if (fetched.current) return
    fetched.current = true
    fetchAhead(year, scores)
  }
  return (
    <WrappedLink
      year={year}
      className="wrapped-bar"
      typefaces={TYPEFACES}
      onPointerEnter={fetchOnce}
      onFocus={fetchOnce}
      {...startsWrapped}
    >
      <span className="wrapped-bar__words">
        <span className="wrapped-bar__name">{wrappedSignature(year)}</span>{' '}
        <span className="wrapped-bar__line">Your {year} is ready.</span>
      </span>
    </WrappedLink>
  )
}

// What a press needs before anything can play. The page asks for the story again, unless this read is
// still under way: the list may have changed by then, and the backend has its answer ready. What fails
// here fails there too, and the page is where it is told.
function fetchAhead(year: number, scores: ScoreSettings): void {
  void Promise.allSettled([import('../../wrapped/stage/Stage.tsx'), openEdition(year), getWrappedStory(year, scores)])
}
