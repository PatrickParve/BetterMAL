import type { WrappedStoryDto } from '../../../../api/types.ts'
import { LABEL, fitText } from '../../../pieces/fitText.ts'
import { Card, Landscape, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { spoken, titleOf } from '../words.ts'

// 10, script 667-680: my score before MyAnimeList's, beside the anime.

const PICTURE = { sx: 1340, sy: 470, z: -300 }

export function take(_: WrappedStoryDto, cast: Cast): Scene | null {
  if (!cast.take) return null
  const { anime, landscape, myScore, malScore } = cast.take
  const view = new View([
    { t: 1.6, at: [420, -40, 260] },
    { t: 7.8, at: [0, 0, 0] },
  ])
  const name = titleOf(anime)
  const title = fitText(name, { width: 900, height: 80, size: 19, smallest: 15, leading: 1.35 }, LABEL)
  const [mine, theirs] = [String(myScore), malScore.toFixed(2)]
  // A 10 is wider than any other score.
  const aside = myScore === 10 ? 60 : 0
  const when = { t: 1, dz: 700 }
  const card = <Card at={view.card({ ...PICTURE, sw: 460 }, when)} picture={anime.pictureUrl} title={name} />
  return {
    key: 'take',
    name: 'Hottest take',
    view,
    ready: 8.2,
    spoken: spoken(`Your hottest take: ${name}`, `Yours ${mine}, MyAnimeList ${theirs}`),
    nebulae: [cloud('v', -3000, 0, -10000, 15000, 0.6)],
    World: <Landscape className="kb" at={view.landscape({ ...PICTURE, sw: 1080 }, when)} picture={landscape} large without={card} />,
    Type: (
      <>
        <Pool at={view.pool({ sx: 470, sy: 470, w: 1100, h: 980, z: -900 }, { t: 2, o: 0.82 })} />
        <Words className="lbl sx" at={view.words({ sx: 128, sy: 138, size: 18 }, { t: 2.4 })}>
          Yours
        </Words>
        <Words className="dsp it sx" at={view.words({ sx: 104, sy: 160, size: 520 }, { t: 2.6 })}>
          {mine}
        </Words>
        <Words className="lbl mal sx" at={view.words({ sx: 452 + aside, sy: 404, z: -600, size: 18 }, { t: 3 })}>
          MAL
        </Words>
        <Words className="dsp mal sx" at={view.words({ sx: 440 + aside, sy: 430, z: -600, size: 190 }, { t: 3.2 })}>
          {theirs}
        </Words>
        <Words className="dsp it sx" at={view.words({ sx: 118, sy: 760, size: 82 }, { t: 5 })}>
          Your hottest take.
        </Words>
        <Words className="lbl sx" at={view.words({ sx: 128, sy: 880, size: title.size, leading: title.lines.length > 1 ? 1.35 : undefined }, { t: 5.4 })} lines={title.lines} />
      </>
    ),
  }
}
