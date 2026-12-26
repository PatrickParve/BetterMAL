import { Fragment } from 'react'
import type { WrappedStoryDto } from '../../../../api/types.ts'
import { formatIsoDay, LONG_MONTHS, SHORT_MONTHS } from '../../../../utils/anime.ts'
import type { Point } from '../../../engine/camera.ts'
import { P } from '../../../engine/curves.ts'
import { DISPLAY, DISPLAY_ITALIC, LABEL, fitText } from '../../../pieces/fitText.ts'
import { MonthCard, Words, WorldPool, WorldWords } from '../../../pieces/pieces.tsx'
import { View, type Key } from '../../../pieces/place.ts'
import { CENTRED, clamp, cloud, widthOf, type Scene } from '../scene.ts'
import { counted, dotted, spoken, titleOf } from '../words.ts'

// 3, script 446-484: a stack of small cards for every month, passed one by one, then the whole row.

const APART = 260
const CARD = { w: 150, h: 213 }
// Where the stacks stand, and how much higher and deeper each card is than the one before it.
const GROUND = 300
const UP = 52
const BACK = 40
// So many cards may stand at full steps. The steps of a higher stack shrink to its height.
const HIGHEST = 16
const MOST = 400

// How large the front cards are seen at the end (design.md D4): as large as the row, 1,690 px, and the
// tallest stack, from 735 px up to 281, let them be. That is half their size for a full year. No
// larger than their small pictures are sharp.
const closest = (columns: number, steps: number) => Math.min(1690 / (APART * columns), 454 / (CARD.h + 18 + 45.1 * steps), 1.1)

// The anime that get a card, all or 400 of them, evenly over the year, with its first and its last.
function carded(ids: number[]): Set<number> {
  if (ids.length <= MOST) return new Set(ids)
  return new Set(Array.from({ length: MOST }, (_, i) => ids[Math.round((i * (ids.length - 1)) / (MOST - 1))]))
}

