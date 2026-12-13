import type { StudioAnimeDto, StudioEntryDto } from '../api/types.ts'
import type { FilterMultiSelectOption } from '../components/FilterMultiSelect.tsx'
import {
  formatIsoDay,
  isScoreRevealableStatus,
  mediaTypeFilterOptions,
  pickDisplayTitle,
} from './anime.ts'
import { compareNames } from './compareStats.ts'

// A studio page's sections, worked out in the browser from the page's one read
// (add-studio-pages design.md D4): pure functions over the studio's stored anime, after
// the page's Hide NSFW filter, so the counts, the chart, the partners, the grid and its
// Type filter all agree about which anime the page shows. Ties always end at the title
// shown and then the anime id, so no order rests on a sort's stability.

// ---- Hide NSFW (studio-pages "Hide NSFW on a studio page", design.md D8) -------------

// While Hide NSFW is on, an anime MyAnimeList rates Rx is left out unless it is in my
// list: an anime of mine is always shown.
export function withoutHiddenNsfw(anime: readonly StudioAnimeDto[], hideNsfw: boolean): StudioAnimeDto[] {
  return hideNsfw ? anime.filter((item) => !(item.isHentai && item.entry === null)) : [...anime]
}

// ---- what I have seen --------------------------------------------------------------

// Watched is the profile's counted set: in my list with any status but Plan to watch.
export function isWatched(item: StudioAnimeDto): boolean {
  return item.entry !== null && item.entry.status !== 'PlanToWatch'
}

// Music videos, PVs and CMs are trailers and clips rather than works, so the three
// highlight sections leave them out, as Hidden gems does; the grid keeps them.
const CLIP_TYPES = new Set(['music', 'pv', 'cm'])

export function isClip(item: StudioAnimeDto): boolean {
  return item.mediaType !== null && CLIP_TYPES.has(item.mediaType.toLowerCase())
}

// ---- dates -------------------------------------------------------------------------

// The premiere day as stored, an ISO day; null when none is stored.
function premiereDay(item: StudioAnimeDto): string | null {
  return item.airedFrom ? item.airedFrom.slice(0, 10) : null
}

export function premiereYear(item: StudioAnimeDto): number | null {
  const day = premiereDay(item)
  return day === null ? null : Number(day.slice(0, 4))
}

// A date's ISO day in the browser's own calendar, which is the calendar "today" and
// "this season" are read in.
export function localIsoDay(date: Date): string {
  const month = String(date.getMonth() + 1).padStart(2, '0')
  const day = String(date.getDate()).padStart(2, '0')
  return `${date.getFullYear()}-${month}-${day}`
}

// The first day of the season holding an ISO day, by the season calendar the app uses
// everywhere: winter from 1 January, spring from 1 April, summer from 1 July, fall from
// 1 October.
export function seasonStartOf(isoDay: string): string {
  const month = Number(isoDay.slice(5, 7))
  const startMonth = Math.floor((month - 1) / 3) * 3 + 1
  return `${isoDay.slice(0, 4)}-${String(startMonth).padStart(2, '0')}-01`
}

// ---- shared tie-breaks -------------------------------------------------------------

export function displayTitleOf(item: StudioAnimeDto): string {
  return pickDisplayTitle(item.title, item.englishTitle)
}

type Comparator = (a: StudioAnimeDto, b: StudioAnimeDto) => number

const byTitle: Comparator = (a, b) => displayTitleOf(a).localeCompare(displayTitleOf(b)) || a.animeId - b.animeId

// A value that is missing sorts after every present one, whichever way the present
// ones are ordered.
function missingLast<T>(get: (item: StudioAnimeDto) => T | null, compare: (a: T, b: T) => number): Comparator {
  return (a, b) => {
    const va = get(a)
    const vb = get(b)
    if (va === null && vb === null) return 0
    if (va === null) return 1
    if (vb === null) return -1
    return compare(va, vb)
  }
}

const ascending = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0)
const descending = (a: string, b: string) => ascending(b, a)
const highestFirst = (a: number, b: number) => b - a
const lowestFirst = (a: number, b: number) => a - b

