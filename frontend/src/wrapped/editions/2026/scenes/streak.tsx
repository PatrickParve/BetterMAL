import type { WrappedStoryDto } from '../../../../api/types.ts'
import { formatDayRange } from '../../../../utils/anime.ts'
import type { Comet } from '../../../engine/space.ts'
import { DISPLAY, DISPLAY_ITALIC, LABEL, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, Words, WorldWords } from '../../../pieces/pieces.tsx'
import { CARD_HEIGHT, View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, FROM_RIGHT, widthOf, type Scene } from '../scene.ts'
import { counted, dayAndMonth, spoken, titleOf } from '../words.ts'

// 7, script 572-604: a comet with a bead for every day of the streak, from far off up to the viewer.

const PICTURES = [
  { sx: 345, sy: 690, sw: 285, z: -150, t: 6.6 },
  { sx: 585, sy: 770, sw: 225, z: -640, t: 6.9 },
  { sx: 128, sy: 790, sw: 215, z: -520, t: 7.2 },
]
// The comet's way on the screen: a curve from the first point to the last, drawn to the second.
const [FROM, OVER, TO] = [
  [790, 700],
  [1240, 770],
  [1730, 300],
]
const onCurve = (u: number) => {
  const [sx, sy] = [0, 1].map((axis) => (1 - u) ** 2 * FROM[axis] + 2 * (1 - u) * u * OVER[axis] + u ** 2 * TO[axis])
  return { sx, sy, z: -2400 + 2250 * u }
}

interface Box {
  left: number
  top: number
  right: number
  bottom: number
}
const box = (left: number, top: number, width: number, height: number): Box => ({ left, top, right: left + width, bottom: top + height })
const touch = (a: Box, b: Box, air = 12) => a.left < b.right + air && b.left < a.right + air && a.top < b.bottom + air && b.top < a.bottom + air

// Where the words about a bead stand (design.md D4): left above it, right above, left below or right
// below, close or further off, and there the first place that nothing else has.
export function beside(bead: { sx: number; sy: number }, width: number, height: number, taken: readonly Box[]): Box {
  const places = [36, 64, 100].flatMap((away) =>
    [bead.sy - 46 - height, bead.sy + 46].flatMap((top) => [box(bead.sx - away - width, top, width, height), box(bead.sx + away, top, width, height)]),
  )
  const inside = places.filter(({ left, top, right, bottom }) => left >= 44 && top >= 44 && right <= 1876 && bottom <= 1000)
  return inside.find((place) => !taken.some((one) => touch(place, one))) ?? inside[0] ?? places[0]
}

