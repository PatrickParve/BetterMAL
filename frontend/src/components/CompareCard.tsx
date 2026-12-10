import type { CompareRow, CompareSide } from '../utils/compare.ts'
import { STATUS_CLASS, STATUS_LABELS } from '../utils/anime.ts'
import { AnimeCard } from './AnimeCard.tsx'
import './CompareCard.css'

// The card's one control, outside its link (add-list-comparison design.md D10):
// Plan to watch on a card in I don't have this whose anime is stored, which turns
// into Edit once the anime is in my list.
export type CompareCardAction = 'add' | 'edit' | null

type CompareCardProps = {
  row: CompareRow
  action: CompareCardAction
  adding: boolean
  onAdd: (row: CompareRow) => void
  onEdit: (row: CompareRow) => void
}

// A score cell's text: the score, a dash when the list holds the anime unscored,
// and nothing when it doesn't hold it, so the row keeps its two cells either way.
function scoreText(side: CompareSide | null): string {
  if (side === null) return ''
  return side.score === null ? '—' : String(side.score)
}

function spokenSide(owner: 'Yours' | 'Theirs', side: CompareSide | null): string {
  if (side === null) return owner === 'Yours' ? 'Not in your list.' : 'Not in their list.'
  return `${owner}: ${STATUS_LABELS[side.status]}, ${side.score === null ? 'not scored' : side.score}.`
}

// A Season-page card for the compare page (design D11): the picture and title,
// then my score on the left and theirs on the right, with each list's status as a
// bar down its own side, in My list's status colours. A side whose list doesn't
// hold the anime has no bar but keeps its room, so every card is the same width.
// No MAL score. The scores and statuses are read out as one line, mine first; the
// visible cells are left out of it so nothing is read twice.
export function CompareCard({ row, action, adding, onAdd, onEdit }: CompareCardProps) {
  const classes = ['anime-card--fluid', 'compare-card']
  if (row.mine) classes.push(`compare-card--mine-${STATUS_CLASS[row.mine.status]}`)
  if (row.theirs) classes.push(`compare-card--theirs-${STATUS_CLASS[row.theirs.status]}`)

  let footer = null
  if (action === 'add') {
    footer = (
      <button
        type="button"
        className="compare-card__action"
        disabled={adding}
        aria-label={`${adding ? 'Adding' : 'Add'} ${row.displayTitle} to Plan to watch`}
        onClick={() => onAdd(row)}
      >
        {adding ? 'Adding…' : 'Plan to watch'}
      </button>
    )
  } else if (action === 'edit') {
    footer = (
      <button type="button" className="compare-card__action" aria-label={`Edit ${row.displayTitle}`} onClick={() => onEdit(row)}>
        Edit
      </button>
    )
  }

  return (
    <AnimeCard
      animeId={row.animeId}
      title={row.title}
      englishTitle={row.englishTitle}
      pictureUrl={row.pictureUrl}
      className={classes.join(' ')}
      footer={footer}
    >
      <span className="compare-card__scores" aria-hidden="true">
        <ScoreCell owner="Yours" side={row.mine} className="score--mine" />
        <ScoreCell owner="Theirs" side={row.theirs} className="score--theirs" />
      </span>
      <span className="visually-hidden">
        {spokenSide('Yours', row.mine)} {spokenSide('Theirs', row.theirs)}
      </span>
    </AnimeCard>
  )
}

function ScoreCell({ owner, side, className }: { owner: 'Yours' | 'Theirs'; side: CompareSide | null; className: string }) {
  const unscored = side !== null && side.score === null
  return (
    <span
      className={`compare-card__score ${unscored ? 'compare-card__score--none' : className}`}
      title={side ? `${owner} · ${STATUS_LABELS[side.status]}` : undefined}
    >
      {scoreText(side)}
    </span>
  )
}