const byPremiereSoonest = missingLast(premiereDay, ascending)
const byPremiereLatest = missingLast(premiereDay, descending)
const byMalScore = missingLast((item) => item.malScore, highestFirst)
// MyAnimeList ranks popularity from 1; an anime with no rank (none, or 0) is unranked.
const byPopularity = missingLast((item) => (item.popularityRank && item.popularityRank > 0 ? item.popularityRank : null), lowestFirst)

// ---- Currently airing and Coming next (studio-pages "Currently airing lists the
// studio's anime airing now", "Coming next lists the studio's upcoming anime" and "Each
// Coming next anime says when it airs") -----------------------------------------------

// The stored airing status, with an empty one read as none stored.
function airingStatusOf(item: StudioAnimeDto): string | null {
  return item.airingStatus ? item.airingStatus : null
}

// The ISO day `days` days after an ISO day.
function addDays(isoDay: string, days: number): string {
  const date = new Date(`${isoDay}T00:00:00Z`)
  date.setUTCDate(date.getUTCDate() + days)
  return date.toISOString().slice(0, 10)
}

// Airing today by what is stored: a stored status of airing; or, with no status stored
// (an anime known only from a list), a premiere on or before today and a last episode,
// one a week from the premiere, today or later, so an anime of one episode airs on its
// premiere day alone. With no episode count stored either, it counts as airing through
// the season it premiered in. `today` is the browser's ISO day (localIsoDay).
export function isAiringNow(item: StudioAnimeDto, today: string): boolean {
  const status = airingStatusOf(item)
  if (status !== null) return status === 'currently_airing'
  const day = premiereDay(item)
  if (day === null || day > today) return false
  const episodes = item.totalEpisodes
  if (episodes === null || episodes <= 0) return day >= seasonStartOf(today)
  return addDays(day, 7 * (episodes - 1)) >= today
}

// Still to come by what is stored: a stored status of not yet aired, or, with no status
// stored, a premiere later than today. Any other stored status leaves it out.
export function isUpcoming(item: StudioAnimeDto, today: string): boolean {
  const status = airingStatusOf(item)
  if (status !== null) return status === 'not_yet_aired'
  const day = premiereDay(item)
  return day !== null && day > today
}

// The studio's anime airing now, never a clip: most popular first, then by MyAnimeList
// score, then title.
export function currentlyAiring(anime: readonly StudioAnimeDto[], today: string): StudioAnimeDto[] {
  return anime
    .filter((item) => !isClip(item) && isAiringNow(item, today))
    .sort((a, b) => byPopularity(a, b) || byMalScore(a, b) || byTitle(a, b))
}

export type ComingNextItem = { anime: StudioAnimeDto; label: string }

// When it airs: its premiere date when one is stored, and otherwise "Not announced". A
// year-only premiere is stored as 1 January, so it reads as that day.
export function comingNextLabel(item: StudioAnimeDto): string {
  const day = premiereDay(item)
  return day === null ? 'Not announced' : formatIsoDay(day)
}

// The studio's anime still to come, never a clip: by premiere date, soonest first, with
// no premiere date last.
export function comingNext(anime: readonly StudioAnimeDto[], today: string): ComingNextItem[] {
  return anime
    .filter((item) => !isClip(item) && isUpcoming(item, today))
    .sort((a, b) => byPremiereSoonest(a, b) || byTitle(a, b))
    .map((item) => ({ anime: item, label: comingNextLabel(item) }))
}

// ---- Best you haven't seen (studio-pages "Best you haven't seen") --------------------

export const BEST_UNSEEN_LIMIT = 10

// Up to ten anime I haven't seen (not in my list, or Plan to watch) that have a
// MyAnimeList score, never a clip: highest score first, then most popular, then title.
// No order here reads the hide toggle (design.md D7).
export function bestUnseen(anime: readonly StudioAnimeDto[]): StudioAnimeDto[] {
  return anime
    .filter((item) => !isWatched(item) && item.malScore !== null && !isClip(item))
    .sort((a, b) => byMalScore(a, b) || byPopularity(a, b) || byTitle(a, b))
    .slice(0, BEST_UNSEEN_LIMIT)
}

// ---- My favourites (studio-pages "My favourites") ------------------------------------

export const FAVOURITES_LIMIT = 5

