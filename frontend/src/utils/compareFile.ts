import type { WatchStatus } from '../api/types.ts'
import { formatIsoDay } from './anime.ts'

// Reads a list file for the compare page, in the browser (add-list-comparison design.md D3): a
// BetterMAL list backup, or MyAnimeList's anime list export as plain XML or as the gzip
// MyAnimeList hands out. Which kind a file is comes from its bytes, never from its name. Nothing
// is sent or stored here; the caller keeps what this returns in memory.

export type ListFileKind = 'listBackup' | 'malExport'

export type ListFileEntry = {
  animeId: number
  title: string
  englishTitle: string | null
  status: WatchStatus
  score: number | null
  // For the stats (add-compare-stats design.md D7). Read leniently: a count left out, or
  // given as anything but a whole number of 0 or more, reads 0 and never refuses the file.
  episodesWatched: number
  rewatchCount: number
}

// How the page names the file's side: `name` is "Windows · Chrome" or "Kaori's MyAnimeList
// list", and a backup's `detail` is "backed up 3 Dec 2026".
export type ListFileLabel = {
  name: string
  detail: string | null
}

export type ParsedListFile = {
  ok: true
  kind: ListFileKind
  label: ListFileLabel
  fileName: string
  entries: ListFileEntry[]
}

export type ListFileRefusalKind =
  | 'notAList'
  | 'transferExport'
  | 'mangaList'
  | 'newerBackup'
  | 'damaged'
  | 'tooLarge'
  | 'unreadable'

export type ListFileRefusal = {
  ok: false
  kind: ListFileRefusalKind
  message: string
}

export const LIST_FILE_REFUSALS: Record<ListFileRefusalKind, string> = {
  notAList: "This isn't a list file. Use a list backup from BetterMAL or a list export from MyAnimeList.",
  transferExport: 'This is an export for another device, not a list.',
  mangaList: 'This is a manga list. Only anime lists can be compared.',
  newerBackup: 'This list was backed up by a newer version of BetterMAL.',
  damaged: 'This list file is damaged.',
  tooLarge: 'This file is too large to be a list.',
  unreadable: "This file couldn't be read.",
}

// A 5,000-anime backup is about 1.5 MB and MyAnimeList's export of the same list about 4 MB, so
// these only stop a file that can't be a list, or a gzip made to unpack without end.
export const MAX_LIST_FILE_BYTES = 20 * 1024 * 1024
export const MAX_UNPACKED_LIST_BYTES = 50 * 1024 * 1024

// The server takes anime ids as 32-bit integers.
const MAX_ANIME_ID = 2_147_483_647
const MAX_COUNT = 2_147_483_647

const BACKUP_STATUSES: ReadonlySet<string> = new Set<WatchStatus>([
  'Watching', 'Completed', 'OnHold', 'Dropped', 'PlanToWatch', 'Rewatching',
])

// MyAnimeList's statuses as its export writes them, in words or as its status numbers. Words are
// matched ignoring case, spaces, hyphens and underscores, so "On-Hold", "Plan to Watch" and the
// API's "plan_to_watch" all read.
const MAL_STATUSES: ReadonlyMap<string, WatchStatus> = new Map<string, WatchStatus>([
  ['watching', 'Watching'],
  ['completed', 'Completed'],
  ['onhold', 'OnHold'],
  ['dropped', 'Dropped'],
  ['plantowatch', 'PlanToWatch'],
  ['1', 'Watching'],
  ['2', 'Completed'],
  ['3', 'OnHold'],
  ['4', 'Dropped'],
  ['6', 'PlanToWatch'],
])

// Members only a device-transfer export has.
const TRANSFER_MEMBERS = ['ranking', 'animePictures', 'series', 'activity']

const OPEN_BRACE = 0x7b
const OPEN_ANGLE = 0x3c

type ReadResult = Omit<ParsedListFile, 'fileName'> | ListFileRefusal

