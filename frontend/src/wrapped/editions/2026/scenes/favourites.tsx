import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { DISPLAY, DISPLAY_ITALIC, fitText } from '../../../pieces/fitText.ts'
import { Card, TitleCard, Words, WorldWords } from '../../../pieces/pieces.tsx'
import { CARD_HEIGHT, View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { listed, spoken, titleOf } from '../words.ts'

// 12, script 711-728: my favourite in each genre, side by side and each deeper than the last.

// How wide the cards are and how far apart (design.md D4), by how many there are.
const SIZES = [
  { sw: 390, apart: 590 },
  { sw: 390, apart: 590 },
  { sw: 390, apart: 590 },
  { sw: 330, apart: 450 },
  { sw: 290, apart: 365 },
]

export function favourites(_: WrappedStoryDto, cast: Cast): Scene | null {
  const shown = cast.favourites.slice(0, 5)
  if (shown.length === 0) return null
  const { sw: widest, apart } = SIZES[shown.length - 1]
  const view = new View([
    { t: 1.6, at: [-520, 20, -260] },
    { t: 7.6, at: [0, 0, 0] },
  ])
  // The words stand at their card's depth and are as much smaller, but a title no smaller than 22 px.
  const cards = shown.map(({ anime, genres }, i) => {
    const at = { sx: 960 + (i - (shown.length - 1) / 2) * apart, sy: 478 - 10 * i, sw: widest - 10 * i, z: -100 - 325 * i }
    const { scale } = view.spot(at.sx, at.sy, at.z)
    const half = (at.sw * CARD_HEIGHT) / 2
    const size = Math.max(34, 22 / scale)
    return {
      anime,
      at,
      scale,
      t: 3.85 + 0.5 * i,
      above: at.sy - half - 22,
      below: at.sy + half + 26,
      said: `${listed(genres)}: ${titleOf(anime)}`,
      score: String(anime.myScore ?? ''),
      // On one line down to 56, then on two.
      genre: fitText(listed(genres), { width: (apart - 40) / scale, height: 2 * 56 * 0.86, size: 104, smallest: 40, leading: 0.86 }, DISPLAY_ITALIC),
      title: fitText(titleOf(anime), { width: Math.min(420, (apart - 20) / scale), height: 4 * size * 1.1, size, smallest: 20 / scale, leading: 1.1 }, DISPLAY),
    }
  })
  return {
    key: 'favourites',
    name: 'Genre favourites',
    view,
    ready: 8,
    spoken: spoken('Genre favourites', ...cards.map(({ said, score }) => [said, score].filter(Boolean).join(', '))),
    nebulae: [cloud('v', 2400, -2000, -11000, 15000, 0.75)],
    World: cards.map(({ anime, at, scale, t, above, below, score, genre, title }) => {
      const { sx, z } = at
      const rising = (after: number, by: number) => ({ t: t + after, dz: 120, off: [0, by / scale] as [number, number] })
      return (
        <Fragment key={anime.animeId}>
          <Card at={view.card(at, { t })} picture={anime.pictureUrl} title={titleOf(anime)} />
          <WorldWords
            className="dsp it smt mid"
            at={view.worldWords({ sx, sy: above, z, size: genre.size * scale, leading: 0.86 }, rising(0.35, 26), { ay: '-100%' })}
            lines={genre.lines}
          />
          <WorldWords className="dsp smt mid" at={view.worldWords({ sx, sy: below, z, size: title.size * scale, leading: 1.1 }, rising(0.65, 22), { ay: '0' })} lines={title.lines} />
          <WorldWords className="dsp it ver smt" at={view.worldWords({ sx, sy: below + (title.height + 12) * scale, z, size: 54 * scale }, rising(0.95, 22), { ay: '0' })}>
            {score}
          </WorldWords>
        </Fragment>
      )
    }),
    Type: (
      <>
        <TitleCard view={view} big="Genre favourites" small="Your favourite in each genre" t={1.2} until={3} />
        <Words className="kick sx" at={view.words({ sx: 112, sy: 50 }, { t: 6.6 })}>
          Your genre favourites
        </Words>
      </>
    ),
  }
}