// My favourite anime of the studio: those of mine my ranking holds (anime-ranking: by my
// score, then my own order among equal scores), best first, up to five. Never one I
// dropped or a clip, which my ranking still places, and never Plan to watch, which it
// doesn't hold.
export function myFavourites(anime: readonly StudioAnimeDto[]): StudioAnimeDto[] {
  return anime
    .filter(
      (item) =>
        item.entry !== null &&
        item.entry.myRank !== null &&
        item.entry.status !== 'Dropped' &&
        item.entry.status !== 'PlanToWatch' &&
        !isClip(item),
    )
    .sort((a, b) => a.entry!.myRank! - b.entry!.myRank!)
    .slice(0, FAVOURITES_LIMIT)
}

// ---- the header's poster fan (design.md D5) -------------------------------------------

export const HERO_POSTER_LIMIT = 5

// The studio's best-known works, for the header: its most popular anime with a picture,
// never a clip, most popular first (unranked last), then by MyAnimeList score and title.
export function heroPosters(anime: readonly StudioAnimeDto[]): StudioAnimeDto[] {
  return anime
    .filter((item) => !!item.pictureUrl && !isClip(item))
    .sort((a, b) => byPopularity(a, b) || byMalScore(a, b) || byTitle(a, b))
    .slice(0, HERO_POSTER_LIMIT)
}

// Where each of the fan's posters sits, in the order heroPosters gives them: the most
// popular in the middle and in front, the next ones alternately left and right of it.
// 0 is the middle, -1 the first place to its left, 1 the first to its right, and so on.
export function fanSlots(count: number): number[] {
  return Array.from({ length: count }, (_, index) => (index % 2 === 1 ? -(index + 1) / 2 : index / 2))
}

// ---- Year by year (studio-pages "Year by year charts the studio's output") ----------

export type YearBar = { year: number; total: number; watched: number }

// Every year from the first premiere to the last, a year with none included as an
// empty one; clips and undated anime left out. Watched is the counted set.
export function yearByYear(anime: readonly StudioAnimeDto[]): YearBar[] {
  const byYear = new Map<number, YearBar>()
  for (const item of anime) {
    if (isClip(item)) continue
    const year = premiereYear(item)
    if (year === null) continue
    const bar = byYear.get(year) ?? { year, total: 0, watched: 0 }
    bar.total++
    if (isWatched(item)) bar.watched++
    byYear.set(year, bar)
  }
  if (byYear.size === 0) return []
  const years = [...byYear.keys()]
  const first = Math.min(...years)
  const last = Math.max(...years)
  const bars: YearBar[] = []
  for (let year = first; year <= last; year++) bars.push(byYear.get(year) ?? { year, total: 0, watched: 0 })
  return bars
}

// The years labelled under the chart, from how far apart the years are drawn (`pitch`, in
// px): the first and the last always, and between them every year, every second, fifth,
// tenth… whichever is the first step with room for a label, a label left out when it would
// run into the first's or the last's.
export const YEAR_LABEL_ROOM = 36

export function labelledYears(bars: readonly YearBar[], pitch: number): Set<number> {
  if (bars.length === 0) return new Set()
  const first = bars[0].year
  const last = bars[bars.length - 1].year
  const step = [1, 2, 5, 10, 20, 50].find((candidate) => candidate * pitch >= YEAR_LABEL_ROOM) ?? 100
  const apart = Math.ceil(YEAR_LABEL_ROOM / Math.max(pitch, 1))
  const years = new Set([first, last])
  for (const { year } of bars) {
    if (year % step === 0 && year - first >= apart && last - year >= apart) years.add(year)
  }
  return years
}

// ---- Works often with (studio-pages "Works often with lists the studios credited
// beside this one") -------------------------------------------------------------------

export type StudioPartner = { name: string; count: number }

export const PARTNER_LIMIT = 5

// The other names credited beside this one, each counted once per anime: most shared
// anime first, then by name ignoring case as the profile orders names (compareNames).
export function worksOftenWith(anime: readonly StudioAnimeDto[], name: string): StudioPartner[] {
  const counts = new Map<string, number>()
  for (const item of anime) {
    for (const partner of new Set(item.studios)) {
      if (partner === name || partner.trim() === '') continue
      counts.set(partner, (counts.get(partner) ?? 0) + 1)
    }
  }
  return [...counts]
    .map(([partner, count]) => ({ name: partner, count }))
    .sort((a, b) => b.count - a.count || compareNames(a.name, b.name))
    .slice(0, PARTNER_LIMIT)
}

