import type { ScoreHistoryAiringDto, ScoreHistoryDto, ScoreHistoryMarkerDto } from '../api/types.ts'
import { formatEpisodeRange, mediaTypeLabel, pickDisplayTitle } from './anime.ts'

// The rules behind the Score history graph (redesign-score-history design.md D2,
// D8-D10) as plain functions with no React and no DOM: which days can be picked
// and what they read out, the line, and what gives way where there is no room.
// ScoreHistoryChart and ScoreHistoryOverlay only draw what they return.

const MS_PER_DAY = 86_400_000

// A score history's dates are calendar dates (yyyy-MM-dd), not instants. They
// are split by hand and counted in days from a fixed UTC origin, never passed
// to `new Date(string)`, so the viewer's timezone cannot move a point across
// midnight.
function parseIsoDate(iso: string): { year: number; month: number; day: number } {
  const [year, month, day] = iso.split('-').map(Number)
  return { year, month, day }
}

function civilDay(year: number, month: number, day: number): number {
  return Date.UTC(year, month - 1, day) / MS_PER_DAY
}

/** Whole days from a fixed origin: the horizontal axis is proportional to this. */
function dayNumber(iso: string): number {
  const { year, month, day } = parseIsoDate(iso)
  return civilDay(year, month, day)
}

function pad2(value: number): string {
  return String(value).padStart(2, '0')
}

/** `dd.mm`, the axis's date. A year appears on its own. */
export function formatDayMonth(iso: string): string {
  const { month, day } = parseIsoDate(iso)
  return `${pad2(day)}.${pad2(month)}`
}

/** `dd.mm.yyyy`, for a date read away from the axis, where no year mark may be near. */
function formatFullDate(iso: string): string {
  const { year } = parseIsoDate(iso)
  return `${formatDayMonth(iso)}.${year}`
}

export function formatScore(score: number): string {
  return score.toFixed(2)
}

// U+2212 rather than a hyphen, so a fall is as wide as a rise.
function formatMove(move: number): string {
  const sign = move === 0 ? '±' : move < 0 ? '−' : '+'
  return `${sign}${Math.abs(move).toFixed(2)}`
}

// Scores are read with two decimals, and so is the difference of two.
function difference(from: number, to: number): number {
  return Math.round((to - from) * 100) / 100
}

/** One date the history carries: what can be picked on the graph. */
export type ScoreHistoryDay = {
  date: string
  /** The score the line first reaches: the one what aired that day carries. Null when nothing aired. */
  held: number | null
  /** The score the day ended at. */
  score: number
  /** How far the day moved the score; null when it never moved. */
  move: number | null
  /** The episodes that aired; null on a series' history. */
  airing: ScoreHistoryAiringDto | null
  /** The main-line entries marked on it; none on an anime's history. */
  markers: ScoreHistoryMarkerDto[]
}

/**
 * Every date the history carries, oldest first: its points and what aired.
 * A date without a point ended where the one before did, even if an episode on
 * it carries another score: the score can move and come back within a day.
 * Before the first date there is no score to move from, so that day's move
 * counts from where its line begins.
 */
export function historyDays({ points, airings, markers }: ScoreHistoryDto): ScoreHistoryDay[] {
  const scores = new Map(points.map((point) => [point.date, point.score]))
  const airingOn = new Map(airings.map((airing) => [airing.date, airing]))
  const dates = [...new Set([...points, ...airings, ...markers].map((entry) => entry.date))].sort()

  let before: number | null = null
  return dates.map((date) => {
    const airing = airingOn.get(date) ?? null
    const marked = markers.filter((marker) => marker.date === date)
    const held = airing?.score ?? marked[0]?.score ?? null
    const from: number = before ?? held ?? scores.get(date) ?? 0
    const score = scores.get(date) ?? from
    before = score
    const moved = score !== from || (held !== null && held !== from)
    return { date, held, score, move: moved ? difference(from, score) : null, airing, markers: marked }
  })
}

/** The line above the graph: a picked day, or the whole history while none is. */
type ScoreHistoryReadout = {
  score: string
  move: string | null
  /** What aired, each on its own: an anime's episodes, or every season of the date. */
  aired: string[]
  date: string
}

