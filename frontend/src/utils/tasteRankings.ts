import type { StudioRankingRowDto, TasteGenreDto, TasteStudioDto } from '../api/types.ts'
import type { RankingOverlayRow } from '../components/RankingOverlay.tsx'
import { formatRewatchTime, studioPageHref } from './anime.ts'

// The genre and studio rows (add-genre-and-studio-stats). One mapping each,
// shared by the recap's lists and the profile's Top genres and Top studios, so a
// genre or studio reads the same on both pages. `basis` says which order the row
// is shown in, and so which figure it carries: the anime count under 'count'
// (Most watched), the scored count and the weighted score under 'score' (Highest
// rated). The caller says where a row leads: a genre opens my list with the genre
// ticked, scoped to the recap's period on a recap and to the anime I have watched
// on the profile; a studio opens its studio page on both (add-studio-pages
// design.md D6).
export type TasteBasis = 'count' | 'score'

// The figure a genre or studio row reads, shared with the compare page's Top genres
// and Top studios (add-compare-stats design.md D9), which hold the same three figures.
export function tasteMeta(
  row: Pick<TasteGenreDto | TasteStudioDto, 'animeCount' | 'scoredCount' | 'weightedScore'>,
  basis: TasteBasis,
): string {
  if (basis === 'count') return `${row.animeCount} anime`
  return `${row.scoredCount} scored · ${row.weightedScore === null ? '—' : row.weightedScore.toFixed(2)}`
}

export function describeGenreRanking(row: TasteGenreDto, basis: TasteBasis, to: string): RankingOverlayRow {
  return { key: row.name, label: row.name, meta: tasteMeta(row, basis), to, posters: row.posters }
}

export function describeStudioRanking(row: TasteStudioDto, basis: TasteBasis, to: string): RankingOverlayRow {
  return { key: row.name, label: row.name, meta: tasteMeta(row, basis), to, posters: row.posters }
}

// ---- Top studios' orders (add-studio-pages design.md D12) ------------------------------

// Top studios' three orders, on the profile and in a studio page's overlay alike: the two
// every taste section has, and Time spent.
export type StudioOrder = TasteBasis | 'time'

export const STUDIO_ORDER_TABS: { value: StudioOrder; label: string }[] = [
  { value: 'count', label: 'Most watched' },
  { value: 'score', label: 'Highest rated' },
  { value: 'time', label: 'Time spent' },
]

const rankIn = (order: StudioOrder) => (row: StudioRankingRowDto): number | null =>
  order === 'count' ? row.countRank : order === 'score' ? row.scoreRank : row.timeRank

// An order is offered while some studio has a place in it: Most watched always (with any
// studio at all), Highest rated with something scored, Time spent with some time.
export function offeredStudioOrders(rows: readonly StudioRankingRowDto[]): StudioOrder[] {
  return STUDIO_ORDER_TABS.map((tab) => tab.value).filter((order) => rows.some((row) => rankIn(order)(row) !== null))
}

// The rows of an order: the studios with a place in it, in that order, each reading the
// figure the order is about and leading to its studio page.
export function studioOrderRows(rows: readonly StudioRankingRowDto[], order: StudioOrder): RankingOverlayRow[] {
  const rank = rankIn(order)
  return rows
    .filter((row) => rank(row) !== null)
    .sort((a, b) => rank(a)! - rank(b)!)
    .map((row) => ({
      key: row.name,
      label: row.name,
      meta: order === 'time' ? formatRewatchTime(row.watchedSeconds) : tasteMeta(row, order),
      to: studioPageHref(row.name),
      posters: row.posters,
    }))
}