export function months(story: WrappedStoryDto): Scene | null {
  if (!story.months) return null
  const { first, last, biggestEpisodes } = story.months
  const byId = new Map(story.anime.map((one) => [one.animeId, one]))
  const filled = story.months.months.map((month, i) => ({ ...month, isBiggest: i === story.months?.biggestIndex }))
  while (filled.at(-1)?.animeIds.length === 0) filled.pop()
  while (filled[0]?.animeIds.length === 0) filled.shift()
  if (filled.length === 0) return null
  const withCard = carded(filled.flatMap((month) => month.animeIds))
  const stacks = filled.map((month, i) => {
    const cards = month.animeIds.filter((id) => withCard.has(id)).flatMap((id) => byId.get(id) ?? [])
    const steps = Math.min(cards.length, HIGHEST) - 1
    const closer = steps / Math.max(1, cards.length - 1)
    const height = (j: number) => ({ y: GROUND - CARD.h / 2 - UP * closer * j, z: -BACK * closer * j })
    const top = height(cards.length - 1)
    return { ...month, x: APART * (i - (filled.length - 1) / 2), cards, steps, height, count: { y: top.y - CARD.h / 2 - 18, z: top.z } }
  })

  // ---- past every stack, then back until the whole row is there
  const columns = stacks.length
  const size = closest(columns, Math.max(...stacks.map(({ steps }) => steps)))
  const whole: Point = [0, GROUND - 195 / size, P / size - P]
  const far = Math.max(0, stacks[columns - 1].x - 310)
  const passed = 1.6 + 0.5 * (columns - 1)
  const arrives = columns > 1 ? passed + 2.6 : 4.6
  const keys: Key[] = [
    { t: 1.6, at: [-far, -30, 200] },
    { t: passed, at: [far, -30, 200] },
    { t: arrives, at: whole },
  ]
  const view = new View(columns > 1 ? keys : [keys[0], keys[2]])
  // The words come when the view has stopped.
  const at = (t: number) => t + arrives - 10.2

  // ---- the biggest month, named over its stack, and the title where it is clear of that
  const biggest = stacks.find(({ isBiggest }) => isBiggest) ?? stacks[0]
  const biggestName = LONG_MONTHS[biggest.month - 1]
  const finished = [`${biggest.animeIds.length} finished`, counted(biggestEpisodes ?? 0, 'episode')]
  const over = view.seen(biggest.x, biggest.count.y, biggest.count.z)
  const half = Math.max(widthOf('Your biggest month', 16, LABEL), widthOf(biggestName, 104, DISPLAY_ITALIC), widthOf(dotted(...finished), 32, DISPLAY)) / 2
  const middle = clamp(over.sx, 44 + half, 1876 - half)
  // A line from the words down to the stack's count, unless they are close enough without.
  const leader = over.sy - 60 * over.scale - 5 - 228
  const wide = widthOf('Month by month', 88, DISPLAY_ITALIC)
  const left = middle - half < 118 + wide + 40 ? 1802 - wide : 118

  // ---- the first and the last, under the row's ends or, when it is short, beside their cards
  const under = view.seen(0, 460, 0).sy
  const isShort = columns * APART * size < 900
  const ends = [first && { ...first, name: 'First', stack: stacks[0] }, last && { ...last, name: 'Last', stack: stacks[columns - 1] }].flatMap((end, i) => {
    const anime = end && byId.get(end.animeId)
    if (!anime) return []
    const { x, height, cards } = end.stack
    const title = fitText(titleOf(anime), { width: 430, height: 98, size: 30, smallest: 20, leading: 1.08 }, DISPLAY)
    // Not always the stack's own first or last: the top show isn't named before its scene.
    const own = cards.indexOf(anime)
    const j = own < 0 && i ? cards.length - 1 : Math.max(0, own)
    const card = view.seen(x, height(j).y, height(j).z)
    const beside = 40 + (CARD.w / 2) * card.scale
    // Half-way down what shows of it over the card in front.
    const edge = (k: number) => view.seen(x, height(k).y - CARD.h / 2, height(k).z).sy
    const shown = (edge(j) + (j > 0 ? edge(j - 1) : view.seen(x, height(0).y + CARD.h / 2, height(0).z).sy)) / 2
    const place = isShort
      ? { sx: card.sx + (i ? beside : -beside), sy: shown - (30 + title.height) / 2, fromRight: i === 0 }
      : { sx: view.seen(x, 460, 0).sx + (i ? 70 : -70), sy: under + 22, fromRight: i > 0 }
    const note = `${end.name} · ${formatIsoDay(end.date)}`
    return [{ ...place, anime, title, note, wide: Math.max(title.width, widthOf(note, 16, LABEL)) }]
  })
  // Beside their cards they stand on the brightest of the sky, so there each has a pool, behind every card.
  const pools = !isShort ? [] : ends.map(({ sx, sy, fromRight, wide, title }) => {
    const { x, y, scale } = view.spot(sx + (fromRight ? -wide : wide) / 2, sy + (30 + title.height) / 2, -BACK * HIGHEST)
    return { x, y, z: -BACK * HIGHEST, w: (2.6 * wide + 80) / scale, h: (2.6 * (30 + title.height) + 60) / scale }
  })

  return {
    key: 'months',
    name: 'Month by month',
    view,
    ready: at(10.8),
    spoken: spoken(
      'Anime you finished, month by month',
      `Your biggest month: ${[biggestName, ...finished].filter(Boolean).join(', ')}`,
      ...ends.map(({ note, anime }) => `${note}: ${titleOf(anime)}`),
    ),
    nebulae: [cloud('t', 0, -2400, -12000, 18000, 0.6)],
    World: (
      <>
        {pools.map((pool, i) => (
          <WorldPool key={i} className="ipool" at={view.worldPool(pool, { t: at(9.6), o: 1 })} />
        ))}
        {stacks.map(({ year, month, x, cards, height, count, isBiggest, animeIds }, i) => (
          <Fragment key={i}>
            {cards.map((anime, j) => {
              const isEnd = anime.animeId === first?.animeId || anime.animeId === last?.animeId
              const card = { x, ...height(j), w: CARD.w }
              return (
                <MonthCard
                  key={anime.animeId}
                  className={isEnd ? 'hi' : isBiggest ? 'big' : undefined}
                  at={view.monthCard(card, 90 - card.z, { t: 1 + 0.36 * i + (0.045 * j * Math.min(cards.length, HIGHEST)) / cards.length }, widthOf(titleOf(anime), 14.5, DISPLAY))}
                  picture={anime.pictureUrl}
                  title={titleOf(anime)}
                />
              )
            })}
            {animeIds.length > 0 && (
              <>
                <WorldPool at={view.worldPool({ x, y: count.y - 26, z: count.z - 2, w: 230, h: 170 }, { t: 1.3 + 0.36 * i + 0.045 * Math.min(cards.length, HIGHEST) })} />
                <WorldWords className={`dsp${isBiggest ? ' ver' : ''}`} at={view.worldWords({ x, ...count, size: 60 }, { t: 1.3 + 0.36 * i + 0.045 * Math.min(cards.length, HIGHEST) }, { ay: '-100%' })}>
                  {animeIds.length}
                </WorldWords>
              </>
            )}
            <WorldWords className="lbl" at={view.worldWords({ x, y: 372, z: 0, size: 40 }, { t: 1 + 0.36 * i }, { ay: '0' })}>
              {SHORT_MONTHS[month - 1]}
            </WorldWords>
            {(i === 0 || month === 1) && (
              <>
                <WorldPool at={view.worldPool({ x, y: 445, z: -2, w: 240, h: 110 }, { t: 1 + 0.36 * i })} />
                <WorldWords className="lbl dim" at={view.worldWords({ x, y: 432, z: 0, size: 26 }, { t: 1 + 0.36 * i }, { ay: '0' })}>
                  {year}
                </WorldWords>
              </>
            )}
          </Fragment>
        ))}
        {/* Among the pictures and not on the screen, so that a card that is lifted comes before them. */}
        {leader >= 20 && <WorldWords className="ldr" at={view.worldLine({ sx: over.sx, sy: 228, z: biggest.count.z, sw: 1.5, sh: leader }, { t: at(10.3) })} />}
        {ends.map(({ note, title, sx, sy, fromRight }) => (
          <Fragment key={note}>
            <WorldWords className="lbl" at={view.worldWords({ sx, sy, z: 0, size: 16 }, { t: at(10) }, { ax: fromRight ? '-100%' : '0', ay: '0' })}>
              {note}
            </WorldWords>
            <WorldWords
              className={`dsp${fromRight ? ' end' : ''}`}
              at={view.worldWords({ sx, sy: sy + 30, z: 0, size: title.size, leading: 1.08 }, { t: at(10.15) }, { ax: fromRight ? '-100%' : '0', ay: '0' })}
              lines={title.lines}
            />
          </Fragment>
        ))}
      </>
    ),
    Type: (
      <>
        <Words className="kick sx" at={view.words({ sx: left + 4, sy: 56 }, { t: at(9.2) })}>
          Anime you finished
        </Words>
        <Words className="dsp it" at={view.words({ sx: left, sy: 96, size: 88 }, { t: at(9.4) })}>
          Month by month
        </Words>
        <Words className="lbl ver" at={view.words({ sx: middle, sy: 54, size: 16 }, { t: at(9.8) }, CENTRED)}>
          Your biggest month
        </Words>
        <Words className="dsp it" at={view.words({ sx: middle, sy: 80, size: 104 }, { t: at(9.95) }, CENTRED)}>
          {biggestName}
        </Words>
        {/* 6 px lower than in the script, clear of the tail of a "y" or a "g". */}
        <Words className="dsp" at={view.words({ sx: middle, sy: 186, size: 32 }, { t: at(10.1) }, CENTRED)}>
          {dotted(...finished)}
        </Words>
      </>
    ),
  }
}
