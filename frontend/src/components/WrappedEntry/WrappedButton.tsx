import { wrappedName } from '../../utils/wrapped.ts'
import { useWrappedOffer } from './useWrappedOffer.ts'
import { WrappedLink } from './WrappedLink.tsx'
import './WrappedButton.css'

const TYPEFACES = ["italic 400 16px 'Instrument Serif'"]

// My list's and the yearly recap's way into a Wrapped (redesign-wrapped-scenes design.md D15): the bar,
// small enough for a row of controls, and `round` among round ones. It leads to the start screen. Without
// a `year` it is the current year's; the recap passes the year of the yearly recap it is on.
export function WrappedButton({ year, round = false }: { year?: number; round?: boolean }) {
  const offer = useWrappedOffer(year)
  if (!offer.offered) return null
  return (
    <WrappedLink year={offer.year} className={`wrapped-button${round ? ' wrapped-button--round' : ''}`} typefaces={TYPEFACES}>
      <span className="wrapped-button__name">{wrappedName(offer.year)}</span>
    </WrappedLink>
  )
}
