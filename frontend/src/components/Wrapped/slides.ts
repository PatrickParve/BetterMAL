import type { RecapHotTakeDto, WrappedAnimeDto, WrappedDto } from '../../api/types.ts'
import { RECAP_SEASONS } from '../../api/types.ts'
import { formatDayRange, formatIsoDayWithWeekday, pickDisplayTitle, seasonLabel } from '../../utils/anime.ts'
import type { WrappedSlideKey } from '../../utils/wrapped.ts'

// A year's Wrapped as its slides (add-year-wrapped design.md D2, D8): the backend has
// already picked every slide's facts, so this only decides which slides are present, in
// what order, and what each one says. It owns the texts (rounding, plurals, dates, "and
// N more") and the score-visibility filter on the hot takes; layout.ts places them and
// the two renderers draw them. Pure, so a bundle run can check every rule.

// A picture of one slide: `src` is the picture's identity (the URL the app shows for that
// anime or series elsewhere), null for the placeholder. `alt` names it for assistive
// technology.
export type WrappedPicture = { src: string | null; alt: string }

// A slide's big number: it counts up to `value`, and `unit` is the word beside it.
// `text` is what it reads once settled ("312 hours").
export type WrappedFigure = { value: number; unit: string; text: string }

// A title, a picture and a line beside them: one row of a list slide.
export type WrappedRow = { picture: WrappedPicture; title: string; detail: string | null }

type SlideBase = {
  key: WrappedSlideKey
  year: number
  // The anime this slide draws its songs from, in order (design D16's table).
  songAnimeIds: number[]
}

export type OpeningSlide = SlideBase & {
  kind: 'opening'
  key: 'opening'
  // null while the Wrapped is being read: the line is laid out and left undrawn.
  period: string | null
  countText: string | null
  pictures: WrappedPicture[]
  // "Nothing to wrap for 2026", in place of the period, the count and the pictures.
  note: string | null
}

export type HoursSlide = SlideBase & {
  kind: 'hours'
  key: 'hours-watched'
  label: string
  figure: WrappedFigure
  line: string | null
}

export type SeriesSlide = SlideBase & {
  kind: 'series'
  key: 'top-series'
  label: string
  name: string
  picture: WrappedPicture
  figure: WrappedFigure
  line: string
}

export type DaySlide = SlideBase & {
  kind: 'day'
  key: 'busiest-day'
  label: string
  figure: WrappedFigure
  date: string
  rows: WrappedRow[]
  more: string | null
}

export type StreakSlide = SlideBase & {
  kind: 'streak'
  key: 'longest-streak'
  label: string
  figure: WrappedFigure
  dates: string
  line: string
  pictures: WrappedPicture[]
}

// Favourite genre and Top studio: a name, how many anime carry it, and their posters.
export type GroupSlide = SlideBase & {
  kind: 'group'
  key: 'favourite-genre' | 'top-studio'
  label: string
  name: string
  line: string
  pictures: WrappedPicture[]
}

export type TakeSlide = SlideBase & {
  kind: 'take'
  key: 'hottest-take'
  label: string
  picture: WrappedPicture
  title: string
  mine: string
  mal: string
  verdict: string
  malLikedMore: boolean
}

// One favourite: the Top show, the Favourite movie and the five genre slides.
export type PickSlide = SlideBase & {
  kind: 'pick'
  key:
    | 'top-show'
    | 'favourite-movie'
    | 'favourite-romance'
    | 'favourite-action'
    | 'favourite-isekai'
    | 'favourite-fantasy'
    | 'favourite-drama'
  label: string
  picture: WrappedPicture
  title: string
  score: string
}

export type SeasonsSlide = SlideBase & {
  kind: 'seasons'
  key: 'season-favourites'
  label: string
  rows: { season: string; picture: WrappedPicture; title: string; score: string }[]
}

export type RewatchedSlide = SlideBase & {
  kind: 'rewatched'
  key: 'rewatched-favourites'
  label: string
  figure: WrappedFigure
  rows: { picture: WrappedPicture; title: string; score: string }[]
  more: string | null
}

