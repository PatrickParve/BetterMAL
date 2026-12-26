import type { WrappedStoryDto } from '../../../../api/types.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, WallCard, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { counted, spoken, titleOf } from '../words.ts'

// 8, script 605-642: a wall of the whole genre, and three cards that slide in front of it.

// The script's card and how far apart they stand, and the room its sixteen by four take up in the
// scene, which is 1,710 x 496 px on the screen.
const CARD = 118
const PITCH = [132, 182]
const ROOM = [2508, 728]
const DEPTH = -700
const FRONT = [
  { sx: 1180, sy: 660, sw: 250, z: -60, t: 4.6 },
  { sx: 1475, sy: 712, sw: 230, z: -180, t: 4.85 },
  { sx: 1760, sy: 650, sw: 215, z: -320, t: 5.1 },
]

// The rows that make the cards largest in that room (design.md D4), fewer when more would make them no
// larger, and none larger than 1.8 times the script's.
export function grid(count: number): { columns: number; rows: number; size: number } {
  let best = { columns: count, rows: 1, size: 0 }
  for (let rows = 1; rows <= count; rows++) {
    const columns = Math.ceil(count / rows)
    const size = Math.min(1.8, ROOM[0] / (columns * PITCH[0]), ROOM[1] / (rows * PITCH[1]))
    if (size > best.size + 1e-6) best = { columns, rows, size }
  }
  return best
}

export function genre(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!story.genre || story.genre.animeIds.length === 0) return null
  const { name, count } = story.genre
  const { wall } = cast
  const { columns, rows, size } = grid(wall.length)
  const pitch: [number, number] = [PITCH[0] * size, PITCH[1] * size]
  const view = new View([
    { t: 1.6, at: [0, 0, 1800] },
    { t: 7, at: [0, 0, 0] },
  ])
  const middle = view.spot(960, 330, DEPTH)
  // Fewer than three stand in the middle of where three would.
  const front = cast.front.map((placed, i) => ({ ...placed, ...FRONT[i], sx: FRONT[i].sx + 147.5 * (3 - cast.front.length) }))
  const right = front.length > 0 ? front[0].sx - front[0].sw / 2 - 40 : 1816
  const title = fitText(name, { width: right - 104, height: 241, size: 280, smallest: 80, leading: 0.86 }, DISPLAY)
  // A smaller name stands as near to the words beneath it, and one whose tail would reach into them,
  // as the "p" of "Sports", a little higher.
  const down = 240.8 - title.height - (/^.{1,3}[gjpqy]/.test(title.lines[title.lines.length - 1]) ? 16 : 0)
  const total = counted(count, 'anime')
  return {
    key: 'genre',
    name: 'Favourite genre',
    view,
    ready: 7.6,
    spoken: spoken(`Your favourite genre: ${name}`, total),
    figure: ['Favourite genre', name],
    nebulae: [cloud('e', 0, -1400, -10000, 17000, 0.8)],
    wall: { columns, rows, pitch },
    World: (
      <>
        {wall.map((anime, i) => {
          const [column, row] = [i % columns, Math.floor(i / columns)]
          const [dx, dy] = [column - (columns - 1) / 2, row - (rows - 1) / 2]
          // From the middle outward. A wider wall takes no longer than the script's.
          const t = 1.2 + 0.11 * Math.hypot(dx, dy * 1.6) * Math.min(1, 16 / columns) + 0.02 * (i % 3)
          const at = { x: dx * pitch[0], y: middle.y + dy * pitch[1], z: DEPTH, w: CARD * size }
          return <WallCard key={anime.animeId} at={view.wallCard(at, { t })} picture={anime.pictureUrl} title={titleOf(anime)} column={column} row={row} />
        })}
        {front.map(({ anime, picture, t, ...at }) => (
          <Card key={anime.animeId} at={view.card(at, { t })} picture={picture} title={titleOf(anime)} />
        ))}
      </>
    ),
    Type: (
      <>
        <Pool at={view.pool({ sx: 470, sy: 780, w: 1150, h: 560 }, { t: 5 })} />
        <Words className="kick sx" at={view.words({ sx: 114, sy: 606 + down }, { t: 5.1 })}>
          Your favourite genre
        </Words>
        <Words className="dsp" at={view.words({ sx: 104, sy: 640 + down, size: title.size }, { t: 5.3 })} lines={title.lines} />
        <Words className="dsp it" at={view.words({ sx: 118, sy: 900, size: 64 }, { t: 5.8 })}>
          {total}
        </Words>
      </>
    ),
  }
}
