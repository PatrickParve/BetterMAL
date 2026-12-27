import type { AppTimeDto } from '../api/types.ts'

// The page's one clock (spec app-time-zone, add-time-zone-setting-and-fix-dates design.md D8):
// what today is, and which zone a moment is read in. Both come from the server, so no browser's
// clock or zone decides a day or a clock time. Countdowns stay on the browser's clock (useNow),
// since they are lengths of time.
//
// It holds the `time` block of the last status read: App.tsx fills it before it shows anything,
// and AppStatusContext refreshes it with every read. A plain module rather than a context, because
// the entry editor sits above AppStatusProvider and several readers aren't components.
let held: AppTimeDto | null = null

export function setAppTime(time: AppTimeDto) {
  held = time
}

// Throws before the first answer instead of falling back on the browser, so a day worked out at
// import shows up at once in development.
function appTime(): AppTimeDto {
  if (held === null) throw new Error("The app's time was read before the server's first answer")
  return held
}

// Today as an ISO day.
export function todayIso(): string {
  return appTime().today
}

export function thisYear(): number {
  return Number(todayIso().slice(0, 4))
}

// The day a moment falls on, as an ISO day.
export function localDay(moment: string): string {
  return formatIn(zoneAt(moment), 'isoDay', moment)
}

// A moment's day and clock time, in the browser's language.
export function formatMoment(moment: string): string {
  return formatIn(zoneAt(moment), 'dayAndClock', moment)
}

// A moment's clock time alone, "14:32".
export function formatClock(moment: string): string {
  return formatIn(zoneAt(moment), 'clock', moment)
}

// A stored plain date in the browser's language, with its year unless told otherwise. It is built
// and printed in UTC, so it reads as stored in every zone.
export function formatPlainDate(isoDay: string, { year = true } = {}): string {
  return formatIn('UTC', year ? 'date' : 'dateWithoutYear', isoDay)
}

// The last zone that had begun by then, as the server's converter picks it, so a moment's clock
// time stays on the day the calendar counts it on. The first one has no beginning.
function zoneAt(moment: string): string {
  const at = Date.parse(moment)
  return appTime().zones.findLast(({ from }) => from === null || Date.parse(from) <= at)!.zone
}

const SHAPES = {
  isoDay: { year: 'numeric', month: '2-digit', day: '2-digit' },
  dayAndClock: { dateStyle: 'medium', timeStyle: 'short' },
  clock: { hour: '2-digit', minute: '2-digit' },
  date: { day: 'numeric', month: 'short', year: 'numeric' },
  dateWithoutYear: { day: 'numeric', month: 'short' },
} satisfies Record<string, Intl.DateTimeFormatOptions>

// Kept, since making a formatter costs far more than using one.
const formatters = new Map<string, Intl.DateTimeFormat>()

function formatIn(timeZone: string, shape: keyof typeof SHAPES, moment: string): string {
  const key = `${shape} ${timeZone}`
  let formatter = formatters.get(key)
  if (!formatter) {
    formatter = makeFormatter(timeZone, shape)
    formatters.set(key, formatter)
  }
  return formatter.format(new Date(moment))
}

function makeFormatter(timeZone: string, shape: keyof typeof SHAPES): Intl.DateTimeFormat {
  // Canadian English writes a date as an ISO day.
  const locale = shape === 'isoDay' ? 'en-CA' : undefined
  try {
    return new Intl.DateTimeFormat(locale, { ...SHAPES[shape], timeZone })
  } catch {
    // The browser doesn't know a zone the server does: it prints by its own rather than fail.
    return new Intl.DateTimeFormat(locale, SHAPES[shape])
  }
}