export type TopFiveSlide = SlideBase & {
  kind: 'topFive'
  key: 'top-5'
  label: string
  rows: { place: number; picture: WrappedPicture; title: string; score: string }[]
}

export type SummarySlide = SlideBase & {
  kind: 'summary'
  key: 'summary'
  period: string
  countText: string
  topShow: { picture: WrappedPicture; title: string } | null
  topFive: string[]
  figures: { label: string; value: string }[]
}

export type WrappedSlide =
  | OpeningSlide
  | HoursSlide
  | SeriesSlide
  | DaySlide
  | StreakSlide
  | GroupSlide
  | TakeSlide
  | PickSlide
  | SeasonsSlide
  | RewatchedSlide
  | TopFiveSlide
  | SummarySlide

// How many of the busiest day's anime, the streak's anime and the rewatched favourites
// a slide lists, and the Top 5's most places.
const DAY_LISTED = 3
const REWATCHED_LISTED = 5
const TOP_FIVE_MOST = 5

// The Favourite genre slides, in the order the Wrapped plays them.
const GENRE_SLIDE_KEYS: Record<string, PickSlide['key']> = {
  Romance: 'favourite-romance',
  Action: 'favourite-action',
  Isekai: 'favourite-isekai',
  Fantasy: 'favourite-fantasy',
  Drama: 'favourite-drama',
}

// 1,240: a thousands separator from a thousand up, the same on every device.
export function formatCount(value: number): string {
  return value.toLocaleString('en-US')
}

function counted(value: number, singular: string, plural = `${singular}s`): string {
  return `${formatCount(value)} ${value === 1 ? singular : plural}`
}

function unitFor(value: number, singular: string, plural = `${singular}s`): string {
  return value === 1 ? singular : plural
}

function figureOf(value: number, singular: string, plural?: string): WrappedFigure {
  const unit = unitFor(value, singular, plural)
  return { value, unit, text: `${formatCount(value)} ${unit}` }
}

// The period's time as Hours watched reads it: whole hours, or whole minutes when under
// an hour. A time that rounds to a whole hour reads as one, whatever the minutes were, so
// 59 min 40 s is "1 hour" and not "60 minutes". Any time at all is at least a minute.
export function hoursFigure(timeSpentSeconds: number): WrappedFigure {
  const minutes = Math.round(timeSpentSeconds / 60)
  if (minutes < 60) return figureOf(Math.max(1, minutes), 'minute')
  return figureOf(Math.round(timeSpentSeconds / 3600), 'hour')
}

function picture(src: string | null | undefined, alt: string): WrappedPicture {
  return { src: src ?? null, alt }
}

function animePicture(anime: { title: string; englishTitle: string | null; pictureUrl: string | null }): WrappedPicture {
  return picture(anime.pictureUrl, pickDisplayTitle(anime.title, anime.englishTitle))
}

function unique(ids: number[]): number[] {
  return [...new Set(ids)]
}

// The first of the Wrapped's hot takes the slide may show: while MyAnimeList's scores are
// hidden, a take whose score is not revealed is skipped, never drawn and never replaced
// by a blank.
export function hottestShownTake(hotTakes: RecapHotTakeDto[], hideMalScores: boolean): RecapHotTakeDto | null {
  return hotTakes.find((take) => !hideMalScores || take.malRevealed) ?? null
}

function periodOf(wrapped: WrappedDto): string {
  return formatDayRange(wrapped.start, wrapped.end)
}

// The Opening slide of a Wrapped that is still being read: the year and the word, with the
// period and the count laid out and not drawn. Nothing is known yet, so it has no songs.
export function openingSlideFor(year: number): OpeningSlide {
  return { kind: 'opening', key: 'opening', year, period: null, countText: null, pictures: [], note: null, songAnimeIds: [] }
}

