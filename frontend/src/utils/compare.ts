import type { CompareAnimeDto, MyListItemDto, UserAnimeEntryDto, WatchStatus } from '../api/types.ts'
import type { FilterMultiSelectOption } from '../components/FilterMultiSelect.tsx'
import type { ListFileEntry } from './compareFile.ts'
import { mediaTypeFilterOptions, pickDisplayTitle } from './anime.ts'

// The compare page's model (add-list-comparison design.md D4 to D6): one row per
// anime in either list, each in one of six types, and the score gaps, counts,
// filters and sorts worked out over those rows in the browser. Nothing here
// reaches the server.

// The six types, in the order their sections run down the page.
export type CompareType = 'same' | 'higher' | 'lower' | 'unscored' | 'theirsOnly' | 'mineOnly'

export const COMPARE_TYPES: readonly CompareType[] = ['same', 'higher', 'lower', 'unscored', 'theirsOnly', 'mineOnly']

export const COMPARE_TYPE_LABELS: Record<CompareType, string> = {
  same: 'Same score',
  higher: 'I scored higher',
  lower: 'I scored lower',
  unscored: 'No score to compare',
  theirsOnly: "I don't have this",
  mineOnly: "They don't have this",
}

export type CompareSortKey = 'myScore' | 'theirScore' | 'malScore' | 'scoreGap' | 'alphabetical'

export const COMPARE_SORT_OPTIONS: { value: CompareSortKey; label: string }[] = [
  { value: 'myScore', label: 'My score' },
  { value: 'theirScore', label: 'Their score' },
  { value: 'malScore', label: 'MAL score' },
  { value: 'scoreGap', label: 'Score gap' },
  { value: 'alphabetical', label: 'Alphabetical' },
]

export const DEFAULT_COMPARE_SORT: CompareSortKey = 'myScore'

const NO_NAMES: readonly string[] = []

// One list's hold on an anime. `score` is null when that list holds it unscored.
// The two counts are what the stats read (add-compare-stats design.md D3).
export type CompareSide = {
  status: WatchStatus
  score: number | null
  episodesWatched: number
  rewatchCount: number
}

export type CompareRow = {
  animeId: number
  type: CompareType
  title: string
  englishTitle: string | null
  // The English-preferred title the card shows, which Alphabetical sorts by.
  displayTitle: string
  pictureUrl: string | null
  mediaType: string | null
  malScore: number | null
  // What the entry editor needs to edit an anime added from a card.
  totalEpisodes: number | null
  airingStatus: string | null
  episodesAired: number | null
  // A stored Rx rating. Only the card of an anime held by the file alone is ever
  // left out for it (cardRows).
  isHentai: boolean
  // What the stats read about the anime itself (add-compare-stats design.md D3),
  // from where its title comes from: empty lists and nulls while nothing is known.
  genres: readonly string[]
  studios: readonly string[]
  airedFrom: string | null
  averageEpisodeDurationSeconds: number | null
  // The app holds a record of the anime. A row the file alone describes is plain:
  // the file's title, no picture and no type, and nothing to add.
  stored: boolean
  // Left is this device's list, right is the file's. null where that list doesn't
  // hold the anime.
  mine: CompareSide | null
  theirs: CompareSide | null
  // My overall rank (anime-ranking) as the my-list read gave it: null for an anime
  // my ranking leaves out, and for one that read didn't hold. It stays as read
  // until the next read, as on My list.
  myRank: number | null
  // My whole entry, for the editor.
  entry: UserAnimeEntryDto | null
}

// An add or an editor save made from a card, kept over the my-list read until the
// next one: the saved entry, or null for an entry deleted in the editor.
export type CompareEdits = Readonly<Record<number, UserAnimeEntryDto | null>>

// The type a card had when it was added or saved from, held until a control
// changes so the card doesn't move under the pointer (design D10).
export type ComparePins = Readonly<Record<number, CompareType>>

export type CompareInputs = {
  myList: readonly MyListItemDto[]
  myEdits: CompareEdits
  // The held list. A MyAnimeList user's counts as a file throughout this module
  // (compare-with-a-mal-user design.md D9).
  fileEntries: readonly ListFileEntry[]
  // The lookup's stored anime, by id.
  lookup: ReadonlyMap<number, CompareAnimeDto>
  // Anime this page fetched from MyAnimeList since the lookup was read.
  fetched: Readonly<Record<number, CompareAnimeDto>>
  pins: ComparePins
}

// The type an anime falls into from the two sides alone.
export function classify(mine: CompareSide | null, theirs: CompareSide | null): CompareType {
  if (mine && theirs) {
    if (mine.score == null || theirs.score == null) return 'unscored'
    if (mine.score === theirs.score) return 'same'
    return mine.score > theirs.score ? 'higher' : 'lower'
  }
  return mine ? 'mineOnly' : 'theirsOnly'
}

