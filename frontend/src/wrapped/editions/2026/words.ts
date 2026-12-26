import type { WrappedStoryAnimeDto, WrappedStoryWonDto } from '../../../api/types.ts'
import { formatIsoDay, pickDisplayTitle } from '../../../utils/anime.ts'

// How this edition says numbers, times, lists and what the top show won (redesign-wrapped-scenes
// design.md D7): pure, so that every case can be read off a table. What there is none of is left
// out: each of these says nothing for it, never "0". Whole dates and runs of days are the app's own
// `formatIsoDay`, `formatIsoDayWithWeekday` and `formatDayRange`.

// "149", "1,460", "4.9".
export const count = (n: number) => n.toLocaleString('en-US', { maximumFractionDigits: 1 })

type Unit = 'anime' | 'episode' | 'film' | 'day' | 'hour' | 'minute'

// "1 episode", "1,460 episodes", "149 anime".
export function counted(n: number, unit: Unit): string {
  if (n === 0) return ''
  return `${count(n)} ${unit}${n === 1 || unit === 'anime' ? '' : 's'}`
}

// "and 2 more", at the end of a list.
export const more = (n: number) => (n > 0 ? `and ${count(n)} more` : '')

// "1,460 episodes · 11 films".
export const dotted = (...parts: string[]) => parts.filter(Boolean).join(' · ')

// ---- times
// How long in all: "605 hours", "1 hour", or "45 minutes" when it is under one. The least is a
// minute.
export function total(seconds: number): string {
  const minutes = Math.round(seconds / 60)
  return minutes < 60 ? counted(minutes || Math.ceil(seconds / 60), 'minute') : counted(Math.round(seconds / 3600), 'hour')
}

// How long on a day: "9 h 29 min", "5 h", "45 min".
export function clock(minutes: number): string {
  const h = Math.floor(minutes / 60)
  const min = minutes % 60
  return [h && `${h} h`, min && `${min} min`].filter(Boolean).join(' ')
}

// "24 Sep", where its year stands nearby.
export const dayAndMonth = (isoDay: string) => formatIsoDay(isoDay).replace(/ \d+$/, '')

// ---- in words
const NUMBERS = ['', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine', 'ten', 'eleven', 'twelve']

// "five", and "13" from thirteen on.
export const inWords = (n: number) => NUMBERS[n] ?? count(n)

// "once", "twice", "five times", "13 times".
export const times = (n: number) => ['', 'once', 'twice'][n] ?? `${inWords(n)} times`

// "Romance", "Romance and Drama", "Romance, Isekai and Drama".
export function listed(names: readonly string[]): string {
  const last = names.at(-1) ?? ''
  return names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${last}` : last
}

export const titleOf = ({ title, englishTitle }: Pick<WrappedStoryAnimeDto, 'title' | 'englishTitle'>) => pickDisplayTitle(title, englishTitle)

// ---- sentences
// What else the top show won, a line for each, in the order they are told.
export function alsoWon(won: WrappedStoryWonDto): string[] {
  return [
    won.movie ? 'Your favourite movie.' : '',
    won.genres.length > 0 ? `Your favourite ${listed(won.genres)}.` : '',
    won.season ? `Your favourite of ${won.season}.` : '',
    won.series ? 'Your top series.' : '',
    won.take ? 'Your hottest take.' : '',
    won.times ? `You rewatched it ${times(won.times)}.` : '',
  ].filter(Boolean)
}

// A scene's words for a screen reader, each line a sentence.
export function spoken(...lines: string[]): string {
  return lines
    .filter(Boolean)
    .map((line) => (/[.!?]$/.test(line) ? line : `${line}.`))
    .join(' ')
}
