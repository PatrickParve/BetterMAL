import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { formatDayRange } from '../../../../utils/anime.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { HeldCard, Pool, Small, Words } from '../../../pieces/pieces.tsx'
import { View, type Place, type When } from '../../../pieces/place.ts'
import { byRank, type Cast } from '../cast.ts'
import { clamp, cloud, type Scene } from '../scene.ts'
import { counted, spoken, titleOf } from '../words.ts'

// 16, script 801-846: the whole year as a galaxy that slowly turns, and what it came to.

// Where the galaxy stands. The edition's stylesheet turns it once in 400 s, and flips its cards over once
// they lie on their side, which is after a quarter of that (design.md D17). That goes from the middle
// outward, so many units a second.
const GALAXY = { y: -330, z: -3000 }
const ON_ITS_SIDE = 100
const WAVE = 1100
const MOST = 400
// From when on the view is so far away that a card is seen less than twice as large as in the end.
const FAR = 4.4
// How many the script's cards are made for.
const USUAL = 149

// The same numbers for the same year.
function seeded(seed: number): () => number {
  let state = seed
  return () => {
    state = (state * 16807) % 2147483647
    return state / 2147483647
  }
}

// How much larger the cards of a small year are, and how much smaller those of a large one (design.md
// D4).
const larger = (count: number) => clamp(Math.sqrt(USUAL / count), 0.6, 1.6)
// How far a card's corners are from its middle, for its width.
const CORNER = 0.868

// Where the others stand round the first, which is `middle` wide, from the middle outward on two arms, and
// when each comes. Everywhere they stand about as far apart for how wide they are, and the smaller they are,
// the closer the arms are wound (design.md D18). The outer ones stand a little further back than in the
// script: none of them comes down to the figures.
export function arms(count: number, middle: number): { x: number; y: number; z: number; w: number; t: number }[] {
  const random = seeded(26)
  const size = 210 * larger(count + 1)
  // Clear of the first, and no nearer to the words however large they are.
  const from = CORNER * (middle + 0.9 * size)
  const to = 1878 - CORNER * 0.7 * size
  const turn = (3 * Math.PI) / Math.min(1, larger(count + 1))
  return Array.from({ length: count }, (_, i) => {
    const u = count > 1 ? i / (count - 1) : 0
    const out = u ** 0.58
    const w = size * (1 - 0.3 * out)
    const r = from + (to - from) * out
    const angle = (i % 2) * Math.PI + turn * out + (0.3 * w * (random() - 0.5)) / r
    return { x: r * Math.cos(angle), y: r * Math.sin(angle), z: 520 * ((random() - 0.5) * (1 - 0.5 * out) - 0.25 * out), w, t: 1.2 + 1.6 * u + 0.3 * random() }
  })
}

