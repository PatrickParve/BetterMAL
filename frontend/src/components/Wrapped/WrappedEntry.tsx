import { useState, type CSSProperties } from 'react'
import { Link } from 'react-router-dom'
import { useWrappedYears } from '../../hooks/useWrappedYears.ts'
import { wrappedAvailable, wrappedName, wrappedPath } from '../../utils/wrapped.ts'
import { unlockWrappedMusic } from './musicEngine.ts'
import { paintFor } from './palette.ts'
import './WrappedEntry.css'

// The controls that open a Wrapped (add-year-wrapped design.md D3, D14;
// make-wrapped-a-full-screen-page design.md D5). Each is a link to the year's own page, so it
// opens in a new tab like any link, and each presses the music awake (`unlockWrappedMusic`) in
// the press itself: the press that opens a Wrapped counts as pressing play for its music. The
// page is in the same document, and the two audio elements are shared at module level, so the
// unlock still holds when it mounts.

// Whether an entry is offered, and for which year. With no `year` it is a window entry (Home,
// the profile, my list): the current year's Wrapped, offered from 20 to 31 December, drawn at
// first paint and withdrawn only once the years read has answered without that year, so a page
// never moves for it. With a `year` it is the recap's own: drawn once the read lists that year
// and the year is available.
function useWrappedOffer(year?: number): { year: number; offered: boolean } {
  // The page reads today once, as it mounts.
  const [today] = useState(() => new Date())
  const windowEntry = year === undefined
  const offeredYear = year ?? today.getFullYear()
  const available = wrappedAvailable(offeredYear, today)
  const years = useWrappedYears(windowEntry ? available : true)
  const listed = years?.some((entry) => entry.year === offeredYear) ?? false
  return { year: offeredYear, offered: available && (windowEntry ? years === null || listed : listed) }
}

// The press that opens a Wrapped, on the link itself. On pointer down, in the capture phase, as
// well as on click, so a press that ends elsewhere or is made by key still counts.
const PRESS_PROPS = {
  onPointerDownCapture: () => unlockWrappedMusic(),
  onClick: () => unlockWrappedMusic(),
}

function PlayMark() {
  return (
    <svg viewBox="0 0 24 24" width="14" height="14" fill="currentColor" aria-hidden="true">
      <path d="M8 5.5v13a1 1 0 0 0 1.5.86l10.5-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5Z" />
    </svg>
  )
}

const BANNER_PAINT = paintFor('opening')

// Home's and the profile's banner: the full content width, "2026 Wrapped" and a play mark on
// the Wrapped's own colours, with white text in both themes.
export function WrappedBanner() {
  const { year, offered } = useWrappedOffer()
  if (!offered) return null
  return (
    <Link
      to={wrappedPath(year)}
      className="wrapped-banner"
      style={{ '--wrapped-banner-from': BANNER_PAINT.from, '--wrapped-banner-to': BANNER_PAINT.to } as CSSProperties}
      {...PRESS_PROPS}
    >
      <span className="wrapped-banner__mark">
        <PlayMark />
      </span>
      <span className="wrapped-banner__name">{wrappedName(year)}</span>
    </Link>
  )
}

// A page's own Wrapped control: my list draws it as its page-action button, and the recap as
// its Browse the year-shaped pill, through `className`. Without a `year` it is the current
// year's window entry; the recap passes the year of the yearly recap it is on.
export function WrappedButton({ year, className }: { year?: number; className?: string }) {
  const offer = useWrappedOffer(year)
  if (!offer.offered) return null
  return (
    <Link to={wrappedPath(offer.year)} className={className} {...PRESS_PROPS}>
      <PlayMark />
      {wrappedName(offer.year)}
    </Link>
  )
}
