import type { WrappedStoryDto } from '../../../../api/types.ts'
import { Card, Foot, Landscape, Words } from '../../../pieces/pieces.tsx'
import { View, type Key } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { counted, dotted, listed, spoken, titleOf, total } from '../words.ts'

// 2, script 415-443: a flight past what I watched, that ends beside one more landscape.

// Beside the way, cards first, then landscapes.
const CARDS = [
  [-720, -300],
  [600, 260],
  [-600, 420],
  [700, -440],
  [-820, 80],
  [360, -620],
]
const LANDSCAPES = [
  [-1060, -330],
  [1080, 300],
  [-160, -760],
  [1060, -360],
  [-1080, 340],
  [240, 760],
  [-1040, -300],
  [1060, 260],
  [-300, -760],
  [1040, 380],
  [-1040, -320],
]
// The whole flight, with four pictures or more, and when it arrives.
const FULL = 9200
const ARRIVES = 11

// The way for so many pictures (design.md D4): with fewer than four it is shorter, at the same pace.
export function flight(pictures: number): { keys: Key[]; long: number; arrives: number } {
  const long = pictures < 4 ? Math.max(2600, 1900 * pictures) : FULL
  if (long === FULL) {
    return {
      long,
      arrives: ARRIVES,
      keys: [
        { t: 1.6, at: [0, 0, 0] },
        { t: 2.8, at: [30, -10, -360] },
        { t: 4.4, at: [150, -60, -1950] },
        { t: 6, at: [-160, 70, -3950] },
        { t: 7.6, at: [150, -60, -5950] },
        { t: 9.2, at: [-60, 30, -7750] },
        { t: ARRIVES, at: [0, 0, -FULL] },
      ],
    }
  }
  const arrives = 4.6 + (long - 1810) / 1155
  return {
    long,
    arrives,
    keys: [
      { t: 1.6, at: [0, 0, 0] },
      { t: 2.8, at: [30, -10, -360] },
      { t: arrives - 1.8, at: [-60, 30, 1450 - long] },
      { t: arrives, at: [0, 0, -long] },
    ],
  }
}

export function hours(story: WrappedStoryDto, { cards, flight: landscapes, end }: Cast): Scene | null {
  if (!story.hours) return null
  const { seconds, episodes, films } = story.hours
  const passing = [...cards, ...landscapes]
  const { keys, long, arrives } = flight(passing.length)
  const view = new View(keys)
  // Evenly between the first picture and the last, which pass as far from the ends of the way.
  const [first, last] = passing.length === 1 ? [-long / 2, -long / 2] : [-800, 800 - long]
  const depth = (i: number) => first + ((last - first) * i) / Math.max(1, passing.length - 1)
  // After an odd number of cards the landscapes start on the other side, so that it stays left and
  // right in turn.
  const side = cards.length % 2 ? -1 : 1
  const time = total(seconds)
  const [number, unit] = time.split(' ')
  const watched = [counted(episodes, 'episode'), counted(films, 'film')].filter(Boolean)
  // All that comes at the end moves with it.
  const at = (t: number) => t + arrives - ARRIVES
  return {
    key: 'hours',
    name: 'Hours watched',
    view,
    ready: at(11.6),
    spoken: spoken(`Time spent watching: ${time}`, listed(watched)),
    figure: ['Hours watched', time],
    nebulae: [cloud('e', -3000, -1800, -15000, 15000, 0.7), cloud('v', 3800, 2400, -21000, 16000, 0.6)],
    World: (
      <>
        {passing.map(({ anime, picture }, i) => {
          const z = depth(i)
          const when = { t: Math.max(0.65 + 0.06 * i, view.whenAt(z + 3900) - 0.2), dz: 1300, gone: view.whenAt(z + 420) }
          if (i < cards.length) {
            const [x, y] = CARDS[i]
            return <Card key={picture} className="fo" at={view.card({ x, y, z, w: 300 }, when)} picture={picture} title={titleOf(anime)} />
          }
          const [x, y] = LANDSCAPES[i - cards.length]
          return <Landscape key={picture} className="fo" at={view.landscape({ x: side * x, y, z, w: 1040 }, when)} picture={picture} />
        })}
        {end && <Landscape className="kb fl" at={view.landscape({ x: 560, y: 0, z: -long, w: 1920 }, { t: view.whenAt(5200 - long), dz: 600 })} picture={end.landscape} large />}
      </>
    ),
    Type: (
      <>
        {end && <Foot at={view.foot({ t: at(9.6) })} />}
        <Words className="kick sx" at={view.words({ sx: 126, sy: 196 }, { t: at(10.3) })}>
          Time spent watching
        </Words>
        <Words className="dsp" at={view.words({ sx: 108, sy: 236, size: 300 }, { t: at(10.5) })}>
          {number}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 124, sy: 490, size: 150 }, { t: at(10.8) })}>
          {unit}
        </Words>
        <Words className="dsp" at={view.words({ sx: 128, sy: 700, size: 40 }, { t: at(11.1) })}>
          {dotted(...watched)}
        </Words>
      </>
    ),
  }
}
