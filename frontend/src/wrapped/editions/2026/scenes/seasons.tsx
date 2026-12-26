import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { seasonLabel } from '../../../../utils/anime.ts'
import type { Point } from '../../../engine/camera.ts'
import { DISPLAY, LABEL, fitText } from '../../../pieces/fitText.ts'
import { Card, Foot, Landscape, Shade, TitleCard, Words, WorldPool } from '../../../pieces/pieces.tsx'
import { View, type Key } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, widthOf, type Scene } from '../scene.ts'
import { spoken, titleOf } from '../words.ts'

// 11, script 682-708: a stop at each season's favourite, then back until all of them are there.

// Where they stand, by how many there are (design.md D4), each as large as the screen.
const PLACES: [number, number][][] = [
  [[0, 0]],
  [[-984, 0], [984, 0]],
  [[-984, -564], [984, -564], [0, 564]],
  [[-984, -564], [984, -564], [-984, 564], [984, 564]],
]
// One without a landscape shows its poster, to the right of its words, which then have a pool of their
// own. The sky is at its brightest in the middle of the four.
const POSTER = { aside: 480, w: 560 }
// When its landscape can't be had the poster stands there too, but the words may be as wide as they are on
// a landscape.
const INSTEAD = { aside: 700, w: 440 }

const arrives = (i: number) => 5.1 + 4.5 * i
const STAYS = 3.4

// The season, the title and my score in the corner of a landscape: how large on its stop, and how large
// where all of them stand together. Each comes `after` the one above it.
const LARGE = { note: 30, toTitle: 50, size: 70, smallest: 44, toScore: 8, beneath: 62, after: 0.15 }
const SMALL = { note: 13, toTitle: 22, size: 30, smallest: 20, toScore: 4, beneath: 40, after: 0.1 }

interface Corner {
  left: number
  bottom: number
  width: number
}

function corner(note: string, name: string, score: string, { left, bottom, width }: Corner, look: typeof LARGE) {
  const title = fitText(name, { width, height: 3 * look.size, size: look.size, smallest: look.smallest, leading: 1 }, DISPLAY)
  const top = bottom - (look.toTitle + title.height + look.toScore + look.beneath)
  const right = left + Math.max(widthOf(note, look.note, LABEL), title.width, widthOf(score, look.size, DISPLAY))
  return { note, title, score, look, left, top, right }
}

function cornerWords(view: View, { note, title, score, look, left, top }: ReturnType<typeof corner>, { soft, colour, t, gone }: { soft: 'sx' | 'sxx'; colour: string; t: number; gone?: number }) {
  // The large words have a hair between their left edges, by which they look even.
  const even = look === LARGE ? 2 : 0
  return (
    <>
      <Words className={`lbl ${soft}${colour}`} at={view.words({ sx: left + even, sy: top, size: look.note }, { t, gone })}>
        {note}
      </Words>
      <Words className={`dsp ${soft}`} at={view.words({ sx: left, sy: top + look.toTitle, size: title.size, leading: 1 }, { t: t + look.after, gone })} lines={title.lines} />
      <Words className={`dsp it ver ${soft}`} at={view.words({ sx: left, sy: top + look.toTitle + title.height + look.toScore, size: look.size }, { t: t + 2 * look.after, gone })}>
        {score}
      </Words>
    </>
  )
}

export function seasons(story: WrappedStoryDto, cast: Cast): Scene | null {
  const shown = cast.seasons.slice(0, 4)
  if (shown.length === 0) return null
  const places = PLACES[shown.length - 1]
  const isOne = shown.length === 1
  const keys: Key[] = [
    { t: 1.6, at: [0, 0, 3400] },
    { t: 3.9, at: [0, 0, 3050], stop: true },
  ]
  places.forEach(([x, y], i) => {
    // From one to the next in an arc, a little further off.
    if (i > 0) keys.push({ t: arrives(i) - 0.55, at: [(places[i - 1][0] + x) / 2, (places[i - 1][1] + y) / 2, 420] })
    keys.push({ t: arrives(i), at: [x, y, 0], stop: true }, { t: arrives(i) + STAYS, at: [x, y, -70], stop: true })
  })
  const back = arrives(shown.length - 1) + 5.6
  if (!isOne) keys.push({ t: back, at: [0, 0, 2100] })
  const view = new View(keys)

  const parts = shown.map(({ season, anime, landscape }, i) => {
    const [x, y] = places[i]
    const name = titleOf(anime)
    const note = `${seasonLabel(season)} ${story.year}`
    const score = String(anime.myScore ?? '')
    const lowerLeft = view.seen(x - 960, y + 540, 0)
    return {
      anime,
      landscape,
      x,
      y,
      note,
      said: [`${note}: ${name}`, score].filter(Boolean).join(', '),
      stop: [x, y, -70] as Point,
      t: arrives(i),
      gone: isOne ? undefined : arrives(i) + STAYS - 0.5,
      large: corner(note, name, score, { left: 90, bottom: 996, width: 980 }, LARGE),
      small: corner(note, name, score, { left: lowerLeft.sx + 26, bottom: lowerLeft.sy - 24, width: landscape ? 560 : 430 }, SMALL),
    }
  })
  return {
    key: 'seasons',
    name: 'Season favourites',
    view,
    ready: isOne ? arrives(0) + STAYS + 0.4 : back + 0.4,
    spoken: spoken('Season favourites', ...parts.map(({ said }) => said)),
    nebulae: [cloud('t', 0, 0, -14000, 20000, 0.45)],
    World: parts.map(({ anime, landscape, x, y, stop, t, gone, large, small }, i) => {
      const at = { x, y, z: 0, w: 1920 }
      const when = { t: 0.7 + 0.12 * i, dz: 1200 }
      const [corner, end] = [view.spot(large.left, large.top, 0, stop), view.spot(large.right, 996, 0, stop)]
      const pool = { x: (corner.x + end.x) / 2, y: (corner.y + end.y) / 2, z: -20, w: 2.6 * (end.x - corner.x) + 160, h: 2.6 * (end.y - corner.y) + 160 }
      const { aside, w } = landscape ? INSTEAD : POSTER
      const poster = (
        <>
          <WorldPool className="ipool" at={view.worldPool(pool, { t: when.t, o: 1 })} />
          <Card at={view.card({ ...at, x: x + aside, w }, when)} picture={anime.pictureUrl} title={titleOf(anime)} />
        </>
      )
      return (
        <Landscape key={i} at={view.landscape(at, when)} picture={landscape} large without={poster}>
          <Shade at={view.shade(at, large, { t: t - 0.4, gone: gone && gone + 0.05 }, stop)} goes={!isOne} />
          {!isOne && <Shade at={view.shade(at, small, { t: back - 0.8 })} />}
        </Landscape>
      )
    }),
    Type: (
      <>
        <TitleCard
          view={view}
          big="Season favourites"
          small={isOne ? `Your favourite of ${shown[0].season} ${story.year}` : `Your favourite from each season of ${story.year}`}
          t={1.4}
          until={3.8}
        />
        {parts.map(({ landscape, t, gone, large, small }, i) => (
          <Fragment key={i}>
            {landscape && <Foot at={view.foot({ t: t - 0.4, gone: gone && gone + 0.05 })} goes={!isOne} />}
            {cornerWords(view, large, { soft: isOne ? 'sx' : 'sxx', colour: '', t: t - 0.3, gone })}
            {!isOne && cornerWords(view, small, { soft: 'sx', colour: ' ivo', t: back - 0.7 + 0.1 * i })}
          </Fragment>
        ))}
      </>
    ),
  }
}