// ---- Everything they made (studio-pages "Everything they made can be narrowed" and
// "can be sorted") -------------------------------------------------------------------

export type StudioShow = 'all' | 'mine' | 'notMine'

export const STUDIO_SHOW_OPTIONS: { value: StudioShow; label: string }[] = [
  { value: 'all', label: 'All' },
  { value: 'mine', label: 'In my list' },
  { value: 'notMine', label: 'Not in my list' },
]

export type StudioSort = 'newest' | 'oldest' | 'malScore' | 'myScore' | 'popularity' | 'title'

export const STUDIO_SORT_OPTIONS: { value: StudioSort; label: string }[] = [
  { value: 'newest', label: 'Newest' },
  { value: 'oldest', label: 'Oldest' },
  { value: 'malScore', label: 'MAL score' },
  { value: 'myScore', label: 'My score' },
  { value: 'popularity', label: 'Popularity' },
  { value: 'title', label: 'Title' },
]

export const DEFAULT_STUDIO_SHOW: StudioShow = 'all'
export const DEFAULT_STUDIO_SORT: StudioSort = 'newest'

// A restored or hand-made value that is no longer a choice reads as the default.
export function isStudioShow(value: unknown): value is StudioShow {
  return STUDIO_SHOW_OPTIONS.some((option) => option.value === value)
}

export function isStudioSort(value: unknown): value is StudioSort {
  return STUDIO_SORT_OPTIONS.some((option) => option.value === value)
}

// The Type filter's value for an anime: its media type, or 'unknown' with none (or with
// MyAnimeList's own "unknown").
export function typeKeyOf(item: StudioAnimeDto): string {
  return item.mediaType ? item.mediaType : 'unknown'
}

// The types among the page's anime, plus whatever is ticked, so a tick can always be
// taken off. MyAnimeList's own "unknown" is offered as Unknown, as a missing type is.
export function studioTypeOptions(anime: readonly StudioAnimeDto[], ticked: readonly string[]): FilterMultiSelectOption[] {
  const known = (value: string) => (value === 'unknown' ? null : value)
  const values: (string | null)[] = anime.map((item) => (item.mediaType ? known(item.mediaType) : null))
  for (const value of ticked) values.push(known(value))
  return mediaTypeFilterOptions(values)
}

const isMineScored = (item: StudioAnimeDto) => item.entry !== null && item.entry.myScore !== null
const byMyRank = missingLast((item) => item.entry?.myRank ?? null, lowestFirst)

// My score: my scored anime first, in my ranking's order (my score, then my ranking's
// place among equal scores), then the rest by Newest.
const byMyScore: Comparator = (a, b) => {
  const scoredA = isMineScored(a)
  const scoredB = isMineScored(b)
  if (scoredA !== scoredB) return scoredA ? -1 : 1
  if (!scoredA) return byPremiereLatest(a, b)
  return b.entry!.myScore! - a.entry!.myScore! || byMyRank(a, b)
}

const SORTS: Record<StudioSort, Comparator> = {
  newest: byPremiereLatest,
  oldest: byPremiereSoonest,
  malScore: byMalScore,
  myScore: byMyScore,
  popularity: byPopularity,
  title: () => 0,
}

export function studioComparator(sort: StudioSort): Comparator {
  const primary = SORTS[sort]
  return (a, b) => primary(a, b) || byTitle(a, b)
}

// The grid's anime: Show (All, In my list whatever its status, Not in my list) and the
// ticked types (none ticked narrows nothing), in the chosen order.
export function studioGrid(
  anime: readonly StudioAnimeDto[],
  show: StudioShow,
  types: readonly string[],
  sort: StudioSort,
): StudioAnimeDto[] {
  return anime
    .filter((item) => show === 'all' || (show === 'mine') === (item.entry !== null))
    .filter((item) => types.length === 0 || types.includes(typeKeyOf(item)))
    .sort(studioComparator(sort))
}

