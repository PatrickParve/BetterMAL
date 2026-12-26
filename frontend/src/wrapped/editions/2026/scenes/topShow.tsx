import type { WrappedStoryDto } from '../../../../api/types.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Landscape, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Anime, Cast } from '../cast.ts'
import { cloud, type Scene } from '../scene.ts'
import { alsoWon, spoken, titleOf } from '../words.ts'

// 14, script 759-776: what else the top show won, line by line, and then the way through its pictures
// to the show itself.

// Beside the way.
const STILLS = [
  [-950, -330],
  [980, 360],
  [-930, 380],
  [960, -350],
]

// When each line comes, the last of them the reveal, and when the view arrives (design.md D5).
export function pace(lines: number): { starts: number[]; arrives: number } {
  const apart = lines <= 3 ? 2.6 : lines === 4 ? 2.4 : 2.2
  const starts = Array.from({ length: lines + 1 }, (_, i) => 1.3 + apart * i)
  return { starts, arrives: Math.max(7, starts[lines] + 2.45) }
}

// What stands beside a show's pictures, its left edge at `x`: what it is, its title, my score. Top
// movie has the same.
export function named(view: View, { x, kick, anime, width, t }: { x: number; kick: string; anime: Anime; width: number; t: number }) {
  const title = fitText(titleOf(anime), { width, height: 206, size: 70, smallest: 44, leading: 0.98 }, DISPLAY)
  // Its middle stays where it is for a title of two lines.
  const up = (title.height - 137.2) / 2
  return (
    <>
      <Pool at={view.pool({ sx: x + 316, sy: 470, w: 900, h: 820 }, { t })} />
      <Words className="kick sx" at={view.words({ sx: x + 8, sy: 292 - up }, { t: t + 0.2 })}>
        {kick}
      </Words>
      <Words className="dsp" at={view.words({ sx: x, sy: 338 - up, size: title.size, leading: 0.98 }, { t: t + 0.4 })} lines={title.lines} />
      <Words className="dsp it ver" at={view.words({ sx: x - 6, sy: 382.8 - up + title.height, size: 210 }, { t: t + 0.8 })}>
        {anime.myScore}
      </Words>
    </>
  )
}

export function topShow(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!cast.topShow) return null
  const { stills } = cast
  const { anime, landscape, won } = cast.topShow
  const lines = [...alsoWon(won), `Your top show of ${story.year}.`]
  const { starts, arrives } = pace(lines.length - 1)

  const long = Math.max(2600, 1960 * (stills.length + 1))
  const view = new View([
    { t: 1.6, at: [0, 0, 0] },
    { t: 3.4, at: [0, 0, -260], stop: true },
    { t: arrives, at: [0, 0, -long] },
  ])
  // Evenly from the first still to the last.
  const depth = (i: number) => (stills.length === 1 ? -(long + 300) / 2 : -1800 - ((long - 3300) * i) / (stills.length - 1))
  // The show itself comes in sight on the way, or with the last words where there is none.
  const inSight = (z: number, far: number) => (stills.length > 0 ? view.whenAt(z + far) : arrives - 3)

  return {
    key: 'topShow',
    name: 'Top show',
    view,
    ready: arrives + 1,
    spoken: spoken(...lines.slice(0, -1), `${lines[lines.length - 1].slice(0, -1)}: ${titleOf(anime)}, ${anime.myScore}`),
    nebulae: [cloud('e', 0, 0, -16000, 14000, 0.8), cloud('v', -3600, -2200, -20000, 16000, 0.6)],
    World: (
      <>
        {stills.map((picture, i) => {
          const [x, y] = STILLS[i]
          const z = depth(i)
          const when = { t: Math.max(1.5, view.whenAt(z + 3900) - 0.2), dz: 1200, gone: view.whenAt(z + 380) }
          return <Landscape key={picture} className="fo" at={view.landscape({ x, y, z, w: 1200 }, when)} picture={picture} />
        })}
        <Landscape
          className="kb"
          at={view.landscape({ sx: 1400, sy: 470, sw: 1040, z: -long - 420 }, { t: inSight(-long - 420, 3320), dz: 1600 })}
          picture={landscape}
          large
        />
        <Card
          at={view.card(landscape ? { sx: 985, sy: 560, sw: 320, z: -long - 60 } : { sx: 1340, sy: 500, sw: 460, z: -long - 60 }, { t: inSight(-long - 60, 4660), dz: 1600 })}
          picture={anime.pictureUrl}
          title={titleOf(anime)}
        />
      </>
    ),
    Type: (
      <>
        <Pool className="sxx ipool" at={view.pool({ sx: 960, sy: 540, w: 1800, h: 520 }, { t: 1, o: 1, gone: arrives - 0.85 })} />
        {lines.map((line, i) => (
          <Words
            key={line}
            className="dsp sxx shd"
            at={view.words({ sx: 960, sy: 540, size: 100 }, { t: starts[i], gone: i < lines.length - 1 ? starts[i + 1] - 0.2 : arrives - 0.9 }, { ax: '-50%', ay: '-50%' })}
          >
            {line}
          </Words>
        ))}
        {named(view, { x: 104, kick: `Your top show of ${story.year}`, anime, width: landscape ? 690 : 900, t: arrives - 0.6 })}
      </>
    ),
  }
}
