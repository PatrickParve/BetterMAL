import type { FocusEvent, KeyboardEvent, PointerEvent } from 'react'
import { Link } from 'react-router-dom'
import type { TimelineCardDto, TimelineCheckedCardDto } from '../../api/types.ts'
import { mediaTypeLabel, pickDisplayTitle } from '../../utils/anime.ts'
import { PosterPicture } from '../PosterPicture.tsx'
import { RowPicture } from '../RowPicture.tsx'
import { TruncatedTitle } from '../TruncatedTitle.tsx'
import { shownDate, spokenDate, TIMELINE_CARDS } from './timelineGame.ts'
import './TimelineCard.css'

export type TimelineCardMark = 'right' | 'wrong'

type TimelineCardProps = {
  /** The anime: a card in play, whose titles have lost a bracketed year, or once the reveal has finished, the checked card with its full titles and date. */
  card: TimelineCardDto | TimelineCheckedCardDto
  /** Its place on screen, from 0. */
  place: number
  /** Cards can be picked up: the game is in play. */
  inPlay: boolean
  /** The reveal has finished: the face links to the anime's page, and the card shows its date and Add to list. */
  checked: boolean
  /** Its mark once the check has answered. */
  mark: TimelineCardMark | null
  /** Drawn in its final state with nothing popping in: a checked game returned to. */
  still: boolean
  /** Its own place while a copy of it is dragged: a dashed hole the same size. */
  hole: boolean
  /** Picked up from the keyboard: lifted where it stands. */
  picked: boolean
  /** The hidden hint read with the face while it can be picked up. */
  hintId: string
  inMyList: boolean
  /** False under Only my list, where every card would say the same. */
  showListMark: boolean
  adding: boolean
  onAdd: () => void
  cardRef: (el: HTMLDivElement | null) => void
  faceRef: (el: HTMLElement | null) => void
  onPointerDown: (event: PointerEvent<HTMLDivElement>) => void
  onKeyDown: (event: KeyboardEvent<HTMLButtonElement>) => void
  onBlur: (event: FocusEvent<HTMLButtonElement>) => void
}

// Six dots, the shape that says "drag me".
function Grip() {
  return (
    <span className="tl-card__grip" aria-hidden="true">
      <svg viewBox="0 0 16 16" focusable="false">
        <g fill="currentColor">
          <circle cx="5.5" cy="3.5" r="1.4" />
          <circle cx="10.5" cy="3.5" r="1.4" />
          <circle cx="5.5" cy="8" r="1.4" />
          <circle cx="10.5" cy="8" r="1.4" />
          <circle cx="5.5" cy="12.5" r="1.4" />
          <circle cx="10.5" cy="12.5" r="1.4" />
        </g>
      </svg>
    </span>
  )
}

function isChecked(card: TimelineCardDto | TimelineCheckedCardDto): card is TimelineCheckedCardDto {
  return 'rightPlace' in card
}

// One anime on Timeline's board (add-timeline-game design.md D9, D12), drawn for
// both layouts at once: CSS shows a card with its poster on a wide window and a row
// with its picture at the left on a narrow one. The face (picture, title and type)
// is the handle: a button while the game is in play, named after its anime and its
// place, and a link to the anime's page once the game is checked, since before that a
// press on it starts a drag. The foot row under the face holds the grip in play and
// Add to list or the In my list mark once checked, so the card is the same size before
// and after; Add to list can't sit inside the face, as a link can't hold a button. The
// narrow row's side column holds the same, with the date above it.
//
// The picture is a fixed poster box on the wide card and a row picture slot on the
// narrow row (artwork-presentation), so both are drawn and CSS shows one. Both ask for
// the `tile` size, so the row's is the same file the board preloaded.
export function TimelineCard({
  card,
  place,
  inPlay,
  checked,
  mark,
  still,
  hole,
  picked,
  hintId,
  inMyList,
  showListMark,
  adding,
  onAdd,
  cardRef,
  faceRef,
  onPointerDown,
  onKeyDown,
  onBlur,
}: TimelineCardProps) {
  const title = pickDisplayTitle(card.title, card.englishTitle)
  const type = mediaTypeLabel(card.mediaType)
  const done = checked && isChecked(card)
  const date = done ? shownDate(card) : null

  const className = [
    'tl-card',
    inPlay ? 'tl-card--play' : null,
    mark ? `tl-card--${mark}` : null,
    hole ? 'tl-card--hole' : null,
    picked ? 'tl-card--picked' : null,
  ]
    .filter(Boolean)
    .join(' ')

  const inside = (
    <>
      <span className="tl-card__frame">
        <PosterPicture src={card.pictureUrl} className="tl-card__poster" tier="tile" draggable={false} />
        <RowPicture src={card.pictureUrl} className="tl-card__row-picture" tier="tile" />
        {mark && (
          <span className={`tl-card__mark${still ? ' tl-card__mark--still' : ''}`} aria-hidden="true">
            {mark === 'right' ? '✓' : '✕'}
          </span>
        )}
      </span>
      <span className="tl-card__text">
        <TruncatedTitle title={title} lines={2} className="tl-card__title" />
        <span className="tl-card__type">{type}</span>
      </span>
    </>
  )

  const listAction = !done ? null : inMyList ? (
    showListMark && <span className="tl-card__in-list">✓ In my list</span>
  ) : (
    <button type="button" className="tl-card__add" disabled={adding} onClick={onAdd}>
      + Add to list
    </button>
  )

  return (
    <div
      ref={cardRef}
      className={className}
      data-anime-id={card.animeId}
      onPointerDown={inPlay ? onPointerDown : undefined}
      // A picture or a title can't be dragged out of the page by the browser.
      onDragStart={(event) => event.preventDefault()}
    >
      {done ? (
        <Link
          ref={faceRef}
          to={`/anime/${card.animeId}`}
          className="tl-card__face"
          aria-label={`${title}, ${type}, ${mark === 'right' ? 'in the right place' : 'not in the right place'}, ${spokenDate(card)}`}
        >
          {inside}
        </Link>
      ) : (
        <button
          ref={faceRef}
          type="button"
          className="tl-card__face"
          aria-label={`Move ${title}, ${type}, place ${place + 1} of ${TIMELINE_CARDS}`}
          aria-describedby={inPlay ? hintId : undefined}
          onKeyDown={onKeyDown}
          onBlur={onBlur}
        >
          {inside}
        </button>
      )}

      {/* The wide card's foot, under the face. */}
      <span className="tl-card__foot">{done ? listAction : <Grip />}</span>

      {/* The narrow row's side column, at its right. */}
      <span className="tl-card__side">
        {done ? (
          <>
            {date && (
              <span className="tl-row-date" aria-hidden="true">
                <span className="tl-date__month">{date.month}</span>
                <span className="tl-date__year">{date.year}</span>
              </span>
            )}
            {listAction}
          </>
        ) : (
          <Grip />
        )}
      </span>
    </div>
  )
}