function episodeNumbers({ first, last }: ScoreHistoryAiringDto): string {
  return last > first ? `${first}-${last}` : `${first}`
}

export function dayReadout(day: ScoreHistoryDay): ScoreHistoryReadout {
  const { airing, markers } = day
  const aired = markers.map(
    (marker) => `${wasOnAir(marker) ? 'On air' : 'Premiere'}: ${pickDisplayTitle(marker.title, marker.englishTitle)}`,
  )
  if (airing !== null) aired.unshift(`${airing.last > airing.first ? 'Episodes' : 'Episode'} ${episodeNumbers(airing)}`)
  return {
    score: formatScore(day.score),
    move: day.move === null ? null : formatMove(day.move),
    aired,
    date: formatFullDate(day.date),
  }
}

/** What stands there while no day is picked: the last score, and the move since the first. */
export function restReadout(days: ScoreHistoryDay[]): ScoreHistoryReadout {
  const first = days[0]
  const last = days[days.length - 1]
  return {
    score: formatScore(last.score),
    move: formatMove(difference(first.score, last.score)),
    aired: [],
    date: `since ${formatFullDate(first.date)}`,
  }
}

/** The readout as one string, for a screen reader. */
export function readoutText({ score, move, aired, date }: ScoreHistoryReadout): string {
  return [score, move, ...aired, date].filter((part) => part !== null).join(', ')
}

/** What the graph is called: where the history starts and where it stands. */
export function describeHistory(days: ScoreHistoryDay[]): string {
  const standing = ({ date, score }: ScoreHistoryDay) => `${formatScore(score)} on ${formatFullDate(date)}`
  return `Score history: ${standing(days[0])} to ${standing(days[days.length - 1])}`
}

/** Whether an entry was on air when the line began, so stands on the line's first date and not on its own. */
function wasOnAir(marker: ScoreHistoryMarkerDto): boolean {
  return marker.airedFrom < marker.date
}

/** The line under the title in a picture's caption: "Movie · 16.10.2026", "TV · started 03.10.2026". */
export function captionDetails(marker: ScoreHistoryMarkerDto): string {
  return `${mediaTypeLabel(marker.mediaType)} · ${wasOnAir(marker) ? 'started ' : ''}${formatFullDate(marker.airedFrom)}`
}

// The sizes the graph is drawn at, in px (design.md D9). Positions are counted
// from the plot's top left corner, y downwards.

/** The plot and the margins around it: the scale on the left, year marks above, the dates below. */
export const PLOT = { height: 200, left: 38, right: 2, top: 20, dateRow: 24, inset: 15 }
/** An episode's point: a ring, stretched into a pill by longer text. `edge` is centred on its outline. */
export const EPISODE = { height: 22, edge: 2 }
/** A graph with no pictures under it, its margins included: the room kept while a history loads. */
export const GRAPH_HEIGHT = PLOT.top + PLOT.height + PLOT.dateRow
export const SMALL_DOT_SIZE = 6
export const END_DOT_SIZE = 10
export const SEASON_RING_SIZE = 12
/** A season's picture, in rows from `top` below the axis. */
export const PICTURE = { width: 44, height: 62, top: 30, rowPitch: 70, gap: 6 }
/** A picture's caption, `gap` beside it. */
export const CAPTION = { gap: 10, minWidth: 104, maxWidth: 220 }

// Text at the graph's 11px and, in a point, 11.5px.
const DATE_LABEL_WIDTH = 31
const YEAR_LABEL = { width: 28, offset: 5 }
const EPISODE_CHARACTER_WIDTH = 7
const EPISODE_TEXT_PADDING = 12
// The details of a caption, at 12px: never less than they take, whatever the type.
const DETAILS_CHARACTER_WIDTH = 5.4
const DETAILS_TEXT_PADDING = 20

// The room kept clear (design.md D10).
const DATE_GAP = 9
const EPISODE_GAP = 4
// Both to a small dot's centre: from a numbered point's outline, and from the
// episode before. Where episodes stand closer than that, none is a dot.
const SMALL_DOT_TO_NUMBER = 6
const SMALL_DOT_TO_EPISODE = 9
const CAPTION_CLEARANCE = 12
const LEADER_TO_DATE = 2