export function streak(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!story.streak) return null
  const { start, end, episodes, days, binge } = story.streak
  const view = new View([
    { t: 1.6, at: [-520, 140, -1900] },
    { t: 5.2, at: [-260, 70, -900] },
    { t: 8.6, at: [0, 0, 0] },
  ])
  const beads = days.map((day, i) => ({ ...day, ...onCurve(i / Math.max(1, days.length - 1)) }))
  const last = beads[beads.length - 1]
  const comet: Comet = {
    pts: beads.map(({ date, episodes: watched, sx, sy, z }) => {
      const { x, y } = view.spot(sx, sy, z)
      return [x, y, z, watched, date === binge?.date ? 1 : 0]
    }),
    t0: 1.7,
    t1: 7.7,
  }

  const long = `${counted(days.length, 'day')} in a row`
  const range = formatDayRange(start, end)
  const total = counted(episodes, 'episode')
  const pictures = cast.streak.map((placed, i) => ({ ...placed, ...PICTURES[i] }))
  const lastDate = fitText(dayAndMonth(end), { width: 128, height: 30, size: 24, smallest: 14, leading: 1.2 }, LABEL)

  // ---- the day of the biggest binge, named beside its bead
  const hot = beads.find(({ date }) => date === binge?.date)
  const binged = binge && cast.byId.get(binge.animeId)
  const about = hot && binge && binged ? { hot, note: `${dayAndMonth(binge.date)} · ${counted(binge.episodes, 'episode')} of`, name: titleOf(binged) } : null
  const caption = about && {
    ...about,
    title: fitText(about.name, { width: 460, height: 84, size: 30, smallest: 20, leading: 0.92 }, DISPLAY_ITALIC),
    noteWide: widthOf(about.note, 15, LABEL),
  }
  const firstWide = widthOf(dayAndMonth(start), 22, LABEL)
  const taken = [
    box(120, 86, Math.max(widthOf(long, 150, DISPLAY), widthOf(range, 19, LABEL)), 300),
    ...pictures.map(({ sx, sy, sw }) => box(sx - sw / 2, sy - (sw * CARD_HEIGHT) / 2, sw, sw * CARD_HEIGHT)),
    box(FROM[0] - firstWide / 2, FROM[1] + 30, firstWide, 27),
    box(TO[0] + 36, TO[1] - 18, lastDate.width, 29),
    // The comet, bead by bead and between them.
    ...beads.flatMap((bead, i) => {
      const next = beads[i + 1] ?? bead
      const parts = Math.ceil(40 / beads.length)
      return Array.from({ length: parts }, (_, k) => box(bead.sx + ((next.sx - bead.sx) * k) / parts, bead.sy + ((next.sy - bead.sy) * k) / parts, 0, 0))
    }),
  ]
  const place = caption && beside(caption.hot, Math.max(caption.noteWide, caption.title.width), 26 + caption.title.height, taken)
  const toTheLeft = caption && place && place.right < caption.hot.sx
  const [anchor, edge] = toTheLeft ? [FROM_RIGHT, place.right] : [undefined, place?.left ?? 0]

  return {
    key: 'streak',
    name: 'Longest streak',
    view,
    ready: 9.2,
    sky: 0.6,
    spoken: spoken(`Your longest streak: ${long}`, range, total, about ? `${about.note} ${about.name}`.replace(' · ', ': ') : ''),
    figure: ['Longest streak', counted(days.length, 'day')],
    nebulae: [cloud('v', 2600, -1600, -11000, 15000, 0.75)],
    comet,
    World: (
      <>
        <WorldWords className="lbl" at={view.worldWords({ sx: FROM[0], sy: FROM[1] + 30, z: beads[0].z, size: 22 }, { t: 1.8 }, { ay: '0' })}>
          {dayAndMonth(start)}
        </WorldWords>
        <WorldWords className="lbl" at={view.worldWords({ sx: last.sx + 36, sy: last.sy - 4, z: last.z, size: lastDate.size }, { t: 7.8 }, { ax: '0' })}>
          {dayAndMonth(end)}
        </WorldWords>
        {pictures.map(({ anime, picture, t, ...at }) => (
          <Card key={anime.animeId} at={view.card(at, { t, dz: 1000 })} picture={picture} title={titleOf(anime)} />
        ))}
      </>
    ),
    Type: (
      <>
        {caption && place && (
          <>
            <Pool
              at={view.pool(
                { sx: (place.left + place.right) / 2, sy: (place.top + place.bottom) / 2, w: place.right - place.left + 200, h: place.bottom - place.top + 130 },
                { t: 6, o: 0.85 },
              )}
            />
            <Words className="lbl ver" at={view.words({ sx: edge, sy: place.top, size: 15 }, { t: 6.2 }, anchor)}>
              {caption.note}
            </Words>
            <Words
              className={`dsp it${toTheLeft ? ' end' : ''}`}
              at={view.words({ sx: edge, sy: place.top + 26, size: caption.title.size, leading: 0.92 }, { t: 6.35 }, anchor)}
              lines={caption.title.lines}
            />
          </>
        )}
        <Words className="kick sx" at={view.words({ sx: 124, sy: 86 }, { t: 7.4 })}>
          Your longest streak
        </Words>
        <Words className="dsp" at={view.words({ sx: 120, sy: 124, size: 150 }, { t: 7.6 })}>
          {long}
        </Words>
        <Words className="lbl" at={view.words({ sx: 130, sy: 296, size: 19 }, { t: 8 })}>
          {range}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 128, sy: 330, size: 56 }, { t: 8.2 })}>
          {total}
        </Words>
      </>
    ),
  }
}