export async function readListFile(file: File): Promise<ParsedListFile | ListFileRefusal> {
  if (file.size > MAX_LIST_FILE_BYTES) return refuse('tooLarge')

  let bytes: Uint8Array
  try {
    const head = new Uint8Array(await file.slice(0, 2).arrayBuffer())
    if (head[0] === 0x1f && head[1] === 0x8b) {
      const unpacked = await gunzip(file)
      if (typeof unpacked === 'string') return refuse(unpacked)
      bytes = unpacked
    } else {
      bytes = new Uint8Array(await file.arrayBuffer())
    }
  } catch {
    return refuse('unreadable')
  }

  // Sniffed on the bytes, so a picture or a video is turned away without being decoded.
  const first = firstSignificantByte(bytes)
  if (first !== OPEN_BRACE && first !== OPEN_ANGLE) return refuse('notAList')

  const text = new TextDecoder().decode(bytes) // UTF-8, dropping a BOM
  const read = first === OPEN_BRACE ? readJson(text) : readXml(text)
  return read.ok ? { ...read, fileName: file.name } : read
}

// Unpacks a gzip file, counting bytes as they come and giving up past the cap. A stream that
// can't be unpacked (cut short or corrupt) is a damaged file.
async function gunzip(file: Blob): Promise<Uint8Array | 'tooLarge' | 'damaged'> {
  const reader = file.stream().pipeThrough(new DecompressionStream('gzip')).getReader()
  const chunks: Uint8Array[] = []
  let total = 0
  try {
    for (;;) {
      const { done, value } = await reader.read()
      if (done) break
      total += value.byteLength
      if (total > MAX_UNPACKED_LIST_BYTES) {
        await reader.cancel().catch(() => undefined)
        return 'tooLarge'
      }
      chunks.push(value)
    }
  } catch {
    return 'damaged'
  }

  const bytes = new Uint8Array(total)
  let offset = 0
  for (const chunk of chunks) {
    bytes.set(chunk, offset)
    offset += chunk.byteLength
  }
  return bytes
}

function firstSignificantByte(bytes: Uint8Array): number | null {
  let index = bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf ? 3 : 0
  for (; index < bytes.length; index++) {
    const byte = bytes[index]
    if (byte !== 0x20 && byte !== 0x09 && byte !== 0x0a && byte !== 0x0d) return byte
  }
  return null
}

function readJson(text: string): ReadResult {
  let root: unknown
  try {
    root = JSON.parse(text)
  } catch {
    return refuse('notAList')
  }
  if (!isRecord(root)) return refuse('notAList')

  if (root.kind === 'listBackup') {
    const version = root.formatVersion
    if (typeof version === 'number' && version > 1) return refuse('newerBackup')
    return version === 1 ? readBackup(root) : refuse('damaged')
  }

  if (root.kind === undefined && Number.isInteger(root.formatVersion) && TRANSFER_MEMBERS.some((member) => member in root)) {
    return refuse('transferExport')
  }

  return refuse('notAList')
}

// A backup of format 1. One entry the comparison can't use refuses the whole file, since a
// comparison missing some anime would mislead.
function readBackup(root: Record<string, unknown>): ReadResult {
  if (!Array.isArray(root.entries)) return refuse('damaged')

  const seen = new Set<number>()
  const entries: ListFileEntry[] = []
  for (const entry of root.entries) {
    if (!isRecord(entry)) return refuse('damaged')
    const { animeId, status, score: rawScore } = entry
    if (!isAnimeId(animeId) || seen.has(animeId)) return refuse('damaged')
    if (typeof status !== 'string' || !BACKUP_STATUSES.has(status)) return refuse('damaged')
    const score = rawScore === null ? null : isScore(rawScore, 1) ? rawScore : undefined
    if (score === undefined) return refuse('damaged')
    seen.add(animeId)
    entries.push({
      animeId,
      title: typeof entry.title === 'string' ? entry.title : '',
      englishTitle: nonBlank(entry.englishTitle),
      status: status as WatchStatus,
      score,
      episodesWatched: count(entry.episodesWatched),
      rewatchCount: count(entry.rewatchCount),
    })
  }

  const device = isRecord(root.device) ? root.device : {}
  const day = localIsoDay(root.exportedAt)
  return {
    ok: true,
    kind: 'listBackup',
    label: {
      name: nonBlank(device.name) ?? 'Another device',
      detail: day ? `backed up ${formatIsoDay(day)}` : null,
    },
    entries,
  }
}