// Weekly dates often land exactly as far apart as they have to: 13 weeks on a
// desktop's plot are 40px each. A division can leave such a pair a hair short, and
// one label in an even row would go missing.
const ROUNDING = 1e-6

function isApart(a: number, b: number, distance: number): boolean {
  return Math.abs(a - b) >= distance - ROUNDING
}

const MIN_PLOT_WIDTH = 60

/** The plot's width in a box this wide. */
export function plotWidthIn(boxWidth: number): number {
  return Math.max(boxWidth - PLOT.left - PLOT.right, MIN_PLOT_WIDTH)
}

type Position = { x: number; y: number }

type Scale = (value: number) => number

/**
 * The horizontal scale: proportional to time, from the first date to the last,
 * so the axis ends where the history does and a month of silence looks longer
 * than a day. It keeps clear of both edges, which leaves room for a point there.
 * A history of one day has no span to be proportional to and sits in the middle.
 */
function timeScale(startDay: number, endDay: number, width: number): Scale {
  const span = endDay - startDay
  return (day) => (span <= 0 ? width / 2 : PLOT.inset + ((day - startDay) / span) * (width - 2 * PLOT.inset))
}

// A move of 0.01 must not fill the graph and look like a collapse, so the
// vertical axis never spans less than this.
const MIN_SCORE_SPAN = 0.2

// Breathing room above and below the scores, as a fraction of the range.
const SCORE_PADDING = 0.1

type ScoreScale = {
  min: number
  max: number
  /** Top of the plot is `max`. */
  y: Scale
}

/** The vertical scale: around the scores rather than from zero, never narrower than MIN_SCORE_SPAN. */
function scoreScale(scores: number[], height: number): ScoreScale {
  let min = Math.min(...scores)
  let max = Math.max(...scores)
  if (max - min < MIN_SCORE_SPAN) {
    const middle = (min + max) / 2
    min = middle - MIN_SCORE_SPAN / 2
    max = middle + MIN_SCORE_SPAN / 2
  }
  const padding = (max - min) * SCORE_PADDING
  min -= padding
  max += padding
  return { min, max, y: (score) => height - ((score - min) / (max - min)) * height }
}

const TICK_STEPS = [0.05, 0.1, 0.2, 0.5, 1, 2]
const MIN_TICKS = 3
const MAX_TICKS = 5

function ticksAt(min: number, max: number, step: number): number[] {
  // Multiples of the step counted as integers, so 0.05 steps never drift.
  const first = Math.ceil(min / step - 1e-9)
  const last = Math.floor(max / step + 1e-9)
  const ticks: number[] = []
  for (let k = first; k <= last; k++) {
    const value = Math.round(k * step * 100) / 100
    if (value >= 0 && value <= 10) ticks.push(value)
  }
  return ticks
}

/**
 * The gridline values: the smallest of 0.05, 0.1, 0.2, 0.5 or 1 that leaves
 * three to five of them in the range. The final 2 is only a safety for a range
 * spanning most of the scale, which scores seldom do.
 */
function chooseTicks(min: number, max: number): number[] {
  let best: number[] = []
  for (const step of TICK_STEPS) {
    const ticks = ticksAt(min, max, step)
    if (ticks.length <= MAX_TICKS && ticks.length >= MIN_TICKS) return ticks
    if (ticks.length <= MAX_TICKS && ticks.length > best.length) best = ticks
  }
  return best
}

/**
 * Which date labels to draw: the indices of `xs` (left to right) kept so no two
 * labels touch. The first and last always stay, and the others are taken
 * greedily from the left, which keeps as many as can fit.
 */
function thinLabels(xs: number[], labelWidth: number, gap: number): number[] {
  const count = xs.length
  if (count <= 1) return count === 0 ? [] : [0]

  const needed = labelWidth + gap
  const kept = [0]
  for (let i = 1; i < count - 1; i++) {
    if (isApart(xs[i], xs[kept[kept.length - 1]], needed) && isApart(xs[count - 1], xs[i], needed)) kept.push(i)
  }
  kept.push(count - 1)
  return kept
}

type YearMark = {
  year: number
  /** 1 January, as a day number. */
  day: number
}

/**
 * One mark for each year after the first that holds one of the dates, where that
 * year begins. That always falls inside the axis, because one of its dates
 * follows it. The first year is read beside the score above the graph. `dates`
 * need not be sorted.
 */
