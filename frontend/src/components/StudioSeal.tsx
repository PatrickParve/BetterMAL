import { useId } from 'react'
import { studioInitial } from '../utils/anime.ts'
import './StudioSeal.css'

// The lettering's circle (its baseline), in the seal's 80-unit box, and its length, which
// the lettering is spread to fill so the words meet evenly all the way round.
const LETTERING_RADIUS = 30.4
const LETTERING_LENGTH = 2 * Math.PI * LETTERING_RADIUS
const LETTERING = 'ANIMATION STUDIO · ANIMATION STUDIO · '

// A studio's mark (add-studio-pages design.md D15), flat in the studio family's colour: the
// name's first letter on a disc, ringed by a hairline. The large seal, a studio page's
// header, sets "Animation studio" round it between the disc and the ring, as a stamp does;
// the small one (search suggestions, Works often with) is the disc and the ring alone. It
// is drawn to the size its class gives it and says nothing to assistive technology, which
// reads the name beside it.
export function StudioSeal({ name, small = false, className }: { name: string; small?: boolean; className?: string }) {
  // An id of plain letters for the lettering's circle, so its reference resolves alike in
  // every engine whatever useId's own characters are.
  const lettering = `studio-seal-${useId().replace(/[^A-Za-z0-9]/g, '')}`
  const classes = ['studio-seal', 'family--studio', small ? 'studio-seal--small' : null, className].filter(Boolean).join(' ')
  const initial = studioInitial(name)
  if (small) {
    return (
      <svg className={classes} viewBox="0 0 32 32" aria-hidden="true" focusable="false">
        <circle className="studio-seal__ring" cx="16" cy="16" r="15.25" strokeWidth="1.3" />
        <circle className="studio-seal__disc" cx="16" cy="16" r="11.6" />
        <text className="studio-seal__initial" x="16" y="16" dy="0.35em" textAnchor="middle" fontSize="13">
          {initial}
        </text>
      </svg>
    )
  }
  const r = LETTERING_RADIUS
  return (
    <svg className={classes} viewBox="0 0 80 80" aria-hidden="true" focusable="false">
      <defs>
        <path id={lettering} d={`M40 40m-${r} 0a${r} ${r} 0 1 1 ${2 * r} 0a${r} ${r} 0 1 1 -${2 * r} 0`} />
      </defs>
      <circle className="studio-seal__ring" cx="40" cy="40" r="39" strokeWidth="1.6" />
      {/* Spaces kept as written, the last one too, so the words meet across the seam as
          they do halfway round. */}
      <text className="studio-seal__lettering" fontSize="7.2" xmlSpace="preserve">
        <textPath href={`#${lettering}`} textLength={LETTERING_LENGTH.toFixed(2)} lengthAdjust="spacing">
          {LETTERING}
        </textPath>
      </text>
      <circle className="studio-seal__disc" cx="40" cy="40" r="22.5" />
      <text className="studio-seal__initial" x="40" y="40" dy="0.35em" textAnchor="middle" fontSize="25">
        {initial}
      </text>
    </svg>
  )
}