// The slides a Wrapped plays, in the spec's order, each present exactly when it has
// something to show. The Opening and the Summary always are. A Wrapped with no anime in
// its period is the Opening alone, saying so.
export function buildWrappedSlides(wrapped: WrappedDto, options: { hideMalScores: boolean }): WrappedSlide[] {
  const year = wrapped.year
  if (wrapped.animeCount <= 0) {
    return [{ ...openingSlideFor(year), note: `Nothing to wrap for ${year}` }]
  }

  const period = periodOf(wrapped)
  const countText = counted(wrapped.animeCount, 'anime', 'anime')
  const openingIds = wrapped.openingPictures.map((a) => a.animeId)
  const slides: WrappedSlide[] = []
  const base = (key: WrappedSlideKey, songAnimeIds: number[]) => ({ key, year, songAnimeIds: unique(songAnimeIds) })

  slides.push({
    ...base('opening', openingIds),
    kind: 'opening',
    key: 'opening',
    period,
    countText,
    pictures: wrapped.openingPictures.map(animePicture),
    note: null,
  })

  let hours: HoursSlide | null = null
  if (wrapped.hours && wrapped.hours.timeSpentSeconds > 0) {
    const { episodes, films } = wrapped.hours
    const parts = [episodes > 0 ? counted(episodes, 'episode') : null, films > 0 ? counted(films, 'film') : null]
    hours = {
      ...base('hours-watched', openingIds),
      kind: 'hours',
      key: 'hours-watched',
      label: 'Hours watched',
      figure: hoursFigure(wrapped.hours.timeSpentSeconds),
      line: parts.filter((part) => part !== null).join(' · ') || null,
    }
    slides.push(hours)
  }

  let series: SeriesSlide | null = null
  if (wrapped.topSeries) {
    const top = wrapped.topSeries
    const name = pickDisplayTitle(top.title, top.englishTitle)
    series = {
      ...base('top-series', top.animeIds),
      kind: 'series',
      key: 'top-series',
      label: 'Top series',
      name,
      picture: picture(top.pictureUrl, name),
      figure: hoursFigure(top.timeSpentSeconds),
      line: counted(top.episodes, 'episode'),
    }
    slides.push(series)
  }

  let day: DaySlide | null = null
  if (wrapped.busiestDay) {
    const busiest = wrapped.busiestDay
    const listed = busiest.anime.slice(0, DAY_LISTED)
    const more = busiest.anime.length - listed.length
    day = {
      ...base('busiest-day', listed.map((a) => a.animeId)),
      kind: 'day',
      key: 'busiest-day',
      label: 'Busiest day',
      figure: figureOf(busiest.episodes, 'episode'),
      date: formatIsoDayWithWeekday(busiest.date),
      rows: listed.map((a) => ({ picture: animePicture(a), title: pickDisplayTitle(a.title, a.englishTitle), detail: counted(a.episodes, 'episode') })),
      more: more > 0 ? `and ${more} more` : null,
    }
    slides.push(day)
  }

  let streak: StreakSlide | null = null
  if (wrapped.longestStreak) {
    const longest = wrapped.longestStreak
    streak = {
      ...base('longest-streak', longest.anime.map((a) => a.animeId)),
      kind: 'streak',
      key: 'longest-streak',
      label: 'Longest streak',
      figure: { value: longest.days, unit: 'days in a row', text: `${formatCount(longest.days)} days in a row` },
      dates: formatDayRange(longest.start, longest.end),
      line: counted(longest.episodes, 'episode'),
      pictures: longest.anime.slice(0, 3).map(animePicture),
    }
    slides.push(streak)
  }

  let genre: GroupSlide | null = null
  if (wrapped.favouriteGenre) {
    const top = wrapped.favouriteGenre
    genre = {
      ...base('favourite-genre', top.posters.map((p) => p.animeId)),
      kind: 'group',
      key: 'favourite-genre',
      label: 'Favourite genre',
      name: top.name,
      line: counted(top.animeCount, 'anime', 'anime'),
      pictures: top.posters.slice(0, 3).map((p) => picture(p.pictureUrl, p.title)),
    }
    slides.push(genre)
  }

  let studio: GroupSlide | null = null
  if (wrapped.topStudio) {
    const top = wrapped.topStudio
    studio = {
      ...base('top-studio', top.posters.map((p) => p.animeId)),
      kind: 'group',
      key: 'top-studio',
      label: 'Top studio',
      name: top.name,
      line: counted(top.animeCount, 'anime', 'anime'),
      pictures: top.posters.slice(0, 3).map((p) => picture(p.pictureUrl, p.title)),
    }
    slides.push(studio)
  }

  const take = hottestShownTake(wrapped.hotTakes, options.hideMalScores)
  if (take) {
    const title = pickDisplayTitle(take.title, take.englishTitle)
    const malLikedMore = take.divergence > 0
    slides.push({
      ...base('hottest-take', [take.animeId]),
      kind: 'take',
      key: 'hottest-take',
      label: 'Hottest take',
      picture: picture(take.pictureUrl, title),
      title,
      mine: String(take.myScore),
      mal: take.malScore.toFixed(2),
      verdict: malLikedMore ? 'MAL liked it more' : 'I liked it more',
      malLikedMore,
    })
  }

  const pickOf = (key: PickSlide['key'], label: string, anime: WrappedAnimeDto, songAnimeIds: number[]): PickSlide => {
    const title = pickDisplayTitle(anime.title, anime.englishTitle)
    return {
      ...base(key, songAnimeIds),
      kind: 'pick',
      key,
      label,
      picture: picture(anime.pictureUrl, title),
      title,
      score: anime.myScore === null ? '' : String(anime.myScore),
    }
  }

  let topShow: PickSlide | null = null
  if (wrapped.topShow) {
    topShow = pickOf('top-show', 'Top show', wrapped.topShow, [wrapped.topShow.animeId])
    slides.push(topShow)
  }

  const seasons = [...wrapped.seasonFavourites].sort((a, b) => RECAP_SEASONS.indexOf(a.season) - RECAP_SEASONS.indexOf(b.season))
  if (seasons.length > 0) {
    slides.push({
      ...base('season-favourites', seasons.map((s) => s.anime.animeId)),
      kind: 'seasons',
      key: 'season-favourites',
      label: 'Season favourites',
      rows: seasons.map((s) => ({
        season: `${seasonLabel(s.season)} ${s.year}`,
        picture: animePicture(s.anime),
        title: pickDisplayTitle(s.anime.title, s.anime.englishTitle),
        score: s.anime.myScore === null ? '' : String(s.anime.myScore),
      })),
    })
  }

  if (wrapped.favouriteMovie) {
    slides.push(pickOf('favourite-movie', 'Favourite movie', wrapped.favouriteMovie, [wrapped.favouriteMovie.animeId]))
  }

  for (const favourite of wrapped.genreFavourites) {
    const key = GENRE_SLIDE_KEYS[favourite.genre]
    if (!key) continue
    slides.push(
      pickOf(key, `Favourite ${favourite.genre.toLowerCase()}`, favourite.anime, [
        favourite.anime.animeId,
        ...favourite.others.map((a) => a.animeId),
      ]),
    )
  }

  if (wrapped.rewatchedFavourites.length > 0) {
    const all = wrapped.rewatchedFavourites
    const listed = all.slice(0, REWATCHED_LISTED)
    const more = all.length - listed.length
    slides.push({
      ...base('rewatched-favourites', listed.map((a) => a.animeId)),
      kind: 'rewatched',
      key: 'rewatched-favourites',
      label: 'Rewatched favourites',
      figure: { value: all.length, unit: 'anime', text: `${formatCount(all.length)} anime` },
      rows: listed.map((a) => ({
        picture: animePicture(a),
        title: pickDisplayTitle(a.title, a.englishTitle),
        score: a.myScore === null ? '' : String(a.myScore),
      })),
      more: more > 0 ? `and ${more} more` : null,
    })
  }

  let topFive: TopFiveSlide | null = null
  if (wrapped.topFive.length >= 2) {
    const places = wrapped.topFive.slice(0, TOP_FIVE_MOST)
    topFive = {
      ...base('top-5', places.map((a) => a.animeId)),
      kind: 'topFive',
      key: 'top-5',
      label: `Top ${places.length}`,
      rows: places.map((a, index) => ({
        place: index + 1,
        picture: animePicture(a),
        title: pickDisplayTitle(a.title, a.englishTitle),
        score: a.myScore === null ? '' : String(a.myScore),
      })),
    }
    slides.push(topFive)
  }

  // The Summary gathers only the parts whose own slides are present.
  const figures: { label: string; value: string }[] = []
  if (hours) figures.push({ label: hours.label, value: hours.figure.text })
  if (series) figures.push({ label: series.label, value: series.name })
  if (day) figures.push({ label: day.label, value: day.figure.text })
  if (streak) figures.push({ label: streak.label, value: `${formatCount(streak.figure.value)} days` })
  if (genre) figures.push({ label: genre.label, value: genre.name })
  if (studio) figures.push({ label: studio.label, value: studio.name })
  slides.push({
    ...base('summary', [...(topShow ? topShow.songAnimeIds : []), ...(topFive ? topFive.songAnimeIds : [])]),
    kind: 'summary',
    key: 'summary',
    period,
    countText,
    topShow: topShow ? { picture: topShow.picture, title: topShow.title } : null,
    topFive: topFive ? topFive.rows.map((row) => row.title) : [],
    figures,
  })

  return slides
}