// One row per anime in either list (design D4). My side is my list as the my-list
// read has it, with this page's own edits over it. Where a card's details come
// from, in order: my-list data, then a record fetched on this page, then the
// lookup's record, then the file's own titles. A pin overrides the type. Every
// anime of both lists gets a row, Rx anime included: the stats count both whole
// lists, and cardRows leaves out the cards Hide NSFW hides (add-compare-stats
// design.md D3).
export function buildCompareRows(inputs: CompareInputs): CompareRow[] {
  const { myList, myEdits, fileEntries, lookup, fetched, pins } = inputs
  const listItems = new Map<number, MyListItemDto>()
  for (const item of myList) listItems.set(item.animeId, item)
  const fileById = new Map<number, ListFileEntry>()
  for (const entry of fileEntries) fileById.set(entry.animeId, entry)

  const ids = new Set<number>(listItems.keys())
  for (const key of Object.keys(myEdits)) ids.add(Number(key))
  for (const id of fileById.keys()) ids.add(id)

  const rows: CompareRow[] = []
  for (const animeId of ids) {
    const listItem = listItems.get(animeId) ?? null
    const entry = Object.hasOwn(myEdits, animeId) ? myEdits[animeId] : (listItem?.entry ?? null)
    const fileEntry = fileById.get(animeId) ?? null
    if (!entry && !fileEntry) continue

    const record = fetched[animeId] ?? lookup.get(animeId) ?? null
    const source = listItem ?? record
    // An anime added from an earlier file, which neither the my-list read nor this
    // file describes yet: nothing to draw it with until my list is read again.
    if (!source && !fileEntry) continue

    const mine: CompareSide | null = entry
      ? { status: entry.status, score: entry.myScore, episodesWatched: entry.episodesWatched, rewatchCount: entry.rewatchCount }
      : null
    const theirs: CompareSide | null = fileEntry
      ? {
          status: fileEntry.status,
          score: fileEntry.score,
          episodesWatched: fileEntry.episodesWatched,
          rewatchCount: fileEntry.rewatchCount,
        }
      : null
    const type = pins[animeId] ?? classify(mine, theirs)

    const title = source ? source.title : (fileEntry?.title ?? '')
    const englishTitle = source ? source.englishTitle : (fileEntry?.englishTitle ?? null)
    rows.push({
      animeId,
      type,
      title,
      englishTitle,
      displayTitle: pickDisplayTitle(title, englishTitle),
      pictureUrl: source?.pictureUrl ?? null,
      mediaType: source?.mediaType ?? null,
      malScore: source?.malScore ?? null,
      totalEpisodes: source?.totalEpisodes ?? null,
      airingStatus: source?.airingStatus ?? null,
      episodesAired: source?.episodesAired ?? null,
      isHentai: record?.isHentai ?? false,
      genres: source?.genres ?? NO_NAMES,
      studios: source?.studios ?? NO_NAMES,
      airedFrom: source?.airedFrom ?? null,
      averageEpisodeDurationSeconds: source?.averageEpisodeDurationSeconds ?? null,
      stored: source !== null,
      mine,
      theirs,
      myRank: entry ? (listItem?.myRank ?? null) : null,
      entry,
    })
  }
  return rows
}

// The cards' rows: every row but those Hide NSFW hides, an Rx anime only the file
// holds (list-comparison "Hide NSFW leaves out Rx anime that only the file holds").
// An anime in my list is kept whatever its rating, as My list keeps it. The
// sections, the chip counts, the Type filter and the fetch order read these; the
// stats read every row.
export function cardRows(rows: readonly CompareRow[], hideHentai: boolean): readonly CompareRow[] {
  return hideHentai ? rows.filter((row) => !(row.type === 'theirsOnly' && row.isHentai)) : rows
}

// How far apart the two scores are, whichever is higher; null unless both are
// scored.
export function scoreGap(row: Pick<CompareRow, 'mine' | 'theirs'>): number | null {
  const mine = row.mine?.score
  const theirs = row.theirs?.score
  return mine != null && theirs != null ? Math.abs(mine - theirs) : null
}

// The score gaps (add-compare-stats design.md D8), over every row of the three
// scored types: how many anime we have both scored, how many of those are the same
// score, 1, 2, 3, and 4 or more apart, whichever is higher, so they always add up to
// scoredByBoth, a pinned card included; and the average gap to one decimal, rounded
// from whole numbers (half up on exact tenths), null when nothing is scored on both
// sides.
export type ScoreGaps = readonly [same: number, one: number, two: number, three: number, fourOrMore: number]

export type CompareSummary = {
  scoredByBoth: number
  gaps: ScoreGaps
  averageGap: number | null
}

export function summarize(rows: readonly CompareRow[]): CompareSummary {
  let count = 0
  let apart = 0
  const gaps: [number, number, number, number, number] = [0, 0, 0, 0, 0]
  for (const row of rows) {
    if (row.type !== 'same' && row.type !== 'higher' && row.type !== 'lower') continue
    const mine = row.mine?.score
    const theirs = row.theirs?.score
    if (mine == null || theirs == null) continue
    count++
    const gap = Math.abs(mine - theirs)
    apart += gap
    gaps[Math.min(gap, 4)]++
  }
  return { scoredByBoth: count, gaps, averageGap: count === 0 ? null : Math.round((apart * 10) / count) / 10 }
}

