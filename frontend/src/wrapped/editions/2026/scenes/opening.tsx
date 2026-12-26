import type { WrappedStoryDto } from '../../../../api/types.ts'
import { formatDayRange } from '../../../../utils/anime.ts'
import type { Point } from '../../../engine/camera.ts'
import { Card, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { counted, spoken, titleOf } from '../words.ts'

// 1, script 381-412: through pictures of the year into its name.

// At rest near the words, each smaller, deeper and earlier than the one before it. The first is the anime
// whose song plays, where there is one, and the third the favourite's.
const NEAR = [
  { sx: 1215, sy: 590, sw: 300, z: -150, t: 2.5 },
  { sx: 1585, sy: 340, sw: 240, z: -600, t: 2.1 },
  { sx: 1612, sy: 812, sw: 205, z: -1000, t: 1.7 },
  { sx: 1062, sy: 205, sw: 170, z: -1500, t: 1.3 },
  { sx: 1000, sy: 902, sw: 140, z: -2000, t: 0.9 },
  { sx: 1832, sy: 150, sw: 120, z: -2600, t: 0.5 },
]
const PASSING: Point[] = [
  [-1150, -560, 1900],
  [-120, -700, 1500],
  [1250, 560, 1500],
  [-1300, 640, 1100],
  [1200, -680, 760],
  [1380, 260, 380],
]
// The fourth stands 55 px higher than in the script, clear of the song's name.
const FAR = [
  { sx: 760, sy: 118, sw: 74, z: -5200 },
  { sx: 1395, sy: 92, sw: 80, z: -4600 },
  { sx: 1880, sy: 520, sw: 84, z: -3800 },
  { sx: 1435, sy: 945, sw: 88, z: -4200 },
  { sx: 1870, sy: 880, sw: 76, z: -5600 },
  { sx: 700, sy: 990, sw: 80, z: -4400 },
  { sx: 1005, sy: 420, sw: 62, z: -7000 },
  { sx: 1415, sy: 600, sw: 58, z: -7400 },
  { sx: 300, sy: 70, sw: 70, z: -5800 },
  { sx: 470, sy: 1000, sw: 66, z: -6400 },
  { sx: 1760, sy: 600, sw: 64, z: -6800 },
  { sx: 1180, sy: 1010, sw: 70, z: -6000 },
]

export function opening(story: WrappedStoryDto, { near, passing, far }: Cast): Scene {
  const view = new View([{ t: 0, at: [-260, 180, 2700] }, { t: 7.2, at: [0, 0, 0] }], 0)
  const period = formatDayRange(story.start, story.end)
  const total = counted(story.animeCount, 'anime') || 'Nothing to wrap'
  return {
    key: 'opening',
    name: 'Opening',
    view,
    ready: 7.4,
    switchOn: 0,
    spoken: spoken(`${story.year} Wrapped`, period, total),
    nebulae: [cloud('v', 2600, -1400, -12000, 16000, 0.95), cloud('t', -4400, 2600, -17000, 15000, 0.6)],
    World: (
      <>
        {near.map(({ anime, picture }, i) => {
          const { t, ...at } = NEAR[i]
          return <Card key={anime.animeId} at={view.card(at, { t, dz: 1400 })} picture={picture} title={titleOf(anime)} />
        })}
        {passing.map(({ anime, picture }, i) => {
          const [x, y, z] = PASSING[i]
          const when = { t: 0.12 + 0.12 * i, dz: 300, gone: view.whenAt(z + 420) }
          return <Card key={anime.animeId} className="fo" at={view.card({ x, y, z, w: 360 }, when)} picture={picture} title={titleOf(anime)} />
        })}
        {far.map(({ anime, picture }, i) => (
          <Card key={anime.animeId} at={view.card(FAR[i], { t: 0.9 + 0.17 * i, dz: 1600 })} picture={picture} title={titleOf(anime)} />
        ))}
      </>
    ),
    Type: (
      <>
        <Pool at={view.pool({ sx: 560, sy: 560, w: 1500, h: 1000 }, { t: 3.6, o: 0.9 })} />
        <Words className="dsp" at={view.words({ sx: 146, sy: 286, size: 280 }, { t: 4 })}>
          {story.year}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 158, sy: 524, size: 150 }, { t: 4.45 })}>
          Wrapped
        </Words>
        <Words className="lbl" at={view.words({ sx: 168, sy: 706, size: 19 }, { t: 4.9 })}>
          {period}
        </Words>
        <Words className="dsp" at={view.words({ sx: 162, sy: 748, size: 84 }, { t: 5.2 })}>
          {total}
        </Words>
      </>
    ),
  }
}
