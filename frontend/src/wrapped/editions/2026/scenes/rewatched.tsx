import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, Words } from '../../../pieces/pieces.tsx'
import { View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { cloud, widthOf, type Scene } from '../scene.ts'
import { counted, more, spoken, times, titleOf } from '../words.ts'

// 13, script 730-757: what I watched again, on an orbit beside the list of it.

// The orbit, which the edition's stylesheet goes round once in 24 s, and how wide its cards are, by how
// many there are.
const ORBIT = { x: 520, y: -10, z: -480, across: 520, deep: 430, lap: 24 }
const WIDTHS = [340, 340, 340, 290, 260]
// The list's room beside it.
const LIST = { left: 122, width: 668, top: 492, bottom: 984 }

export function rewatched(story: WrappedStoryDto, cast: Cast): Scene | null {
  if (!story.rewatched || cast.rewatched.length === 0) return null
  const view = new View([
    { t: 1.6, at: [260, -30, 700] },
    { t: 7, at: [0, 0, 0] },
  ])
  const total = counted(story.rewatched.count, 'anime')
  const others = more(story.rewatched.count - cast.rewatched.length)
  const rows = cast.rewatched.map(({ anime, times: often }) => {
    const score = String(anime.myScore ?? '')
    const width = LIST.width - widthOf(` ${score}`, 32, DISPLAY)
    const title = fitText(titleOf(anime), { width, height: 2 * 24 * 0.95, size: 32, smallest: 20, leading: 0.95 }, DISPLAY)
    const note = often ? `Rewatched ${times(often)}` : ''
    return { anime, score, title, note, high: title.height + (note ? 30 : 0) }
  })
  // The lines close up where no number of times is known, and when there are many.
  const high = rows.reduce((sum, row) => sum + row.high, others ? 29 : 0)
  const gaps = rows.length - (others ? 0 : 1)
  const gap = Math.min(rows.some(({ note }) => note) ? 47.6 : 32, (LIST.bottom - LIST.top - high) / Math.max(1, gaps))
  const tops = rows.map((_, i) => LIST.top + rows.slice(0, i).reduce((sum, row) => sum + row.high + gap, 0))
  return {
    key: 'rewatched',
    name: 'Rewatched',
    view,
    ready: 7.4,
    spoken: spoken(`Anime you rewatched: ${total}`, ...rows.map(({ anime, score, note }) => [titleOf(anime), score, note.toLowerCase()].filter(Boolean).join(', ')), others),
    nebulae: [cloud('t', -2400, 1600, -11000, 15000, 0.65)],
    World: rows.map(({ anime }, i) => {
      const round = i / rows.length
      const [x, z] = [ORBIT.x + ORBIT.across * Math.cos(2 * Math.PI * round), ORBIT.z + ORBIT.deep * Math.sin(2 * Math.PI * round)]
      return (
        // Where it starts, and as far into its lap.
        <div key={anime.animeId} className="w-grp orbit" style={{ transform: `translate3d(${x.toFixed(1)}px,${ORBIT.y}px,${z.toFixed(1)}px)`, animationDelay: `${-ORBIT.lap * round}s` }}>
          <Card at={view.card({ x: 0, y: 0, z: 0, w: WIDTHS[rows.length - 1] }, { t: 1.4 + 0.3 * i })} picture={anime.pictureUrl} title={titleOf(anime)} />
        </div>
      )
    }),
    Type: (
      <>
        <Pool at={view.pool({ sx: 470, sy: 520, w: 1100, h: 860 }, { t: 2.6, o: 0.8 })} />
        <Words className="kick sx" at={view.words({ sx: LIST.left, sy: 206 }, { t: 2.8 })}>
          Anime you rewatched
        </Words>
        <Words className="dsp" at={view.words({ sx: 106, sy: 246, size: 190 }, { t: 3 })}>
          {total}
        </Words>
        {rows.map(({ anime, score, title, note }, i) => (
          <Fragment key={anime.animeId}>
            <Words className="dsp" at={view.words({ sx: LIST.left, sy: tops[i], size: title.size, leading: 0.95 }, { t: 3.6 + 0.2 * i })}>
              {title.lines.map((line, k) => (
                <Fragment key={k}>
                  {k > 0 && <br />}
                  {line}
                </Fragment>
              ))}{' '}
              <span className="ver">{score}</span>
            </Words>
            {note && (
              <Words className="lbl blu" at={view.words({ sx: LIST.left + 2, sy: tops[i] + title.height + 11.6, size: 15 }, { t: 3.7 + 0.2 * i })}>
                {note}
              </Words>
            )}
          </Fragment>
        ))}
        {others && (
          <Words className="dsp it blu" at={view.words({ sx: LIST.left, sy: tops[rows.length - 1] + rows[rows.length - 1].high + gap, size: 30 }, { t: 3.6 + 0.2 * rows.length })}>
            {others}
          </Words>
        )}
      </>
    ),
  }
}
