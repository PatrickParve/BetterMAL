import type { WrappedStoryDto } from '../../../../api/types.ts'
import { Card, Landscape, WorldPool } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { spoken, titleOf } from '../words.ts'
import { named } from './topShow.tsx'

// The favourite movie, when it isn't the top show (design.md D6). The design's script has no such
// scene: it is the picture the reveal ends on, mirrored.
export function topMovie(_: WrappedStoryDto, cast: Cast): Scene | null {
  if (!cast.movie) return null
  const { anime, landscape } = cast.movie
  const name = titleOf(anime)
  const view = new View([
    { t: 1.6, at: [-420, -40, 260] },
    { t: 6.2, at: [0, 0, 0] },
  ])
  const when = { t: 1, dz: 700 }
  const poster = { picture: anime.pictureUrl, title: name }
  // Where the words begin. They come when the pictures have left that place.
  const left = landscape ? 1160 : 916
  // Any scene's cloud can lie behind them: this darkens the sky there, and none of the pictures, which
  // stand in front of it.
  const dark = view.spot(left + 264, 520, -600)
  return {
    key: 'topMovie',
    name: 'Top movie',
    view,
    ready: 7,
    spoken: spoken(`Your favourite movie: ${name}, ${anime.myScore}`),
    nebulae: [cloud('t', -4200, -400, -10000, 15000, 0.6)],
    World: (
      <>
        <WorldPool className="ipool" at={view.worldPool({ x: dark.x, y: dark.y, z: -600, w: 1300 / dark.scale, h: 1000 / dark.scale }, { t: 4.4, o: 1 })} />
        <Landscape
          className="kb"
          at={view.landscape({ sx: 520, sy: 470, sw: 1040, z: -420 }, when)}
          picture={landscape}
          large
          without={<Card at={view.card({ sx: 580, sy: 500, sw: 460, z: -60 }, when)} {...poster} />}
        />
        {landscape && <Card className="before" at={view.card({ sx: 935, sy: 560, sw: 320, z: -60 }, when)} {...poster} />}
      </>
    ),
    Type: named(view, { x: left, kick: 'Your favourite movie', anime, width: landscape ? 656 : 900, t: 4.8 }),
  }
}