function yearMarks(dates: string[]): YearMark[] {
  const years = [...new Set(dates.map((date) => parseIsoDate(date).year))].sort((a, b) => a - b)
  return years.slice(1).map((year) => ({ year, day: civilDay(year, 1, 1) }))
}

type YearLabel = {
  year: number
  /** Where the year's line crosses the graph. */
  x: number
  labelX: number
  /** `start` writes the year to the right of its line, `end` to the left. */
  anchor: 'start' | 'end'
}

/** Each year stands to the right of its line, or to the left where it began too near the graph's end. */
function placeYears(dates: string[], x: Scale, plotWidth: number): YearLabel[] {
  return yearMarks(dates).map(({ year, day }) => {
    const at = x(day)
    const fits = at + YEAR_LABEL.offset + YEAR_LABEL.width <= plotWidth + PLOT.right
    return { year, x: at, labelX: at + (fits ? YEAR_LABEL.offset : -YEAR_LABEL.offset), anchor: fits ? 'start' : 'end' }
  })
}

type EpisodePoint = Position & {
  date: string
  /** What is written in it; null for a small dot. */
  label: string | null
  width: number
}

/**
 * The episodes' points. The last keeps its number, then from left to right every
 * one that stays clear of those before it, so the first does too unless it stands
 * right beside the last. The first numbered one says that these are episodes. An
 * episode without a number is a small dot where there is room for one and left
 * out where there is not. A pill that would pass the graph's edge moves inwards.
 */
function placeEpisodes(days: (ScoreHistoryDay & Position)[], plotWidth: number): EpisodePoint[] {
  const aired = days.flatMap(({ date, x, y, airing }) => (airing === null ? [] : [{ date, x, y, airing }]))
  if (aired.length === 0) return []

  const numbered = ({ date, x, y, airing }: (typeof aired)[number], isFirst: boolean) => {
    const label = isFirst ? formatEpisodeRange(airing.first, airing.last) : episodeNumbers(airing)
    const width = label.length <= 2 ? EPISODE.height : label.length * EPISODE_CHARACTER_WIDTH + EPISODE_TEXT_PADDING
    const leftmost = width / 2 - 4
    const rightmost = plotWidth + PLOT.right - width / 2
    return { date, x: Math.min(Math.max(x, leftmost), rightmost), y, label, width }
  }

  const last = aired[aired.length - 1]
  let end = numbered(last, false)
  const kept: EpisodePoint[] = []
  for (const episode of aired.slice(0, -1)) {
    const point = numbered(episode, kept.length === 0)
    const isClear = [...kept, end].every((other) => isApart(point.x, other.x, (point.width + other.width) / 2 + EPISODE_GAP))
    if (isClear) kept.push(point)
  }
  if (kept.length === 0) end = numbered(last, true)
  kept.push(end)

  const dots = aired
    .filter(({ x }, index) => index === 0 || isApart(x, aired[index - 1].x, SMALL_DOT_TO_EPISODE))
    .filter(({ x }) => kept.every((point) => isApart(x, point.x, point.width / 2 + SMALL_DOT_TO_NUMBER)))
    .map(({ date, x, y }) => ({ date, x, y, label: null, width: SMALL_DOT_SIZE }))
  return [...dots, ...kept]
}

/** Whether an episode's point, its edge included, reaches the dot at the line's end. */
function coversEnd(point: EpisodePoint, end: Position): boolean {
  const dx = Math.max(Math.abs(end.x - point.x) - (point.width - EPISODE.height) / 2, 0)
  return Math.hypot(dx, end.y - point.y) < (EPISODE.height + EPISODE.edge + END_DOT_SIZE) / 2
}

type RailPlacement = {
  /** The picture's left edge, within the plot. */
  left: number
  /** 0 is the row nearest the axis. */
  row: number
}

/**
 * Where each marker's picture goes in the rail below the graph. A picture stays
 * under its own date, moved sideways only as far as needed to stay inside the
 * plot. Markers are taken left to right, each into the first row where it clears
 * the previous picture, or into a new row below, so no two pictures overlap
 * however many there are and two on one date stack. `xs` is each marker's date
 * position, and the result follows the same order.
 */
