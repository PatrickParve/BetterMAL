import { useLayoutEffect, useRef, type CSSProperties, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Modal } from './Modal.tsx'
import { RowPicture } from './RowPicture.tsx'
import './RankingOverlay.css'

// The section colour families a ranking can be drawn in (section-colour-language):
// the year and season rankings, and the genre and studio lists of
// add-genre-and-studio-stats.
export type RankingFamily = 'year' | 'season' | 'genre' | 'studio'

export type RankingOverlayRow = {
  key: string
  label: string
  meta: string
  to: string
  posters: { animeId: number; title: string; pictureUrl: string | null }[]
}

type RankingOverlayProps = {
  title: string
  rows: RankingOverlayRow[]
  onClose: () => void
  family?: RankingFamily
  // Drawn between the title and the rows: a studio page's order tabs (add-studio-pages
  // design.md D12). Nothing is drawn when absent.
  controls?: ReactNode
  // The row of the page the overlay was opened on (a studio page's own studio): marked as
  // the current page, brought to the middle of the list whenever the rows change, and
  // following it only closes the overlay, since it leads where I already am.
  currentKey?: string
  // Drawn in place of the rows while there are none to draw yet (a read in flight or failed).
  placeholder?: ReactNode
}

// The recap page's rankings show five at a time; this overlay lists every
// qualifying row in rank order, opened when more than five qualify
// (design.md decision 6). One generic component serves the season, year,
// and time-watched rankings alike — each caller maps its own DTO into the
// normalised row shape via a describe() function shared with its inline
// five-row list, so the two representations of one ranking can never drift.
// `family` carries the family of the ranking that opened this overlay
// (design.md decision 8) so its title bands and its rows highlight the same
// colour they do inline — without it, "See all" would drop into a
// purple-accented overlay regardless of which ranking was opened.
export function RankingOverlay({ title, rows, onClose, family, controls, currentKey, placeholder }: RankingOverlayProps) {
  // The current row in the middle of the list, or the list at its top when this order
  // doesn't hold it, each time the rows change (a new order, the read landing).
  const listRef = useRef<HTMLOListElement>(null)
  useLayoutEffect(() => {
    const list = listRef.current
    if (list === null || currentKey === undefined) return
    const row = list.querySelector<HTMLElement>('[aria-current="page"]')
    if (row === null) {
      list.scrollTop = 0
      return
    }
    const listBox = list.getBoundingClientRect()
    const rowBox = row.getBoundingClientRect()
    list.scrollTop += rowBox.top - listBox.top - (list.clientHeight - rowBox.height) / 2
  }, [rows, currentKey])

  return (
    <Modal onClose={onClose} labelledBy="ranking-overlay-title" className="modal--wide">
      <div className={family ? `ranking-overlay family--${family}` : 'ranking-overlay'}>
        <h2 id="ranking-overlay-title" className={family ? 'ranking-overlay__title section-band' : 'ranking-overlay__title'}>
          {title}
        </h2>

        {controls}

        {placeholder ?? (
          <ol
            ref={listRef}
            className="ranking-overlay__list scroll-hidden"
            style={{ '--rank-digits': String(rows.length).length } as CSSProperties}
          >
            {rows.map((row, index) => {
              const current = row.key === currentKey
              return (
                <li key={row.key} className="ranking-overlay__row">
                  <Link
                    to={row.to}
                    className={current ? 'ranking-overlay__link ranking-overlay__link--current' : 'ranking-overlay__link'}
                    aria-current={current ? 'page' : undefined}
                    onClick={(event) => {
                      if (current) event.preventDefault()
                      onClose()
                    }}
                  >
                    <span className="ranking-overlay__rank">#{index + 1}</span>
                    <span className="ranking-overlay__label">{row.label}</span>
                    <span className="ranking-overlay__meta">{row.meta}</span>
                    {row.posters.length > 0 && (
                      <span className="ranking-overlay__posters">
                        {row.posters.map((p) => (
                          <RowPicture
                            key={p.animeId}
                            src={p.pictureUrl}
                            className="ranking-overlay__poster"
                            title={p.title}
                            placeholderClassName="ranking-overlay__poster-placeholder"
                          />
                        ))}
                      </span>
                    )}
                  </Link>
                </li>
              )
            })}
          </ol>
        )}
      </div>
    </Modal>
  )
}