// `figures` are those of the scenes that were shown, in their order.
export function summary(story: WrappedStoryDto, cast: Cast, figures: NonNullable<Scene['figure']>[]): Scene {
  const view = new View([
    { t: 1.6, at: [0, -60, -2500] },
    { t: 8.6, at: [0, -60, 2500] },
  ])
  const top = cast.topShow?.anime
  const topFive = cast.topFive.length > 1 ? cast.topFive : []
  const byId = new Map(story.anime.map((one) => [one.animeId, one]))
  const others = story.byTime
    .flatMap(({ animeId }) => byId.get(animeId) ?? [])
    .filter((one) => one !== top)
    .sort(byRank)
    .slice(0, top ? MOST - 1 : MOST)
  const middle = 360 * clamp(larger(others.length + 1), 1, 1.25)
  const places = arms(others.length, middle)
  const card = (at: { x: number; y: number; z: number; w: number }, when: When): Place => ({
    ...view.small(at, when),
    '--rest': view.seen(0, GALAXY.y, GALAXY.z).scale.toFixed(4),
    '--far': `${view.delay(FAR)}s`,
    '--over': `${(ON_ITS_SIDE + Math.hypot(at.x, at.y) / WAVE).toFixed(2)}s`,
  })
  const period = formatDayRange(story.start, story.end)
  const total = counted(story.animeCount, 'anime')
  // Clear of the galaxy, however far that has turned.
  const topTitle = top && fitText(titleOf(top), { width: 190, height: 300, size: 32, smallest: 20, leading: 1.08 }, DISPLAY)
  const list = topFive.map((anime) => fitText(titleOf(anime), { width: 384, height: 66, size: 26, smallest: 20, leading: 1.08 }, DISPLAY))
  const apart = 1752 / Math.max(1, figures.length)
  return {
    key: 'summary',
    name: 'Summary',
    view,
    ready: 9.4,
    spoken: spoken(
      `${story.year} Wrapped`,
      period,
      total,
      top ? `Top show: ${titleOf(top)}` : '',
      topFive.length > 0 ? `Top ${topFive.length}: ${topFive.map(titleOf).join(', ')}` : '',
      ...figures.map(([name, value]) => `${name}: ${value}`),
    ),
    nebulae: [cloud('v', -3200, -1200, -12000, 15000, 0.75), cloud('t', 3400, 1500, -13000, 15000, 0.6), cloud('e', 0, 2600, -16000, 14000, 0.45)],
    World: (
      <div className="w-grp galaxy" style={{ transform: `translate3d(0,${GALAXY.y}px,${GALAXY.z}px)` }}>
        {top && <Small at={card({ x: 0, y: 0, z: 20, w: middle }, { t: 2, dz: 600 })} picture={top.pictureUrl} title={titleOf(top)} />}
        {others.map((anime, i) => {
          const { t, ...at } = places[i]
          return <Small key={anime.animeId} at={card(at, { t })} picture={anime.pictureUrl} title={titleOf(anime)} />
        })}
      </div>
    ),
    Type: (
      <>
        <Pool at={view.pool({ sx: 330, sy: 470, w: 760, h: 940 }, { t: 7.4 })} />
        <Words className="dsp" at={view.words({ sx: 108, sy: 100, size: 140 }, { t: 7.6 })}>
          {story.year}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 116, sy: 222, size: 78 }, { t: 7.8 })}>
          Wrapped
        </Words>
        <Words className="lbl" at={view.words({ sx: 120, sy: 330, size: 16 }, { t: 8 })}>
          {period}
        </Words>
        <Words className="dsp" at={view.words({ sx: 116, sy: 360, size: 46 }, { t: 8.1 })}>
          {total}
        </Words>
        {top && topTitle && (
          <>
            <Words className="lbl" at={view.words({ sx: 120, sy: 456, size: 16 }, { t: 8.3 })}>
              Top show
            </Words>
            <HeldCard at={view.heldCard({ sx: 118, sy: 488, w: 224 }, { t: 8.4 })} picture={top.pictureUrl} title={titleOf(top)} />
            <Words className="dsp" at={view.words({ sx: 370, sy: 500, size: topTitle.size, leading: 1.08 }, { t: 8.5 })} lines={topTitle.lines} />
          </>
        )}
        {topFive.length > 0 && (
          <>
            <Pool at={view.pool({ sx: 1610, sy: 330, w: 700, h: 640 }, { t: 7.6 })} />
            <Words className="lbl" at={view.words({ sx: 1446, sy: 110, size: 16 }, { t: 8.3 })}>
              {`Top ${topFive.length}`}
            </Words>
            {list.map((title, j) => (
              <Fragment key={j}>
                <Words className={`dsp it ${j === 0 ? 'ver' : 'blu'}`} at={view.words({ sx: 1446, sy: 142 + 76 * j, size: 40 }, { t: 8.45 + 0.08 * j })}>
                  {j + 1}
                </Words>
                <Words className="dsp" at={view.words({ sx: 1492, sy: 148 + 76 * j, size: title.size, leading: 1.08 }, { t: 8.45 + 0.08 * j })} lines={title.lines} />
              </Fragment>
            ))}
          </>
        )}
        {figures.map(([name, value], j) => {
          const sx = 112 + apart * j
          const said = fitText(value, { width: apart - 30, height: 78, size: 36, smallest: 20, leading: 0.95 }, DISPLAY)
          return (
            <Fragment key={name}>
              <Pool at={view.pool({ sx: sx + 130, sy: 935, w: 420, h: 220 }, { t: 8.6, o: 1 })} />
              <Words className="lbl dim" at={view.words({ sx, sy: 888, size: 14 }, { t: 8.7 + 0.07 * j })}>
                {name}
              </Words>
              <Words className="dsp" at={view.words({ sx, sy: 914, size: said.size, leading: 0.95 }, { t: 8.75 + 0.07 * j })} lines={said.lines} />
            </Fragment>
          )
        })}
      </>
    ),
  }
}