// Everything a slide says, in reading order: the text assistive technology announces
// after "Slide 3 of 19".
export function slideText(slide: WrappedSlide): string {
  const parts: (string | null)[] = []
  switch (slide.kind) {
    case 'opening':
      parts.push(String(slide.year), 'Wrapped', slide.period, slide.countText, slide.note)
      break
    case 'hours':
      parts.push(slide.label, slide.figure.text, slide.line)
      break
    case 'series':
      parts.push(slide.label, slide.name, slide.figure.text, slide.line)
      break
    case 'day':
      parts.push(slide.label, slide.figure.text, slide.date)
      for (const row of slide.rows) parts.push(row.title, row.detail)
      parts.push(slide.more)
      break
    case 'streak':
      parts.push(slide.label, slide.figure.text, slide.dates, slide.line)
      break
    case 'group':
      parts.push(slide.label, slide.name, slide.line)
      break
    case 'take':
      parts.push(slide.label, slide.title, `${slide.mine} mine`, `${slide.mal} MAL`, slide.verdict)
      break
    case 'pick':
      parts.push(slide.label, slide.title, slide.score)
      break
    case 'seasons':
      parts.push(slide.label)
      for (const row of slide.rows) parts.push(row.season, row.title, row.score)
      break
    case 'rewatched':
      parts.push(slide.label, slide.figure.text)
      for (const row of slide.rows) parts.push(row.title, row.score)
      parts.push(slide.more)
      break
    case 'topFive':
      parts.push(slide.label)
      for (const row of slide.rows) parts.push(`${row.place}`, row.title, row.score)
      break
    case 'summary':
      parts.push(String(slide.year), 'Wrapped', slide.period, slide.countText, slide.topShow?.title ?? null, ...slide.topFive)
      for (const figure of slide.figures) parts.push(figure.label, figure.value)
      break
  }
  return parts.filter((part): part is string => part !== null && part !== '').join('. ')
}

// What a slide is called where it is named in words: "The Busiest day image was not saved".
export function slideName(slide: WrappedSlide): string {
  if (slide.kind === 'opening') return 'Opening'
  if (slide.kind === 'summary') return 'Summary'
  return slide.label
}

// A slide's place, as assistive technology announces it ("Slide 3 of 19").
export function wrappedSlideLabel(index: number, count: number): string {
  return `Slide ${index + 1} of ${count}`
}