// Each type's count over the whole comparison: the chips' own numbers.
export function countByType(rows: readonly CompareRow[]): Record<CompareType, number> {
  const counts: Record<CompareType, number> = { same: 0, higher: 0, lower: 0, unscored: 0, theirsOnly: 0, mineOnly: 0 }
  for (const row of rows) counts[row.type]++
  return counts
}

// The Type filter's options: every media type present in the comparison, Unknown
// where a type isn't known (a plain card counts as Unknown), plus whatever is
// ticked, so a tick can always be taken off.
export function typeFilterOptions(rows: readonly CompareRow[], ticked: readonly string[]): FilterMultiSelectOption[] {
  const values: (string | null)[] = rows.map((row) => row.mediaType)
  for (const value of ticked) values.push(value === 'unknown' ? null : value)
  return mediaTypeFilterOptions(values)
}

export type CompareFilters = {
  // Picked type chips; none is All.
  types: readonly CompareType[]
  // The find field's text.
  query: string
  // Ticked media types, 'unknown' for no known type; none narrows nothing.
  mediaTypes: readonly string[]
}

// The chips, the find field and the Type filter, together. Find matches the title
// or the English title, ignoring case; a plain card is matched by the file's title.
export function filterRows(rows: readonly CompareRow[], filters: CompareFilters): CompareRow[] {
  const needle = filters.query.trim().toLowerCase()
  return rows.filter(
    (row) =>
      (filters.types.length === 0 || filters.types.includes(row.type)) &&
      (needle === '' ||
        row.title.toLowerCase().includes(needle) ||
        (row.englishTitle?.toLowerCase().includes(needle) ?? false)) &&
      (filters.mediaTypes.length === 0 || filters.mediaTypes.includes(row.mediaType ?? 'unknown')),
  )
}

type Comparator = (a: CompareRow, b: CompareRow) => number

// One key's order with a missing value last (utils/anime.ts's nullsLast): both
// missing tie, one missing goes after the other, and only then are values compared.
function missingLast<V>(get: (row: CompareRow) => V | null, compare: (a: V, b: V) => number): Comparator {
  return (a, b) => {
    const va = get(a)
    const vb = get(b)
    if (va == null && vb == null) return 0
    if (va == null) return 1
    if (vb == null) return -1
    return compare(va, vb)
  }
}

const highestFirst = (a: number, b: number) => b - a

const byMyScore = missingLast((row) => row.mine?.score ?? null, highestFirst)
// My ranking, best-ranked first, with an anime it leaves out after the ranked ones.
// Only ever asked after my score ties, so it orders anime within one score.
const byMyRank = missingLast((row) => row.myRank, (a: number, b: number) => a - b)
const byTheirScore = missingLast((row) => row.theirs?.score ?? null, highestFirst)
// A blank title (a file entry that named none) counts as missing.
const byTitle = missingLast(
  (row) => (row.displayTitle.trim() === '' ? null : row.displayTitle),
  (a: string, b: string) => a.localeCompare(b),
)

const PRIMARY: Record<CompareSortKey, Comparator> = {
  myScore: byMyScore,
  theirScore: byTheirScore,
  malScore: missingLast((row) => row.malScore, highestFirst),
  scoreGap: missingLast(scoreGap, highestFirst),
  alphabetical: byTitle,
}

// The chosen key, then my score, my ranking, their score and the title (design
// D6), so every section has a sensible order under every key: under My score,
// anime I scored the same run in my ranking's order, as on My list, and I don't
// have this runs from their best down; under Score gap, Same score runs by the
// shared score. The anime id settles a full tie, so the order never rests on the
// sort's stability.
export function compareComparator(key: CompareSortKey): Comparator {
  const primary = PRIMARY[key]
  return (a, b) =>
    primary(a, b) || byMyScore(a, b) || byMyRank(a, b) || byTheirScore(a, b) || byTitle(a, b) || a.animeId - b.animeId
}

export type CompareSection = {
  type: CompareType
  rows: CompareRow[]
}

// The filtered rows as sections in their fixed order, each sorted, and none left
// empty.
export function buildSections(rows: readonly CompareRow[], sort: CompareSortKey): CompareSection[] {
  const byType = new Map<CompareType, CompareRow[]>()
  for (const row of rows) {
    const list = byType.get(row.type)
    if (list) list.push(row)
    else byType.set(row.type, [row])
  }
  const comparator = compareComparator(sort)
  const sections: CompareSection[] = []
  for (const type of COMPARE_TYPES) {
    const list = byType.get(type)
    if (list) sections.push({ type, rows: list.sort(comparator) })
  }
  return sections
}
