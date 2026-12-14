import { useEffect, useRef, useState, type CSSProperties } from 'react'
import { useWrappedYears } from '../../hooks/useWrappedYears.ts'
import { wrappedAvailable, wrappedName } from '../../utils/wrapped.ts'
import { unlockWrappedMusic } from './musicEngine.ts'
import { paintFor } from './palette.ts'
import { WrappedPlayer } from './WrappedPlayer.tsx'
import './WrappedEntry.css'

// The controls that open a Wrapped (add-year-wrapped design.md D3, D14). Each owns its open
// flag, the element it was opened from and the player it opens, and each presses the music
// awake (`unlockWrappedMusic`) in the press itself: the press that opens a Wrapped counts as
// pressing play for its music.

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

// The open flag and the element to return focus to when the player closes.
function useWrappedOpener() {
  const [open, setOpen] = useState(false)
  const triggerRef = useRef<HTMLButtonElement | null>(null)
  const wasOpen = useRef(false)
  useEffect(() => {
    // Without scrolling: the page stays exactly where it was, even when the control is off screen.
    if (wasOpen.current && !open) triggerRef.current?.focus({ preventScroll: true })
    wasOpen.current = open
  }, [open])
  return {
    open,
    close: () => setOpen(false),
    triggerRef,
    pressProps: {
      onPointerDownCapture: () => unlockWrappedMusic(),
      onClick: () => {
        unlockWrappedMusic()
        setOpen(true)
      },
    },
  }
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
  const opener = useWrappedOpener()
  return (
    <>
      {offered && (
        <button
          ref={opener.triggerRef}
          type="button"
          className="wrapped-banner"
          style={{ '--wrapped-banner-from': BANNER_PAINT.from, '--wrapped-banner-to': BANNER_PAINT.to } as CSSProperties}
          {...opener.pressProps}
        >
          <span className="wrapped-banner__mark">
            <PlayMark />
          </span>
          <span className="wrapped-banner__name">{wrappedName(year)}</span>
        </button>
      )}
      {opener.open && <WrappedPlayer year={year} onClose={opener.close} />}
    </>
  )
}

// A page's own Wrapped control: my list draws it as its page-action button, and the recap as
// its Browse the year-shaped pill, through `className`. Without a `year` it is the current
// year's window entry; the recap passes the year of the yearly recap it is on.
export function WrappedButton({ year, className }: { year?: number; className?: string }) {
  const offer = useWrappedOffer(year)
  const opener = useWrappedOpener()
  return (
    <>
      {offer.offered && (
        <button ref={opener.triggerRef} type="button" className={className} {...opener.pressProps}>
          <PlayMark />
          {wrappedName(offer.year)}
        </button>
      )}
      {opener.open && <WrappedPlayer year={offer.year} onClose={opener.close} />}
    </>
  )
}
