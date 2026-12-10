import type { TasteComboDto } from '../../api/types.ts'
import { ComboChips } from '../Taste/ComboChips.tsx'
import { SideHeading } from './SideBySideList.tsx'

// Favourite combos for both sides: each side's five most-watched genre trios, the
// genres as the profile's chips, which wrap onto a further line rather than being cut
// (comparison-stats "A name too long for its column is cut short"), and how many of
// that side's anime carry all three.
export function SideBySideCombos({ mine, theirs }: { mine: readonly TasteComboDto[]; theirs: readonly TasteComboDto[] }) {
  return (
    <section className="compare-stats__box family--genre">
      <h2 className="section-band">Favourite combos</h2>
      <div className="compare-stats__sides">
        <ComboColumn side="mine" combos={mine} />
        <ComboColumn side="theirs" combos={theirs} />
      </div>
    </section>
  )
}

function ComboColumn({ side, combos }: { side: 'mine' | 'theirs'; combos: readonly TasteComboDto[] }) {
  return (
    <div className={`compare-stats__side compare-stats__side--${side}`}>
      <SideHeading side={side} />
      {combos.length === 0 ? (
        <p className="compare-stats__empty">No combos</p>
      ) : (
        <ol className="compare-stats__list">
          {combos.map((combo) => (
            <li key={combo.genres.join('\u001f')} className="compare-stats__combo" aria-label={`${combo.genres.join(', ')}: ${combo.animeCount} anime`}>
              <ComboChips genres={combo.genres} />
              <span className="compare-stats__combo-count">{combo.animeCount}</span>
            </li>
          ))}
        </ol>
      )}
    </div>
  )
}
