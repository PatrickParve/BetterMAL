// A year's Wrapped: the calendar rule that says when it is offered, and the names it
// carries (add-year-wrapped design.md D3, D13), and the address it lives at and the rule that
// guards that address (make-wrapped-a-full-screen-page design.md D1, D2). Pure functions over
// a `Date`, read from the browser's local calendar as the recap's own period controls are
// (currentSeasonTarget).
import { isAddressableYear } from './browseRange.ts'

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

// Where a year's Wrapped lives: its own page, whose address names the year, so nothing behind it
// can change which year plays (design D1).
export function wrappedPath(year: number): string {
  return `/wrapped/${year}`
}

// The yearly recap a Wrapped that can't be opened leads to, and the way out of one opened by its
// address (design D2, D3). `year` is a number, or the address's own text when it was not one,
// which the recap's own guard then corrects to the period it covers.
export function wrappedRecapPath(year: number | string): string {
  return `/recap?mode=yearly&year=${encodeURIComponent(String(year))}`
}

// What the Wrapped page's address resolves to (design D2): the year to play, or the recap to
// replace the address with. The year must be a whole number the recap can address and its
// Wrapped must be available; nothing is read or drawn before this has answered.
export type WrappedPageGuard = { year: number; redirect: null } | { year: null; redirect: string }

export function guardWrappedYear(yearText: string | undefined, today: Date): WrappedPageGuard {
  const text = yearText ?? ''
  const year = /^\d{1,9}$/.test(text) ? Number(text) : Number.NaN
  if (Number.isInteger(year) && isAddressableYear(year, today.getFullYear()) && wrappedAvailable(year, today)) {
    return { year, redirect: null }
  }
  return { year: null, redirect: wrappedRecapPath(text) }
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
