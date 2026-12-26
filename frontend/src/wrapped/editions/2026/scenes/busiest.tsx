import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { formatIsoDayWithWeekday } from '../../../../utils/anime.ts'
import { DISPLAY, fitText } from '../../../pieces/fitText.ts'
import { Card, Pool, Words } from '../../../pieces/pieces.tsx'
import { CARD_HEIGHT, View } from '../../../pieces/place.ts'
import type { Cast } from '../cast.ts'
import { CENTRED, cloud, type Scene } from '../scene.ts'
import { clock, counted, more, spoken, titleOf } from '../words.ts'

// 6, script 545-571: the day with the most time, and its anime by the time each took.

const GAP = 36
const BASE = 700
// The middle of the row, where the script's four cards have it, and as far as it may go.
const MIDDLE = 1337
const RIGHT = 1860

// How wide each card is: its area follows its time, but none is too narrow for its title (design.md
// D4), and together they stay clear of the words.
export function widths(minutes: number[]): number[] {
  // Without the top show, which isn't told yet, all that is left of a day can be a short of 0 whole minutes.
  const most = Math.max(1, minutes[0])
  const wide = minutes.map((one) => Math.max(120, 310 * Math.sqrt(one / most)))
  const room = 1070 - GAP * (wide.length - 1)
  const smaller = Math.min(1, room / wide.reduce((sum, one) => sum + one, 0))
  return wide.map((one) => Math.max(120, one * smaller))
}

export function busiest(story: WrappedStoryDto, cast: Cast): Scene | null {
  const day = story.busiestDay
  if (!day || cast.busiest.length === 0) return null
  const view = new View(
    [
      { t: 1.6, at: [0, 0, 900] },
      { t: 5.4, at: [0, 0, 0] },
    ],
    0.7,
  )
  const sizes = widths(cast.busiest.map(({ minutes }) => minutes))
  const all = sizes.reduce((sum, one) => sum + one, 0) + GAP * (sizes.length - 1)
  const left = Math.min(MIDDLE - all / 2, RIGHT - all)
  const cards = cast.busiest.map(({ anime, minutes, episodes }, i) => {
    const sw = sizes[i]
    const sx = left + sizes.slice(0, i).reduce((sum, one) => sum + one + GAP, 0) + sw / 2
    const title = fitText(titleOf(anime), { width: sw + 24, height: 146, size: 22, smallest: 18, leading: 1.1 }, DISPLAY)
    return { anime, minutes, episodes: counted(episodes, 'episode'), sx, sw, high: sw * CARD_HEIGHT, title }
  })
  const lastCard = cards[cards.length - 1]
  const others = more(day.count - cards.length)
  const time = clock(day.minutes)
  const date = formatIsoDayWithWeekday(day.date)
  const episodes = counted(day.episodes, 'episode')
  return {
    key: 'busiest',
    name: 'Busiest day',
    view,
    ready: 5.8,
    spoken: spoken(
      `Your busiest day: ${time}`,
      date,
      episodes,
      ...cards.map((card) => [titleOf(card.anime), clock(card.minutes), card.episodes].filter(Boolean).join(', ')),
      others,
    ),
    figure: ['Busiest day', time],
    nebulae: [cloud('t', -2600, -1200, -11000, 15000, 0.55)],
    World: cards.map(({ anime, sx, sw, high }, i) => (
      <Card
        key={anime.animeId}
        at={view.card({ sx, sy: BASE - high / 2, sw, z: -110 * i }, { t: 1.1 + 0.3 * i, dz: 1100 })}
        picture={anime.pictureUrl}
        title={titleOf(anime)}
      />
    )),
    Type: (
      <>
        {cards.map(({ anime, minutes, episodes: watched, sx, title }, i) => (
          <Fragment key={anime.animeId}>
            <Words className="dsp it blu" at={view.words({ sx, sy: BASE + 22, size: 30 }, { t: 3.3 + 0.12 * i }, CENTRED)}>
              {clock(minutes)}
            </Words>
            <Words className="dsp mid" at={view.words({ sx, sy: BASE + 60, size: title.size, leading: 1.1 }, { t: 3.4 + 0.12 * i }, CENTRED)} lines={title.lines} />
            <Words className="lbl dim" at={view.words({ sx, sy: BASE + 70 + title.height, size: 12 }, { t: 3.5 + 0.12 * i }, CENTRED)}>
              {watched}
            </Words>
          </Fragment>
        ))}
        {others && (
          <Words className="dsp it blu" at={view.words({ sx: lastCard.sx, sy: BASE - lastCard.high - 18, size: 30 }, { t: 3.9 }, { ax: '-50%', ay: '-100%' })}>
            {others}
          </Words>
        )}
        <Pool at={view.pool({ sx: 470, sy: 480, w: 1080, h: 780 }, { t: 2.2, o: 0.8 })} />
        <Words className="kick sx" at={view.words({ sx: 128, sy: 314 }, { t: 2.4 })}>
          Your busiest day
        </Words>
        <Words className="dsp" at={view.words({ sx: 112, sy: 350, size: 200 }, { t: 2.6 })}>
          {time.split(' ').map((part, i) =>
            i % 2 ? (
              <span key={i} className="u">
                {part}
              </span>
            ) : (
              `${i ? ' ' : ''}${part}`
            ),
          )}
        </Words>
        <Words className="lbl" at={view.words({ sx: 128, sy: 548, size: 19 }, { t: 3 })}>
          {date}
        </Words>
        <Words className="dsp it" at={view.words({ sx: 124, sy: 584, size: 60 }, { t: 3.2 })}>
          {episodes}
        </Words>
      </>
    ),
  }
}
