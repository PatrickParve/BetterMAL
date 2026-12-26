import type { WrappedStoryDto } from '../../../../api/types.ts'
import { P } from '../../../engine/curves.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { counted, spoken, titleOf } from '../words.ts'

// 9, script 643-664: the studio's anime come in from every side, hang across the view and then gather
// beside the words.

// Where each hangs, the first one largest in the middle, and from where it comes.
const SCATTERED = [
  { sx: 960, sy: 520, sw: 235, z: -100, off: [0, 0], dz: -1500 },
  { sx: 430, sy: 290, sw: 190, z: -420, off: [-1700, -1200], dz: 600 },
  { sx: 1500, sy: 280, sw: 200, z: -320, off: [1700, -1200], dz: 600 },
  { sx: 240, sy: 760, sw: 180, z: -600, off: [-2200, 100], dz: 400 },
  { sx: 1690, sy: 770, sw: 185, z: -520, off: [2200, 200], dz: 400 },
  { sx: 700, sy: 870, sw: 170, z: -720, off: [-200, 1500], dz: 500 },
  { sx: 1250, sy: 880, sw: 170, z: -660, off: [900, 1500], dz: 500 },
  { sx: 1170, sy: 160, sw: 160, z: -900, off: [300, -300], dz: 2400 },
  { sx: 720, sy: 150, sw: 150, z: -1000, off: [0, -1700], dz: 500 },
  { sx: 1830, sy: 480, sw: 160, z: -820, off: [1300, 0], dz: -1100 },
  { sx: 110, sy: 400, sw: 160, z: -860, off: [-1300, 0], dz: -1100 },
]
// In which row each gathers (design.md D4), by how many there are: the top one, the middle or the
// bottom. The script has the last line of these.
const ROWS = ['m', 'mm', 'mmm', 'tbbt', 'mttbb', 'tbbttb', 'mttmbbm', 'mttmbbbt', 'mttmbbbtm', 'mttmbbbtmm', 'mttmbbbttbm']
// Their middle and the room they take, and where the script's three rows stand in it.
const MIDDLE = { sx: 466, sy: 545 }
const ROOM = { w: 772, h: 895 }
const THREE = { t: 236, m: 545, b: 860 }
const GAP = 24
const HIGH = 1.4113

// Where each stands once they have gathered, and how much larger. In every row the widest is nearest
// to the words.
export function gather(count: number): { sx: number; sy: number; size: number }[] {
  const rows = ['t', 'm', 'b'].flatMap((name) => {
    const cards = [...ROWS[count - 1]].flatMap((row, i) => (row === name ? [{ i, sw: SCATTERED[i].sw }] : [])).sort((a, b) => a.sw - b.sw)
    if (cards.length === 0) return []
    return [{ name: name as keyof typeof THREE, cards, w: cards.reduce((sum, { sw }) => sum + sw + GAP, -GAP), h: Math.max(...cards.map(({ sw }) => sw)) * HIGH }]
  })
  const high = rows.reduce((sum, { h }) => sum + h + GAP, -GAP)
  const size = rows.length === 3 ? 1 : Math.min(1.5, ROOM.w / Math.max(...rows.map(({ w }) => w)), ROOM.h / high)
  const places: { sx: number; sy: number; size: number }[] = []
  let top = MIDDLE.sy - (high * size) / 2
  for (const { name, cards, w, h } of rows) {
    const sy = rows.length === 3 ? THREE[name] : top + (h * size) / 2
    let left = MIDDLE.sx - (w * size) / 2
    for (const { i, sw } of cards) {
      places[i] = { sx: left + (sw * size) / 2, sy, size }
      left += (sw + GAP) * size
    }
    top += (h + GAP) * size
  }
  return places
}

export function studio(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!story.studio || cast.studio.length === 0) return null
  const { name, count } = story.studio
  // The script starts 700 px above the cards, which then hang in the lower half until they leave
  // (design.md D14).
  const view = new View([
    { t: 1.6, at: [0, -60, 700] },
    { t: 7.4, at: [0, 0, 0] },
  ])
  const places = gather(cast.studio.length)
  const title = fitText(name, { width: 880, height: 280, size: 150, smallest: 80, leading: 140 / 150 }, DISPLAY)
  const line = title.size * (140 / 150)
  // All of it keeps to the middle of the room that two large lines take.
  const down = (280 - title.height) / 2
  const total = counted(count, 'anime')
  return {
    key: 'studio',
    name: 'Most watched studio',
    view,
    ready: 8,
    spoken: spoken(`Your most watched studio: ${name}`, total),
    figure: ['Most watched studio', name],
    nebulae: [cloud('t', -2600, -2400, -11000, 15000, 0.7)],
    World: cast.studio.map((anime, i) => {
      const { off, dz, ...at } = SCATTERED[i]
      const { sx, sy, size } = places[i]
      // Larger by coming nearer.
      const z = P - (P - at.z) / size
      const to = view.spot(sx, sy, z)
      const when = { t: 0.9 + 0.24 * i, dz, off: [off[0], off[1]] as [number, number], to: { x: to.x, y: to.y, z, t: 5 + 0.035 * i } }
      return <Card key={anime.animeId} className="mv" at={view.card(at, when)} picture={anime.pictureUrl} title={titleOf(anime)} />
    }),
    Type: (
      <>
        <Pool at={view.pool({ sx: 1420, sy: 470, w: 1100, h: 700 }, { t: 6.1, o: 0.6 })} />
        <Words className="kick sx" at={view.words({ sx: 996, sy: 262 + down }, { t: 6.3 })}>
          Your most watched studio
        </Words>
        {title.lines.map((text, i) => (
          <Words key={i} className="dsp" at={view.words({ sx: 984, sy: 300 + down + line * i, size: title.size }, { t: 6.45 + 0.15 * i })}>
            {text}
          </Words>
        ))}
        <Words className="dsp it" at={view.words({ sx: 994, sy: 384 + down + title.height, size: 66 }, { t: 7 })}>
          {total}
        </Words>
      </>
    ),
  }
}
