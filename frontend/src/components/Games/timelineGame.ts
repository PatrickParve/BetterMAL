import type { TimelineCheckDto, TimelineCheckedCardDto } from '../../api/types.ts'
import { pickDisplayTitle } from '../../utils/anime.ts'

// The five cards of a game of Timeline (add-timeline-game design.md D4).
export const TIMELINE_CARDS = 5

// A game that has been checked, as the page keeps it in the history entry it was
// checked on, so Back and Forward return to it as I left it. The server holds
// nothing of a checked game, so this is all there is of it; it lasts as long as the
// entry does, and is dropped by Back to start, Escape and Play again
// (timeline-game "A checked game can be returned to").
export type FinishedTimelineGame = {
  /** The game's id, which keys its board. */
  id: number
  /** The check's answer: the cards in the real order, with their dates and marks. */
  result: TimelineCheckDto
  /** The anime added to my list from the cards since the check. */
  added: number[]
}

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']
const LONG_MONTHS = [
  'January',
  'February',
  'March',
  'April',
  'May',
  'June',
  'July',
  'August',
  'September',
  'October',
  'November',
  'December',
]

// A checked card's start month as the timeline shows it, a short month over the
// year. Null for an anime whose start date went after it was dealt, which sorts last
// and shows no date.
export function shownDate(card: TimelineCheckedCardDto): { month: string; year: string } | null {
  if (card.year === null || card.month === null) return null
  return { month: MONTHS[card.month - 1] ?? '', year: String(card.year) }
}

// The same date as a screen reader should hear it: "April 2012".
export function spokenDate(card: TimelineCheckedCardDto): string {
  if (card.year === null || card.month === null) return 'date unknown'
  return `${LONG_MONTHS[card.month - 1] ?? ''} ${card.year}`
}

export function isPerfect(result: TimelineCheckDto): boolean {
  return result.rightPlaces === TIMELINE_CARDS
}

// What a screen reader hears when a game is checked: how it went, then the real
// order with each anime's month and year.
export function checkAnnouncement(result: TimelineCheckDto): string {
  const verdict = isPerfect(result) ? 'Perfect order.' : `${result.rightPlaces} of ${TIMELINE_CARDS} in the right place.`
  const order = result.cards.map((card) => `${pickDisplayTitle(card.title, card.englishTitle)}, ${spokenDate(card)}`).join('; ')
  return `${verdict} The order: ${order}.`
}
