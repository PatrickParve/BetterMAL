import type { WrappedStoryDto } from '../../../../api/types.ts'
import type { Point } from '../../../engine/camera.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { CENTRED, cloud, type Scene } from '../scene.ts'
import { counted, dotted, listed, spoken, titleOf, total } from '../words.ts'

// 4, script 486-507: the anime a series is named after, and the others around it on threads.

const NAMESAKE = { sx: 960, sy: 300, sw: 250, z: -80 }
// In pairs, right and left of it, most time first. The sixth is not in the script.
const AROUND = [
  { sx: 1470, sy: 330, sw: 230, z: -200 },
  { sx: 480, sy: 330, sw: 215, z: -350 },
  { sx: 1700, sy: 680, sw: 205, z: -500 },
  { sx: 225, sy: 690, sw: 190, z: -700 },
  { sx: 1205, sy: 150, sw: 140, z: -1200 },
  { sx: 720, sy: 140, sw: 135, z: -1300 },
  { sx: 1830, sy: 230, sw: 120, z: -1500 },
  { sx: 95, sy: 250, sw: 110, z: -1800 },
  { sx: 1450, sy: 905, sw: 100, z: -2100 },
  { sx: 480, sy: 905, sw: 90, z: -2400 },
  { sx: 1650, sy: 940, sw: 84, z: -2700 },
  { sx: 285, sy: 945, sw: 78, z: -3000 },
]
const pairOf = (i: number) => 1 + Math.floor(i / 2)

export function series(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!story.topSeries || cast.series.length === 0) return null
  const { seconds, episodes, count } = story.topSeries
  const view = new View([
    { t: 1.6, at: [0, 60, 1300] },
    { t: 8, at: [0, 0, 0] },
  ])
  const namesake = cast.namesake ?? cast.series[0]
  const others = cast.series.filter((one) => one !== namesake)
  const placeOf = ({ sx, sy, z }: typeof NAMESAKE): Point => {
    const { x, y } = view.spot(sx, sy, z)
    return [x, y, z]
  }
  const name = titleOf(story.topSeries)
  const title = fitText(name, { width: 1200, height: 150, size: 168, smallest: 44, leading: 0.86 }, DISPLAY)
  const watched = [total(seconds), counted(episodes, 'episode')].filter(Boolean)
  const many = count > 1 ? `${counted(count, 'anime')} in the series` : ''
  return {
    key: 'series',
    name: 'Top series',
    view,
    ready: 8.4,
    spoken: spoken(`Your top series: ${name}`, listed(watched), many),
    figure: ['Top series', name],
    nebulae: [cloud('v', -2600, -1800, -11000, 15000, 0.85), cloud('t', 3600, 1800, -15000, 14000, 0.5)],
    threads: others.map((_, i) => [...placeOf(NAMESAKE), ...placeOf(AROUND[i]), 2.9 + 0.3 * pairOf(i)]),
    World: (
      <>
        <Card at={view.card(NAMESAKE, { t: 1, dz: 1100 })} picture={namesake.pictureUrl} title={titleOf(namesake)} />
        {others.map((anime, i) => (
          <Card key={anime.animeId} at={view.card(AROUND[i], { t: 1 + 0.4 * pairOf(i), dz: 1100 })} picture={anime.pictureUrl} title={titleOf(anime)} />
        ))}
      </>
    ),
    Type: (
      <>
        <Pool at={view.pool({ sx: 960, sy: 730, w: 1300, h: 520 }, { t: 4.6 })} />
        <Words className="kick c sx" at={view.words({ sx: 960, sy: 540 }, { t: 4.6 }, CENTRED)}>
          Your top series
        </Words>
        {/* A smaller name keeps to the middle of the room a large one takes. */}
        <Words className="dsp mid" at={view.words({ sx: 960, sy: 586 + (144.5 - title.height) / 2, size: title.size }, { t: 4.8 }, CENTRED)} lines={title.lines} />
        <Words className="dsp it" at={view.words({ sx: 960, sy: 760, size: 54 }, { t: 5.3 }, CENTRED)}>
          {dotted(...watched)}
        </Words>
        {many && (
          <Words className="lbl" at={view.words({ sx: 960, sy: 840, size: 18 }, { t: 5.7 }, CENTRED)}>
            {many}
          </Words>
        )}
      </>
    ),
  }
}
