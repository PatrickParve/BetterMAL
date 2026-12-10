import type { ReactNode } from 'react'

// One row of a side's list: its rank, a name cut short with an ellipsis when its
// column is too narrow (the whole name on hover and to assistive technology), and
// the row's figure.
export type SideBySideRow = { key: string; label: string; meta: string }

export type StatsFamily = 'genre' | 'studio' | 'year' | 'season'

// Two lists side by side, Mine left and Theirs right as on the cards, each in a panel
// tinted in its side's colour (comparison-stats "Each box names its two sides"): Top
// genres, Top studios, Favourite years and Favourite seasons. A side with nothing to list says so in a few words. Nothing in it
// is a link (comparison-stats "The stats are compact").
export function SideBySideList({
  title,
  family,
  mine,
  theirs,
  emptyText,
  controls,
}: {
  title: string
  family: StatsFamily
  mine: readonly SideBySideRow[]
  theirs: readonly SideBySideRow[]
  emptyText: string
  controls?: ReactNode
}) {
  return (
    <section className={`compare-stats__box family--${family}`}>
      <h2 className="section-band">{title}</h2>
      {controls}
      <div className="compare-stats__sides">
        <SideColumn side="mine" rows={mine} emptyText={emptyText} />
        <SideColumn side="theirs" rows={theirs} emptyText={emptyText} />
      </div>
    </section>
  )
}

export function SideHeading({ side }: { side: 'mine' | 'theirs' }) {
  return <h3 className={`compare-stats__side-title compare-stats__side-title--${side}`}>{side === 'mine' ? 'Mine' : 'Theirs'}</h3>
}

function SideColumn({ side, rows, emptyText }: { side: 'mine' | 'theirs'; rows: readonly SideBySideRow[]; emptyText: string }) {
  return (
    <div className={`compare-stats__side compare-stats__side--${side}`}>
      <SideHeading side={side} />
      {rows.length === 0 ? (
        <p className="compare-stats__empty">{emptyText}</p>
      ) : (
        <ol className="compare-stats__list">
          {rows.map((row, index) => (
            <li key={row.key} className="compare-stats__item">
              <span className="compare-stats__rank">#{index + 1}</span>
              <span className="compare-stats__name" title={row.label}>
                {row.label}
              </span>
              <span className="compare-stats__meta">{row.meta}</span>
            </li>
          ))}
        </ol>
      )}
    </div>
  )
}