function placeRail(xs: number[], plotWidth: number, boxWidth: number, gap: number): RailPlacement[] {
  const order = xs.map((_, index) => index).sort((a, b) => xs[a] - xs[b] || a - b)
  const rowRight: number[] = []
  const placements: RailPlacement[] = new Array(xs.length)

  for (const index of order) {
    const left = Math.min(Math.max(xs[index] - boxWidth / 2, 0), Math.max(plotWidth - boxWidth, 0))
    let row = rowRight.findIndex((right) => left >= right + gap - ROUNDING)
    if (row === -1) row = rowRight.length
    rowRight[row] = left + boxWidth
    placements[index] = { left, row }
  }
  return placements
}

type Caption = {
  side: 'right' | 'left'
  /** The most its text can take. */
  width: number
}

/**
 * How many lines a caption's title can take. Where the details below it need two
 * themselves, one is left, so the caption is never taller than its picture.
 */
function titleLines(marker: ScoreHistoryMarkerDto, { width }: Caption): number {
  return captionDetails(marker).length * DETAILS_CHARACTER_WIDTH + DETAILS_TEXT_PADDING <= width ? 2 : 1
}

/**
 * Which side of its picture each caption stands on, and how wide it can be: the
 * right first, then the left, or null where neither has the room. The plot's
 * edges, the pictures and captions in its row and the lines running down past
 * them to deeper rows (at `x`) all block it.
 */
function placeCaptions(pictures: (RailPlacement & { x: number })[], plotWidth: number): (Caption | null)[] {
  const taken = pictures.map(({ left, row }) => ({ row, from: left, to: left + PICTURE.width }))

  return pictures.map(({ left, row }) => {
    const walls = [
      ...taken.filter((span) => span.row === row),
      ...pictures.filter((other) => other.row > row).map(({ x }) => ({ from: x, to: x })),
    ]
    const right = left + PICTURE.width
    const wallsRight = walls.filter((wall) => wall.from >= right).map((wall) => wall.from - CAPTION_CLEARANCE)
    const wallsLeft = walls.filter((wall) => wall.to <= left).map((wall) => wall.to + CAPTION_CLEARANCE)
    const startRight = right + CAPTION.gap
    const endLeft = left - CAPTION.gap
    const roomRight = Math.min(plotWidth, ...wallsRight) - startRight
    const roomLeft = endLeft - Math.max(0, ...wallsLeft)

    const side = roomRight >= CAPTION.minWidth ? 'right' : roomLeft >= CAPTION.minWidth ? 'left' : null
    if (side === null) return null
    const width = Math.min(side === 'right' ? roomRight : roomLeft, CAPTION.maxWidth)
    const from = side === 'right' ? startRight : endLeft - width
    taken.push({ row, from, to: from + width })
    return { side, width }
  })
}

/** A season's point on the line, one for each marked date. */
type SeasonPoint = Position & {
  date: string
  /** The stretches of the line down to its lowest picture, broken where a date is written. */
  leader: { from: number; to: number }[]
}

type SeasonPicture = {
  marker: ScoreHistoryMarkerDto
  left: number
  top: number
  caption: (Caption & { titleLines: number }) | null
}

type DateLabel = { date: string; x: number }

function placeSeasons(days: (ScoreHistoryDay & Position)[], dates: DateLabel[], plotWidth: number) {
  const marked = days.flatMap(({ x, markers }) => markers.map((marker) => ({ marker, x })))
  const rail = placeRail(
    marked.map(({ x }) => x),
    plotWidth,
    PICTURE.width,
    PICTURE.gap,
  ).map((placement, index) => ({ ...placement, x: marked[index].x }))
  const captions = placeCaptions(rail, plotWidth)
  const topOf = (row: number) => PLOT.height + PICTURE.top + row * PICTURE.rowPitch

  const pictures: SeasonPicture[] = marked.map(({ marker }, index) => {
    const caption = captions[index]
    return {
      marker,
      left: rail[index].left,
      top: topOf(rail[index].row),
      caption: caption && { ...caption, titleLines: titleLines(marker, caption) },
    }
  })

  const seasons: SeasonPoint[] = days
    .filter(({ markers }) => markers.length > 0)
    .map(({ date, x, y }) => {
      const row = Math.max(...rail.filter((_, index) => marked[index].marker.date === date).map((placement) => placement.row))
      const bottom = topOf(row) - 2
      const isWrittenOver = dates.some((label) => Math.abs(label.x - x) < DATE_LABEL_WIDTH / 2 + LEADER_TO_DATE)
      if (!isWrittenOver) return { date, x, y, leader: [{ from: y, to: bottom }] }
      const belowDate = row === 0 ? [] : [{ from: PLOT.height + PLOT.dateRow - 1, to: bottom }]
      return { date, x, y, leader: [{ from: y, to: PLOT.height + 4 }, ...belowDate] }
    })

  const rows = rail.reduce((count, { row }) => Math.max(count, row + 1), 0)
  return { seasons, pictures, bottom: rows === 0 ? PLOT.height + PLOT.dateRow : topOf(rows) }
}

