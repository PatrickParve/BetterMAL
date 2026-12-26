import type { WrappedStoryDto } from '../../../../api/types.ts'
import { ISO_WEEKDAY_NAMES, isoWeekdayOf, SHORT_MONTHS } from '../../../../utils/anime.ts'
import type { Calendar } from '../../../engine/space.ts'
import { Words, WorldWords } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import { cloud, FROM_RIGHT, type Scene } from '../scene.ts'
import { count, counted, dotted, spoken } from '../words.ts'

// 5, script 510-542: a calendar of stars, a column for each week, from the first watching day to the
// last.

const DAY = 86_400_000
// The middle of the script's calendar, and how far its days stand apart.
const MIDDLE = { x: 0, y: -54 }
const APART = 62
// A month's name with some air, 24 px high.
const NAME = 84

// Where every day stands (design.md D4): the weeks close up to fit into 1,500 px, the weekdays only
// down to 40.
export function calendar(from: string, to: string) {
  const days = Array.from({ length: (Date.parse(to) - Date.parse(from)) / DAY + 1 }, (_, i) => new Date(Date.parse(from) + i * DAY).toISOString().slice(0, 10))
  const before = isoWeekdayOf(from) - 1
  const weeks = Math.ceil((before + days.length) / 7)
  const across = Math.min(APART, 1500 / weeks)
  const down = Math.max(40, across)
  const columnX = (column: number) => MIDDLE.x + (column - (weeks - 1) / 2) * across
  const rowY = (row: number) => MIDDLE.y + (row - 3) * down
  const at = days.map((day, i) => {
    const [column, row] = [Math.floor((before + i) / 7), (before + i) % 7]
    // They light up from the first to the last within 2.4 s.
    return { day, column, x: columnX(column), y: rowY(row), t: 1.7 + (2.4 * i) / Math.max(1, days.length - 1) }
  })
  // A month is named over its first day, unless the next one's name would touch it.
  const firsts = at.filter(({ day }, i) => i === 0 || day.endsWith('-01'))
  const named = firsts.filter(({ x }, i) => i === firsts.length - 1 || firsts[i + 1].x - x >= NAME)
  return { at, named, left: columnX(0), rowY }
}

export function days(story: WrappedStoryDto): Scene | null {
  const watched = story.watchingDays
  const [first, last] = [watched?.days[0], watched?.days.at(-1)]
  if (!watched || !first || !last) return null
  const { at, named, left, rowY } = calendar(first.date, last.date)
  const episodes = new Map(watched.days.map((day) => [day.date, day.episodes]))
  const flagOf = (day: string) => (day === story.busiestDay?.date ? 2 : isoWeekdayOf(day) === watched.isoWeekday ? 1 : 0)
  const view = new View([
    { t: 1.6, at: [Math.min(0, left + 153), -60, -700] },
    { t: 4.6, at: [0, 86, 0] },
  ])
  const total = counted(watched.count, 'day')
  const pace = [counted(watched.episodes, 'episode'), `${count(watched.perDay)} a day`]
  const best = [`${ISO_WEEKDAY_NAMES[watched.isoWeekday - 1]}s`, counted(watched.weekdayEpisodes, 'episode')]
  return {
    key: 'days',
    name: 'Watching days',
    view,
    ready: 5.2,
    sky: 0.4,
    spoken: spoken(`Days you watched anime: ${total}`, pace.join(', '), best.join(': ')),
    nebulae: [cloud('t', 2400, -1200, -12000, 15000, 0.55), cloud('v', -3800, 1600, -17000, 15000, 0.35)],
    calendar: { pts: at.map(({ day, x, y, t }): Calendar['pts'][number] => [x, y, 0, episodes.get(day) ?? 0, t, flagOf(day)]), sun: 4.2, bus: 4.6 },
    World: (
      <>
        {ISO_WEEKDAY_NAMES.map((name, row) => (
          <WorldWords
            key={name}
            className={`lbl ${row === watched.isoWeekday - 1 ? 'ver' : 'dim'}`}
            at={view.worldWords({ x: left - 66, y: rowY(row), z: 0, size: 24 }, { t: 1.5 + 0.04 * row })}
          >
            {name[0]}
          </WorldWords>
        ))}
        {named.map(({ day, x, t }) => (
          <WorldWords key={day} className="lbl dim" at={view.worldWords({ x, y: rowY(0) - 70, z: 0, size: 24 }, { t })}>
            {SHORT_MONTHS[Number(day.slice(5, 7)) - 1]}
          </WorldWords>
        ))}
      </>
    ),
    Type: (
      <>
        <Words className="kick sx" at={view.words({ sx: 198, sy: 622 }, { t: 3.5 })}>
          Days you watched anime
        </Words>
        <Words className="dsp" at={view.words({ sx: 190, sy: 662, size: 180 }, { t: 3.7 })}>
          {total}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 198, sy: 850, size: 52 }, { t: 4 })}>
          {dotted(...pace)}
        </Words>
        <Words className="lbl ver" at={view.words({ sx: 1706, sy: 650, size: 18 }, { t: 4.3 }, FROM_RIGHT)}>
          {dotted(...best)}
        </Words>
      </>
    ),
  }
}