// MyAnimeList's export: a `myanimelist` root holding `myinfo` and one `anime` element per anime.
// Elements the comparison doesn't use are read past.
function readXml(text: string): ReadResult {
  // DOMParser fetches no external entity. The XML declaration has to come first, so leading
  // whitespace goes.
  const doc = new DOMParser().parseFromString(text.trimStart(), 'application/xml')
  if (doc.getElementsByTagName('parsererror').length > 0) return refuse('notAList')
  const root = doc.documentElement
  if (!root || root.nodeName !== 'myanimelist') return refuse('notAList')

  const children = Array.from(root.children)
  const myinfo = children.find((child) => child.nodeName === 'myinfo') ?? null
  if (children.some((child) => child.nodeName === 'manga') || (myinfo && childText(myinfo, 'user_export_type') === '2')) {
    return refuse('mangaList')
  }

  const seen = new Set<number>()
  const entries: ListFileEntry[] = []
  for (const anime of children) {
    if (anime.nodeName !== 'anime') continue
    const animeId = wholeNumber(childText(anime, 'series_animedb_id'))
    if (animeId === null || !isAnimeId(animeId) || seen.has(animeId)) return refuse('damaged')
    const status = malStatus(childText(anime, 'my_status'))
    if (status === null) return refuse('damaged')
    const score = wholeNumber(childText(anime, 'my_score'))
    if (score === null || !isScore(score, 0)) return refuse('damaged')
    const rewatching = childText(anime, 'my_rewatching') === '1'
    // A rewatch in progress counts its rewatch episodes once it has some (design.md D7).
    const rewatchEpisodes = rewatching ? count(wholeNumber(childText(anime, 'my_rewatching_ep'))) : 0
    seen.add(animeId)
    entries.push({
      animeId,
      title: childText(anime, 'series_title') ?? '',
      englishTitle: null,
      status: rewatching ? 'Rewatching' : status,
      score: score === 0 ? null : score,
      episodesWatched: rewatchEpisodes > 0 ? rewatchEpisodes : count(wholeNumber(childText(anime, 'my_watched_episodes'))),
      // The times rewatched, not the times watched.
      rewatchCount: count(wholeNumber(childText(anime, 'my_times_watched'))),
    })
  }

  const userName = myinfo ? nonBlank(childText(myinfo, 'user_name')) : null
  return {
    ok: true,
    kind: 'malExport',
    label: { name: userName ? `${userName}'s MyAnimeList list` : 'A MyAnimeList list', detail: null },
    entries,
  }
}

function refuse(kind: ListFileRefusalKind): ListFileRefusal {
  return { ok: false, kind, message: LIST_FILE_REFUSALS[kind] }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isAnimeId(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 1 && value <= MAX_ANIME_ID
}

function isScore(value: unknown, lowest: number): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= lowest && value <= 10
}

// An episode or rewatch count, read leniently: anything but a whole number from 0 up to the
// 32-bit limit the app keeps counts in reads 0.
function count(value: unknown): number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0 && value <= MAX_COUNT ? value : 0
}

function nonBlank(value: unknown): string | null {
  return typeof value === 'string' && value.trim() !== '' ? value.trim() : null
}

// The trimmed text of a direct child element, or null when there is none.
function childText(parent: Element, name: string): string | null {
  for (const child of Array.from(parent.children)) {
    if (child.nodeName === name) return (child.textContent ?? '').trim()
  }
  return null
}

function wholeNumber(text: string | null): number | null {
  return text !== null && /^\d{1,10}$/.test(text) ? Number(text) : null
}

function malStatus(text: string | null): WatchStatus | null {
  return text === null ? null : MAL_STATUSES.get(text.toLowerCase().replace(/[\s_-]+/g, '')) ?? null
}

// The local day a timestamp falls on, as an ISO day. The fraction of a second is cut to
// milliseconds first: the backup writes up to seven digits, more than the format Date must read.
function localIsoDay(value: unknown): string | null {
  if (typeof value !== 'string') return null
  const date = new Date(value.replace(/(\.\d{3})\d+/, '$1'))
  if (Number.isNaN(date.getTime())) return null
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}
