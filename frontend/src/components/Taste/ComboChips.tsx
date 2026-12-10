import { Fragment } from 'react'
import './ComboChips.css'

// A combination's genres as chips joined by "+", in the order given (alphabetical,
// as the taste stats name them). The chips wrap onto a further line rather than
// being cut. Inside the profile's Favourite combos links, and plain on the compare
// page (add-compare-stats design.md D9).
export function ComboChips({ genres }: { genres: readonly string[] }) {
  return (
    <span className="favourite-combos__chips">
      {genres.map((genre, index) => (
        <Fragment key={genre}>
          {index > 0 && (
            <span className="favourite-combos__plus" aria-hidden="true">
              +
            </span>
          )}
          <span className="favourite-combos__chip">{genre}</span>
        </Fragment>
      ))}
    </span>
  )
}