type ScoreHistoryLayout = {
  /** From the top of the margin above the plot to below the lowest picture. */
  height: number
  ticks: { value: number; y: number }[]
  years: YearLabel[]
  line: Position[]
  /** Where each day ends on the line, in the order of the days given. */
  days: Position[]
  /** The dot at the line's end; null where the last episode's point covers it. */
  end: Position | null
  episodes: EpisodePoint[]
  seasons: SeasonPoint[]
  pictures: SeasonPicture[]
  dates: DateLabel[]
}

/**
 * Everything the graph draws, for a history of at least one day. On a day when
 * something aired the line first reaches the score that carries, and what aired
 * stands there, so what the score did next visibly starts at it (design.md D2).
 */
export function layoutHistory(days: ScoreHistoryDay[], plotWidth: number): ScoreHistoryLayout {
  const dayNumbers = days.map((day) => dayNumber(day.date))
  const x = timeScale(dayNumbers[0], dayNumbers[dayNumbers.length - 1], plotWidth)
  const { min, max, y } = scoreScale(
    days.flatMap(({ held, score }) => (held === null ? [score] : [held, score])),
    PLOT.height,
  )

  const placed = days.map((day, index) => ({ ...day, x: x(dayNumbers[index]), y: y(day.held ?? day.score) }))
  const line = placed.flatMap(({ held, score, ...at }) =>
    held === null || held === score ? [{ x: at.x, y: at.y }] : [{ x: at.x, y: at.y }, { x: at.x, y: y(score) }],
  )

  const hasAired = days.some((day) => day.held !== null)
  const datable = placed.filter((day, index) => !hasAired || day.held !== null || index === 0 || index === placed.length - 1)
  const dates = thinLabels(
    datable.map((day) => day.x),
    DATE_LABEL_WIDTH,
    DATE_GAP,
  ).map((index) => ({ date: datable[index].date, x: datable[index].x }))

  const episodes = placeEpisodes(placed, plotWidth)
  const { seasons, pictures, bottom } = placeSeasons(placed, dates, plotWidth)
  const end = line[line.length - 1]

  return {
    height: PLOT.top + bottom,
    ticks: chooseTicks(min, max).map((value) => ({ value, y: y(value) })),
    years: placeYears(
      days.map((day) => day.date),
      x,
      plotWidth,
    ),
    line,
    days: placed.map((day) => ({ x: day.x, y: y(day.score) })),
    end: episodes.some((point) => coversEnd(point, end)) ? null : end,
    episodes,
    seasons,
    pictures,
    dates,
  }
}

/** The index of the entry of `xs` nearest `x`: the day a pointer picks. */
export function nearestIndex(xs: number[], x: number): number {
  let best = 0
  for (let i = 1; i < xs.length; i++) {
    if (Math.abs(xs[i] - x) < Math.abs(xs[best] - x)) best = i
  }
  return best
}

export function linePath(line: Position[]): string {
  return line.map(({ x, y }, index) => `${index === 0 ? 'M' : 'L'}${x.toFixed(2)},${y.toFixed(2)}`).join(' ')
}

/** The shape between the line and the axis, for the fill under it. */
export function areaPath(line: Position[]): string {
  if (line.length === 0) return ''
  const [start, end] = [line[0], line[line.length - 1]].map(({ x }) => x.toFixed(2))
  return `${linePath(line)} L${end},${PLOT.height} L${start},${PLOT.height} Z`
}
