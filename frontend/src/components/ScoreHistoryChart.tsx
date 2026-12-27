import { useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react'
import { Link } from 'react-router-dom'
import { pickDisplayTitle } from '../utils/anime.ts'
import {
  CAPTION,
  END_DOT_SIZE,
  EPISODE,
  GRAPH_HEIGHT,
  PICTURE,
  PLOT,
  SEASON_RING_SIZE,
  SMALL_DOT_SIZE,
  areaPath,
  captionDetails,
  describeHistory,
  formatDayMonth,
  formatScore,
  layoutHistory,
  linePath,
  nearestIndex,
  plotWidthIn,
  type ScoreHistoryDay,
} from '../utils/scoreHistoryChart.ts'
import { PosterPicture } from './PosterPicture.tsx'
import './ScoreHistoryChart.css'

type ScoreHistoryChartProps = {
  /** At least one. */
  days: ScoreHistoryDay[]
  /** The date being read, or null at rest. */
  picked: string | null
  /** What stands above the graph, as one string: the value a screen reader hears. */
  valueText: string
  onPick: (date: string | null) => void
}

// A wide first point reaches this far left of the plot, and is pointed at there too.
const OVERHANG = 4

// The score history graph (redesign-score-history design.md D1, D9-D11), drawn by
// hand: this measures its width, draws what layoutHistory returns and says which
// date is pointed at, focused or stepped to. The graph itself is one slider laid
// over the drawing, and the seasons' pictures are links after it. Colours come from
// --mal, --border, --text, --text-h and --bg, so both themes follow.
export function ScoreHistoryChart({ days, picked, valueText, onPick }: ScoreHistoryChartProps) {
  const boxRef = useRef<HTMLDivElement>(null)
  const [boxWidth, setBoxWidth] = useState(0)

  // Measured before the first paint, so the graph is never drawn at a
  // placeholder width and then corrected.
  useLayoutEffect(() => {
    const box = boxRef.current
    if (!box) return
    setBoxWidth(box.clientWidth)
    const observer = new ResizeObserver(() => setBoxWidth(box.clientWidth))
    observer.observe(box)
    return () => observer.disconnect()
  }, [])

  const plotWidth = plotWidthIn(boxWidth)
  const graph = useMemo(() => layoutHistory(days, plotWidth), [days, plotWidth])

  const last = days.length - 1
  const pickedIndex = days.findIndex((day) => day.date === picked)
  const pickedDay = pickedIndex === -1 ? null : graph.days[pickedIndex]
  // A date whose own point is drawn needs no other to show where it is.
  const hasPoint = [...graph.episodes, ...graph.seasons].some((point) => point.date === picked)

  function pointAt(event: PointerEvent<HTMLDivElement>) {
    const left = event.currentTarget.getBoundingClientRect().left + OVERHANG
    const xs = graph.days.map((day) => day.x)
    onPick(days[nearestIndex(xs, event.clientX - left)].date)
  }

  function step(event: KeyboardEvent<HTMLDivElement>) {
    // With one of these held, the arrows and Home are the browser's own: back, or the page's top.
    if (event.altKey || event.ctrlKey || event.metaKey) return
    // At rest the reading stands past the last date, so either arrow starts there.
    const from = pickedIndex === -1 ? days.length : pickedIndex
    const to = { ArrowLeft: Math.max(from - 1, 0), ArrowRight: Math.min(from + 1, last), Home: 0, End: last }[event.key]
    if (to === undefined) return
    event.preventDefault()
    onPick(days[to].date)
  }

  return (
    <div ref={boxRef} className="score-history-chart" style={{ height: graph.height }}>
      {boxWidth > 0 && (
        <>
          <svg className="score-history-chart__svg" width={boxWidth} height={graph.height} aria-hidden="true">
            <g transform={`translate(${PLOT.left},${PLOT.top})`}>
              {graph.ticks.map(({ value, y }) => (
                <g key={value}>
                  <line className="score-history-chart__grid" x2={plotWidth} y1={y} y2={y} />
                  <text className="score-history-chart__tick" x={-9} y={y} dy="0.33em" textAnchor="end">
                    {formatScore(value)}
                  </text>
                </g>
              ))}

              {graph.years.map(({ year, x, labelX, anchor }) => (
                <g key={year}>
                  <line className="score-history-chart__year-line" x1={x} x2={x} y1={-16} y2={PLOT.height} />
                  <text className="score-history-chart__year" x={labelX} y={-8} textAnchor={anchor}>
                    {year}
                  </text>
                </g>
              ))}

              <path className="score-history-chart__fill" d={areaPath(graph.line)} />
              <line className="score-history-chart__axis" x2={plotWidth} y1={PLOT.height} y2={PLOT.height} />

              {graph.seasons.flatMap(({ date, x, leader }) =>
                leader.map(({ from, to }) => (
                  <line key={`${date} ${from}`} className="score-history-chart__leader" x1={x} x2={x} y1={from} y2={to} />
                )),
              )}

              {pickedDay && (
                <line className="score-history-chart__picked-line" x1={pickedDay.x} x2={pickedDay.x} y1={-6} y2={PLOT.height} />
              )}

              <path className="score-history-chart__line" d={linePath(graph.line)} />

              {graph.end && <circle className="score-history-chart__dot" cx={graph.end.x} cy={graph.end.y} r={END_DOT_SIZE / 2} />}

              {/* Under the points, so it never covers a neighbour's number. */}
              {pickedDay && !hasPoint && (
                <circle className="score-history-chart__dot" cx={pickedDay.x} cy={pickedDay.y} r={END_DOT_SIZE / 2} />
              )}

              {graph.episodes.map(({ date, x, y, label, width }) => {
                const state = date === picked ? ' score-history-chart__episode--picked' : ''
                if (label === null) {
                  return <circle key={date} className={`score-history-chart__episode${state}`} cx={x} cy={y} r={SMALL_DOT_SIZE / 2} />
                }
                return (
                  <g key={date} className={`score-history-chart__episode${state}`}>
                    <rect x={x - width / 2} y={y - EPISODE.height / 2} width={width} height={EPISODE.height} rx={EPISODE.height / 2} />
                    <text x={x} y={y} dy="0.35em" textAnchor="middle">
                      {label}
                    </text>
                  </g>
                )
              })}

              {graph.seasons.map(({ date, x, y }) => (
                <circle key={date} className="score-history-chart__season" cx={x} cy={y} r={SEASON_RING_SIZE / 2} />
              ))}

              {graph.dates.map(({ date, x }) => (
                <text
                  key={date}
                  className={`score-history-chart__date${date === picked ? ' score-history-chart__date--picked' : ''}`}
                  x={x}
                  y={PLOT.height + 18}
                  textAnchor="middle"
                >
                  {formatDayMonth(date)}
                </text>
              ))}
            </g>
          </svg>

          <div
            className="score-history-chart__plot"
            style={{ left: PLOT.left - OVERHANG, height: GRAPH_HEIGHT }}
            role="slider"
            tabIndex={0}
            aria-label={describeHistory(days)}
            aria-valuemin={0}
            aria-valuemax={last}
            aria-valuenow={pickedIndex === -1 ? last : pickedIndex}
            aria-valuetext={valueText}
            onPointerDown={pointAt}
            onPointerMove={pointAt}
            onPointerLeave={() => onPick(null)}
            onKeyDown={step}
            onBlur={() => onPick(null)}
          />

          {graph.pictures.map(({ marker, left, top, caption }) => {
            const title = pickDisplayTitle(marker.title, marker.englishTitle)
            const isLeft = caption?.side === 'left'
            return (
              <Link
                key={marker.animeId}
                to={`/anime/${marker.animeId}`}
                className={`score-history-chart__season-link${isLeft ? ' score-history-chart__season-link--left' : ''}`}
                style={{
                  top: PLOT.top + top,
                  maxWidth: PICTURE.width + (caption ? CAPTION.gap + caption.width : 0),
                  ...(isLeft ? { right: boxWidth - PLOT.left - left - PICTURE.width } : { left: PLOT.left + left }),
                }}
                title={title}
                aria-label={title}
                onPointerEnter={() => onPick(marker.date)}
                onPointerLeave={() => onPick(null)}
                onFocus={() => onPick(marker.date)}
                onBlur={() => onPick(null)}
              >
                <PosterPicture src={marker.pictureUrl} className="score-history-chart__picture" tier="tile" loading="lazy" />
                {caption && (
                  <span className="score-history-chart__caption">
                    <span className="score-history-chart__caption-title" style={{ WebkitLineClamp: caption.titleLines }}>
                      {title}
                    </span>
                    <span>{captionDetails(marker)}</span>
                  </span>
                )}
              </Link>
            )
          })}
        </>
      )}
    </div>
  )
}
