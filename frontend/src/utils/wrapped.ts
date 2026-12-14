// A year's Wrapped: the calendar rule that says when it is offered, and the names it
// carries (add-year-wrapped design.md D3, D13). Pure functions over a `Date`, read from
// the browser's local calendar as the recap's own period controls are (currentSeasonTarget).

// A slide's fixed slug (design D13): the one thing a saved file is named by, whatever
// title the slide wears, so a "Top 3" slide still saves as `2026-wrapped-top-5.png`. The
// array is the slides' order, from the Opening to the Summary.
export const WRAPPED_SLIDE_KEYS = [
  'opening',
  'hours-watched',
  'top-series',
  'busiest-day',
  'longest-streak',
  'favourite-genre',
  'top-studio',
  'hottest-take',
  'top-show',
  'season-favourites',
  'favourite-movie',
  'favourite-romance',
  'favourite-action',
  'favourite-isekai',
  'favourite-fantasy',
  'favourite-drama',
  'rewatched-favourites',
  'top-5',
  'summary',
] as const

export type WrappedSlideKey = (typeof WRAPPED_SLIDE_KEYS)[number]

// Whether the current calendar year's Wrapped may be offered: from 20 December, the day
// after its period ends, through the year's last day. The device's own calendar decides.
export function wrappedWindowOpen(today: Date): boolean {
  return today.getMonth() === 11 && today.getDate() >= 20
}

// Whether a year's Wrapped is available: every earlier year always, the current year from
// 20 December on, and a later year never.
export function wrappedAvailable(year: number, today: Date): boolean {
  const current = today.getFullYear()
  return year < current || (year === current && wrappedWindowOpen(today))
}

// "2026 Wrapped": the name of a year's Wrapped, which every control that opens it carries
// and the player takes as its accessible name.
export function wrappedName(year: number): string {
  return `${year} Wrapped`
}

// What a card carries at its foot, so a saved image says what it is.
export function wrappedSignature(year: number): string {
  return `BetterMAL · ${wrappedName(year)}`
}

// A saved image's file name: the year, "wrapped" and the slide's slug.
export function wrappedFileName(year: number, slideKey: WrappedSlideKey): string {
  return `${year}-wrapped-${slideKey}.png`
}