// ---- scores (studio-pages "MyAnimeList scores on a studio page follow the hide toggle",
// design.md D7) -------------------------------------------------------------------------

// Whether a card's or tile's MyAnimeList score is drawn: always while scores are shown;
// while they are hidden, only for an anime of mine that is Completed, Dropped or
// Rewatching with the always-show setting on. Otherwise nothing is drawn in its place.
export function showsMalScore(entry: StudioEntryDto | null, hidden: boolean, alwaysShowSettled: boolean): boolean {
  if (!hidden) return true
  return entry !== null && alwaysShowSettled && isScoreRevealableStatus(entry.status)
}

// ---- whole tiles in the strips (studio-pages "The strips share a row", design.md D5, D14,
// D15) ---------------------------------------------------------------------------------

// The strip row as the page lays it out, measured from it so the stylesheet stays the one
// place the sizes are set: the row's width and the room between its boxes, a strip box's
// padding and border on both sides together, a tile's standard width and the room between
// tiles, each drawn strip's heading at its own width, in the page's order (a box is never
// narrower than its heading), and whether the stylesheet puts the boxes one beneath the
// other.
export type StripGeometry = {
  rowWidth: number
  rowGap: number
  boxChrome: number
  tile: number
  tileGap: number
  headings: readonly number[]
  stacked: boolean
}

// How many whole tiles of a strip holding `count` fit a box at most `room` px wide: never
// more than it holds, never fewer than one.
function wholeTiles(room: number, count: number, geometry: StripGeometry, tile = geometry.tile): number {
  // The small allowance keeps a fit that is exact on paper from falling a hair short in
  // floating point (663 / 132.6 must give 5, not 4.999…).
  const fit = Math.floor((room - geometry.boxChrome + geometry.tileGap) / (tile + geometry.tileGap) + 1e-9)
  return Math.max(1, Math.min(count, fit))
}

// The width of a strip showing `tiles` whole tiles: its tiles and the room between them.
export function stripWidth(tiles: number, geometry: Pick<StripGeometry, 'tile' | 'tileGap'>): number {
  return tiles === 0 ? 0 : tiles * (geometry.tile + geometry.tileGap) - geometry.tileGap
}

// The width the boxes of strips showing `shown` tiles take side by side, the room between
// them included, each box as wide as its tiles or its heading.
function rowWidthOf(shown: readonly number[], geometry: StripGeometry, tile: number): number {
  const boxes = shown.reduce(
    (sum, tiles, index) =>
      sum + Math.max(stripWidth(tiles, { tile, tileGap: geometry.tileGap }), geometry.headings[index]) + geometry.boxChrome,
    0,
  )
  return boxes + (shown.length - 1) * geometry.rowGap
}

// How `total` whole tiles are shared among strips side by side, holding `counts`: as evenly
// as the counts allow. Going from the strip holding fewest to the one holding most (on a
// tie the earlier on the page first), each takes an even share of the tiles still to give,
// or all it holds when that is fewer; the last takes the rest, so where the tiles don't
// divide evenly, the fuller strips get the extra. Null when some strip would get none.
export function shareTiles(total: number, counts: readonly number[]): number[] | null {
  const order = counts.map((_, index) => index).sort((a, b) => counts[a] - counts[b] || a - b)
  const shown = counts.map(() => 0)
  let left = total
  order.forEach((index, place) => {
    const strips = order.length - place
    const share = strips === 1 ? left : Math.min(counts[index], Math.floor(left / strips))
    shown[index] = share
    left -= share
  })
  return shown.every((tiles, index) => tiles >= 1 && tiles <= counts[index]) ? shown : null
}

// How many tiles each strip shows before it is scrolled, every one of them whole, at the
// standard tile width: each box is only as wide as its tiles or its heading, so none is cut
// at its edge. Alone, or one beneath the other, a strip has the row to itself. Side by
// side, the most tiles whose boxes fit the row, shared out as shareTiles shares them.
// `counts` are the drawn strips' tiles, each at least one, in the page's order.
export function stripTiles(geometry: StripGeometry, counts: readonly number[]): number[] {
  if (geometry.stacked || counts.length === 1) return counts.map((count) => wholeTiles(geometry.rowWidth, count, geometry))
  const all = counts.reduce((sum, count) => sum + count, 0)
  for (let total = all; total > counts.length; total--) {
    const shown = shareTiles(total, counts)
    if (shown !== null && rowWidthOf(shown, geometry, geometry.tile) <= geometry.rowWidth + 1e-9) return shown
  }
  return counts.map(() => 1)
}

