import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, TitleCard, Words, WorldWords } from '../../../pieces/pieces.tsx'
import { CARD_HEIGHT, View, type Key } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { CENTRED, cloud, type Scene } from '../scene.ts'
import { inWords, spoken, titleOf } from '../words.ts'

// 15, script 778-799: past the places from the last to the first, then the whole row.

// The places from the first on: how wide each card is and how deep it stands, when it comes, and when
// the view is there and where, seen from the card.
const PLACES = [
  { sw: 360, z: 0, t: 10.5, there: 10.9, from: [32, 0, -260] },
  { sw: 305, z: -190, t: 8.9, there: 9.3, from: [-61, 0, -200] },
  { sw: 275, z: -400, t: 7.3, there: 7.7, from: [-170, 0, -300] },
  { sw: 245, z: -640, t: 5.7, there: 6.1, from: [-180, 10, -420] },
  { sw: 215, z: -900, t: 4.1, there: 3.9, from: [-91, 20, -560] },
]
const GAP = 44
const BASE = 740

export function topFive(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (cast.topFive.length < 2) return null
  // As if the first of them had passed already where there are fewer than five.
  const sooner = 1.6 * (PLACES.length - cast.topFive.length)
  const at = (t: number) => t - sooner
  const row = cast.topFive.map((anime, i) => ({ anime, place: i + 1, ...PLACES[i] })).reverse()
  const wide = row.reduce((sum, { sw }) => sum + sw + GAP, -GAP)
  // Where each is seen at the end, when the view is back in the middle of the space.
  const end = new View([{ t: 0, at: [0, 0, 0] }])
  const cards = row.map((one, i) => {
    const sx = 960 - wide / 2 + row.slice(0, i).reduce((sum, { sw }) => sum + sw + GAP, 0) + one.sw / 2
    const high = one.sw * CARD_HEIGHT
    const title = fitText(titleOf(one.anime), { width: Math.max(one.sw + 32, 236), height: 5 * 28.6, size: 26, smallest: 20, leading: 1.1 }, DISPLAY)
    return { ...one, sx, high, title, x: end.spot(sx, 540, one.z).x, score: String(one.anime.myScore ?? '') }
  })
  // The title card stands before the first of them.
  const [first] = cards
  const passing = cards.map(({ x, there, from }): Key => ({ t: at(there), at: [x + from[0], from[1], from[2]] }))
  const view = new View([
    { t: 1.6, at: [first.x + first.from[0], first.from[1], first.from[2] - 140] },
    { ...passing[0], t: 3.9, stop: true },
    ...passing.slice(1),
    { t: at(13.1), at: [0, 0, 0] },
  ])
  const name = `Your top ${inWords(cards.length)}`
  return {
    key: 'topFive',
    name: 'Top 5',
    view,
    ready: at(13.9),
    spoken: spoken(name, ...cards.map(({ place, anime, score }) => [`${place}: ${titleOf(anime)}`, score].filter(Boolean).join(', '))),
    nebulae: [cloud('v', 0, -2400, -12000, 18000, 0.7)],
    World: cards.map(({ anime, place, sx, sw, high, z, t }) => (
      <Fragment key={place}>
        <Card at={view.card({ sx, sy: BASE - high / 2, sw, z }, { t: at(t) })} picture={anime.pictureUrl} title={titleOf(anime)} />
        <WorldWords
          className={`dsp it${place === 1 ? ' ver' : ''}`}
          at={view.worldWords({ sx: sx - sw / 2 + 4, sy: BASE - high - 10, z: z + 40, size: sw * 0.5 }, { t: at(t) + 0.15 }, { ax: '0', ay: '-100%' })}
        >
          {place}
        </WorldWords>
      </Fragment>
    )),
    Type: (
      <>
        <TitleCard view={view} big={name} small={String(story.year)} t={1.3} until={3.1} />
        <Words className="kick sx" at={view.words({ sx: 110, sy: 142 }, { t: at(11.9) })}>
          {name}
        </Words>
        {cards.map(({ place, sx, title, score }) => {
          const t = at(12.1) + 0.08 * (5 - place)
          return (
            <Fragment key={place}>
              <Words className="dsp sx mid" at={view.words({ sx, sy: 766, size: title.size, leading: 1.1 }, { t }, CENTRED)} lines={title.lines} />
              <Words className="dsp it ver sx" at={view.words({ sx, sy: 778 + title.height, size: 36 }, { t: t + 0.2 }, CENTRED)}>
                {score}
              </Words>
            </Fragment>
          )
        })}
      </>
    ),
  }
}