// The tile width at which strips side by side showing `shown` tiles fill the row exactly,
// a box narrower than its heading taking its heading's width; null when no width does
// (every box as wide as its heading). Each box found narrower than its heading is held at
// its heading and the width worked out again for the rest, until none is.
function fillingTile(shown: readonly number[], geometry: StripGeometry): number | null {
  const room = geometry.rowWidth - (shown.length - 1) * geometry.rowGap - shown.length * geometry.boxChrome
  const held = new Set<number>()
  for (;;) {
    let fixed = 0
    let tiles = 0
    shown.forEach((count, index) => {
      if (held.has(index)) fixed += geometry.headings[index]
      else {
        fixed += (count - 1) * geometry.tileGap
        tiles += count
      }
    })
    if (tiles === 0) return null
    const tile = (room - fixed) / tiles
    const narrow = shown
      .map((_, index) => index)
      .filter((index) => !held.has(index) && stripWidth(shown[index], { tile, tileGap: geometry.tileGap }) < geometry.headings[index])
    if (narrow.length === 0) return tile
    for (const index of narrow) held.add(index)
  }
}

// How far a strip's tiles may stretch or shrink from their standard width to fill the row
// edge to edge with whole tiles: a quarter larger, a fifth smaller.
export const STRIP_TILE_STRETCH = { shrink: 0.8, grow: 1.25 }

// What the strips show before they are scrolled: each drawn strip's whole tiles, in the
// page's order, and the width all of them share.
export type StripLayout = { shown: number[]; tile: number }

// The strips fill the row edge to edge with whole tiles where they can (design.md D14,
// D15): one tile width for all of them, as near the standard as fills the row exactly,
// within the stretch above. Side by side, every number of tiles is tried, shared out as
// shareTiles shares them, at the width where those tiles and the boxes fill the row (a box
// narrower than its heading is as wide as its heading, the others sized to fill the rest);
// alone or stacked, the width at which the fullest strip fills its box, the others showing
// their tiles at that width. Where no width in that range fills the row (too few tiles),
// the strips keep the standard width and each box is only as wide as its tiles
// (stripTiles). `counts` are the drawn strips' tiles, each at least one, in the page's
// order.
export function stripLayout(geometry: StripGeometry, counts: readonly number[]): StripLayout {
  const lowest = geometry.tile * STRIP_TILE_STRETCH.shrink
  const highest = geometry.tile * STRIP_TILE_STRETCH.grow
  const candidates: StripLayout[] = []

  if (geometry.stacked || counts.length === 1) {
    // Each strip has the row's width for its box; the one with most tiles sets the width.
    const room = geometry.rowWidth - geometry.boxChrome
    const most = Math.max(...counts)
    for (let n = 1; n <= most; n++) {
      const tile = (room - (n - 1) * geometry.tileGap) / n
      candidates.push({ shown: counts.map((count) => Math.min(count, n)), tile })
    }
  } else {
    const all = counts.reduce((sum, count) => sum + count, 0)
    for (let total = counts.length; total <= all; total++) {
      const shown = shareTiles(total, counts)
      if (shown === null) continue
      const tile = fillingTile(shown, geometry)
      if (tile !== null) candidates.push({ shown, tile })
    }
  }
  // The usable width nearest the standard; on a tie, the first found (fewer, larger tiles).
  const chosen = candidates
    .filter((candidate) => candidate.tile >= lowest - 1e-9 && candidate.tile <= highest + 1e-9)
    .reduce<StripLayout | null>(
      (nearest, candidate) =>
        nearest === null || Math.abs(candidate.tile - geometry.tile) < Math.abs(nearest.tile - geometry.tile)
          ? candidate
          : nearest,
      null,
    )
  return chosen ?? { shown: stripTiles(geometry, counts), tile: geometry.tile }
}
