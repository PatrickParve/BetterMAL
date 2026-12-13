import {
  useCallback,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type Dispatch,
  type ReactNode,
  type RefObject,
  type SetStateAction,
} from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { getStudioPage, getStudioRanking } from '../api/client.ts'
import type { StudioAnimeDto, StudioEntryDto, StudioMineDto, StudioRankingRowDto } from '../api/types.ts'
import { AnimeCard } from '../components/AnimeCard.tsx'
import { FilterMultiSelect } from '../components/FilterMultiSelect.tsx'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { PosterPicture } from '../components/PosterPicture.tsx'
import { RankingOverlay } from '../components/RankingOverlay.tsx'
import { ScoreChip } from '../components/ScoreChip.tsx'
import { ScoreValue } from '../components/ScoreValue.tsx'
import { StudioSeal } from '../components/StudioSeal.tsx'
import { OrderTabs } from '../components/Taste/TasteBasisTabs.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { useScoreVisibility } from '../context/ScoreVisibilityContext.tsx'
import { useCompleteLastRow } from '../hooks/useCompleteLastRow.ts'
import { usePageData } from '../hooks/usePageData.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { useScrollReveal } from '../hooks/useScrollReveal.ts'
import { useStripScroll } from '../hooks/useStripScroll.ts'
import {
  formatRewatchTime,
  malStudioLinkHref,
  MEDIA_TYPE_FILTER_OPTIONS,
  mediaTypeLabel,
  STATUS_CLASS,
  STATUS_LABELS,
  studioLinkHref,
  studioPageHref,
} from '../utils/anime.ts'
import { watchedLink } from '../utils/myListLinks.ts'
import {
  bestUnseen,
  comingNext,
  currentlyAiring,
  DEFAULT_STUDIO_SHOW,
  DEFAULT_STUDIO_SORT,
  displayTitleOf,
  fanSlots,
  heroPosters,
  isStudioShow,
  isStudioSort,
  labelledYears,
  localIsoDay,
  myFavourites,
  premiereYear,
  showsMalScore,
  STUDIO_SHOW_OPTIONS,
  STUDIO_SORT_OPTIONS,
  stripLayout,
  stripWidth,
  studioGrid,
  studioTypeOptions,
  withoutHiddenNsfw,
  worksOftenWith,
  yearByYear,
  type StudioPartner,
  type StudioShow,
  type StudioSort,
  type YearBar,
} from '../utils/studioPage.ts'
import { offeredStudioOrders, STUDIO_ORDER_TABS, studioOrderRows, type StudioOrder } from '../utils/tasteRankings.ts'
import './StudioPage.css'

// The grid's reveal step, as on the Season and Year pages: four rows at six across.
const PAGE_SIZE = 24

// A studio's page (studio-pages, add-studio-pages design.md D1, D5): `/studio?name=`, the
// name exactly as MyAnimeList credits it. Keyed by the name, so another studio's page
// (a Works often with chip, a search pick, a Top studios row) mounts afresh, and Back to
// this one is a restore of this one alone.
export function StudioPage() {
  const [searchParams] = useSearchParams()
  const name = searchParams.get('name') ?? ''
  return <StudioPageView key={name} name={name} />
}

// One read from stored data alone, the page's figures and sections all drawn from it
// (design.md D3, D4). Hide NSFW applies here, before every section, so every count, the
// chart, the partners, the grid and its Type filter agree (design.md D8); the figures
// are about my entries, which are never hidden.
function StudioPageView({ name }: { name: string }) {
  const { data, loading, failed, retry } = usePageData(`studio:${name}`, () => getStudioPage(name))
  const { hideHentai } = useContentFilter()
  const anime = useMemo(() => (data ? withoutHiddenNsfw(data.anime, hideHentai) : []), [data, hideHentai])
  // The Top studios overlay, open on the order of the figure that opened it (design.md D12).
  const [rankingOrder, setRankingOrder] = useState<StudioOrder | null>(null)
  const ranking = useStudioRanking()

  let body: ReactNode
  if (name.trim() === '') body = <p className="studio-page__nothing">No studio is named here.</p>
  else if (data === null) {
    body = failed ? (
      <LoadFailedNotice what="this studio" onRetry={retry} />
    ) : (
      <LoadingNotice active={loading} className="studio-page__loading" />
    )
  } else if (anime.length === 0) body = <p className="studio-page__nothing">Nothing from this studio yet.</p>
  else body = <StudioSections name={name} anime={anime} hideNsfw={hideHentai} />

  return (
    <div className="studio-page">
      <StudioHero
        name={name}
        anime={anime}
        mine={data !== null && anime.length > 0 ? data.mine : null}
        onReadyRanking={ranking.load}
        onOpenRanking={(order) => {
          ranking.load()
          setRankingOrder(order)
        }}
      />
      {body}
      {rankingOrder !== null && (
        <StudioRankingOverlay
          name={name}
          initialOrder={rankingOrder}
          rows={ranking.rows}
          failed={ranking.failed}
          onRetry={ranking.retry}
          onClose={() => setRankingOrder(null)}
        />
      )}
    </div>
  )
}

// ---- the header (design.md D5) ------------------------------------------------------------

// The studio's own header in the studio family: its seal, its name large, and its links
// out beneath; a fan of its best-known posters on the right; and my figures for it along
// the foot, once the read is in.
function StudioHero({
  name,
  anime,
  mine,
  onReadyRanking,
  onOpenRanking,
}: {
  name: string
  anime: StudioAnimeDto[]
  mine: StudioMineDto | null
  onReadyRanking: () => void
  onOpenRanking: (order: StudioOrder) => void
}) {
  const named = name.trim() !== ''
  const posters = useMemo(() => heroPosters(anime), [anime])
  const slots = fanSlots(posters.length)
  return (
    <header className="studio-hero family--studio">
      <div className="studio-hero__identity">
        {named && <StudioSeal name={name} className="studio-hero__mark" />}
        <div className="studio-hero__titles">
          {named && <span className="studio-hero__eyebrow">Studio</span>}
          <h1 className="studio-hero__name">{named ? name : 'Studio'}</h1>
          {named && (
            <div className="studio-hero__links">
              <a
                href={malStudioLinkHref(name)}
                target="_blank"
                rel="noreferrer"
                className="studio-hero__link studio-hero__link--mal"
              >
                MyAnimeList
                <OutArrow />
              </a>
              <a
                href={studioLinkHref(name)}
                target="_blank"
                rel="noreferrer"
                className="studio-hero__link studio-hero__link--anilist"
              >
                AniList
                <OutArrow />
              </a>
            </div>
          )}
        </div>
      </div>
      {posters.length > 0 && (
        <div className="studio-hero__fan" aria-hidden="true">
          {posters.map((item, index) => (
            <span
              key={item.animeId}
              className="studio-hero__fan-card"
              style={{ '--slot': slots[index], '--depth': Math.abs(slots[index]) } as CSSProperties}
            >
              <PosterPicture
                src={item.pictureUrl}
                className="studio-hero__fan-picture"
                tier="tile"
                loading="eager"
                draggable={false}
              />
            </span>
          ))}
        </div>
      )}
      {mine && (
        <StudioStats
          name={name}
          mine={mine}
          listed={anime.length}
          onReadyRanking={onReadyRanking}
          onOpenRanking={onOpenRanking}
        />
      )}
    </header>
  )
}

// An arrow pointing up and out, beside a link that opens another site.
function OutArrow() {
  return (
    <svg className="studio-hero__link-arrow" viewBox="0 0 16 16" aria-hidden="true" focusable="false">
      <path d="M5 11 11 5M6.5 5H11v4.5" />
    </svg>
  )
}

// ---- the figures (studio-pages "The figures say …", design.md D5, D12) ----------------------

// Five compact figures along the header's foot, how much of the studio I have watched
// first and how I rate it last: Watched, Most watched, Time spent, My mean and Highest
// rated. Watched leads to my list; the three places open Top studios on their own order
// with this studio lit. Highest rated sits beside My mean and says how the two differ:
// its order ranks my mean weighted by how many I scored. Each figure reads its label
// first, so a screen reader says what a number is before saying it.
function StudioStats({
  name,
  mine,
  listed,
  onReadyRanking,
  onOpenRanking,
}: {
  name: string
  mine: StudioMineDto
  listed: number
  onReadyRanking: () => void
  onOpenRanking: (order: StudioOrder) => void
}) {
  const scored = mine.meanScore !== null
  // Top studios has something to show while any studio of mine is in it.
  const opens = mine.studioCount > 0
  const ready = opens ? onReadyRanking : undefined
  const open = (order: StudioOrder) => (opens ? () => onOpenRanking(order) : undefined)
  return (
    <div className="studio-hero__stats">
      <Stat
        label="Watched"
        value={
          <>
            {mine.watchedCount}
            <span className="studio-stat__of"> of {listed}</span>
          </>
        }
        to={mine.watchedCount > 0 ? watchedLink('studio', [name]) : undefined}
      />
      <Stat
        label={mine.countRank !== null ? 'Most watched' : 'Nothing watched yet'}
        value={mine.countRank !== null ? `#${mine.countRank}` : '—'}
        title={mine.countRank !== null ? `#${mine.countRank} of ${mine.studioCount} by anime watched` : undefined}
        onReady={ready}
        onOpen={open('count')}
      />
      <Stat
        label={mine.timeRank !== null ? `Time spent · #${mine.timeRank}` : 'Time spent'}
        value={formatRewatchTime(mine.watchedSeconds)}
        title={mine.timeRank !== null ? `#${mine.timeRank} of ${mine.timedStudioCount} by time spent` : undefined}
        onReady={ready}
        onOpen={open(mine.timedStudioCount > 0 ? 'time' : 'count')}
      />
      <Stat
        label={scored ? `My mean · ${mine.scoredCount} scored` : 'My mean'}
        value={scored ? mine.meanScore!.toFixed(2) : 'No score'}
        extra={
          scored &&
          mine.malMean !== null && (
            <span className="studio-stat__mal">
              MAL{' '}
              <span className="score--mal">
                <ScoreValue value={mine.malMean} completed={mine.malMeanSettled} />
              </span>
            </span>
          )
        }
      />
      <Stat
        label={mine.scoreRank !== null ? 'Highest rated · weighted by how many I scored' : 'Nothing scored yet'}
        value={mine.scoreRank !== null ? `#${mine.scoreRank}` : '—'}
        title={highestRatedTitle(mine)}
        onReady={ready}
        onOpen={open(mine.ratedStudioCount > 0 ? 'score' : 'count')}
      />
    </div>
  )
}

// Highest rated's tooltip: its place out of how many studios the order holds, and the
// score that place is ranked on beside the plain mean it comes from.
function highestRatedTitle(mine: StudioMineDto): string | undefined {
  if (mine.scoreRank === null) return undefined
  const place = `#${mine.scoreRank} of ${mine.ratedStudioCount} by score`
  if (mine.weightedScore === null || mine.meanScore === null) return place
  return `${place}. Ranked on ${mine.weightedScore.toFixed(2)}, my mean of ${mine.meanScore.toFixed(2)} weighted by how many I scored.`
}

// One figure: a link when it leads somewhere, a button when it opens Top studios (its
// read asked for as soon as the pointer or focus reaches it), a plain tile otherwise.
function Stat({
  label,
  value,
  extra,
  title,
  to,
  onReady,
  onOpen,
}: {
  label: string
  value: ReactNode
  extra?: ReactNode
  title?: string
  to?: string
  onReady?: () => void
  onOpen?: () => void
}) {
  const content = (
    <>
      <span className="studio-stat__label">{label}</span>
      <span className="studio-stat__line">
        <span className="studio-stat__value">{value}</span>
        {extra ? <span className="studio-stat__extra">{extra}</span> : null}
      </span>
    </>
  )
  if (to) {
    return (
      <Link to={to} className="studio-stat studio-stat--action" title={title}>
        {content}
        <StatChevron />
      </Link>
    )
  }
  if (onOpen) {
    return (
      <button
        type="button"
        className="studio-stat studio-stat--action"
        title={title}
        aria-haspopup="dialog"
        onPointerEnter={onReady}
        onFocus={onReady}
        onClick={onOpen}
      >
        {content}
        <StatChevron />
      </button>
    )
  }
  return <div className="studio-stat">{content}</div>
}

function StatChevron() {
  return (
    <svg className="studio-stat__chevron" viewBox="0 0 16 16" aria-hidden="true" focusable="false">
      <path d="M6 3.5 10.5 8 6 12.5" />
    </svg>
  )
}

// ---- the Top studios overlay (design.md D12) ------------------------------------------------

// The overlay's read: asked for when a figure that opens it is pointed at or focused, so it
// has usually landed by the time the figure is pressed, and once more on opening if it
// hasn't. Kept for the visit, so opening it again shows it at once.
function useStudioRanking() {
  const [state, setState] = useState<{ rows: StudioRankingRowDto[] | null; failed: boolean }>({
    rows: null,
    failed: false,
  })
  const inFlight = useRef(false)
  const held = useRef(false)
  const read = useCallback(() => {
    if (inFlight.current) return
    inFlight.current = true
    setState((prev) => (prev.failed ? { rows: prev.rows, failed: false } : prev))
    getStudioRanking()
      .then(
        (ranking) => {
          held.current = true
          setState({ rows: ranking.studios, failed: false })
        },
        () => setState((prev) => ({ rows: prev.rows, failed: true })),
      )
      .finally(() => {
        inFlight.current = false
      })
  }, [])
  const load = useCallback(() => {
    if (!held.current) read()
  }, [read])
  return { ...state, load, retry: read }
}

// The profile's Top studios overlay, opened on a studio's page: the same rows, title and
// family, with the profile's three order tabs, and this studio's row lit and brought into
// view on each.
function StudioRankingOverlay({
  name,
  initialOrder,
  rows,
  failed,
  onRetry,
  onClose,
}: {
  name: string
  initialOrder: StudioOrder
  rows: StudioRankingRowDto[] | null
  failed: boolean
  onRetry: () => void
  onClose: () => void
}) {
  const [order, setOrder] = useState<StudioOrder>(initialOrder)
  const offered = useMemo(() => (rows ? offeredStudioOrders(rows) : []), [rows])
  const shown = offered.includes(order) ? order : 'count'
  const orderRows = useMemo(() => (rows ? studioOrderRows(rows, shown) : []), [rows, shown])

  let placeholder: ReactNode
  if (rows === null) {
    placeholder = failed ? (
      <LoadFailedNotice compact what="Top studios" onRetry={onRetry} />
    ) : (
      <LoadingNotice className="ranking-overlay__status" />
    )
  } else if (orderRows.length === 0) {
    placeholder = <p className="ranking-overlay__status">No studios in your list yet.</p>
  }

  return (
    <RankingOverlay
      title="Top studios"
      rows={orderRows}
      onClose={onClose}
      family="studio"
      currentKey={name}
      placeholder={placeholder}
      controls={
        offered.length > 1 ? (
          <OrderTabs
            label="Order studios by"
            tabs={STUDIO_ORDER_TABS.filter((tab) => offered.includes(tab.value))}
            selected={shown}
            onSelect={setOrder}
          />
        ) : undefined
      }
    />
  )
}

// Every section in its order; one with nothing to show isn't drawn and the rest close up
// (studio-pages "The studio page's sections and their order").
function StudioSections({ name, anime, hideNsfw }: { name: string; anime: StudioAnimeDto[]; hideNsfw: boolean }) {
  // Today in the browser's own calendar, read once per visit, so what is airing, what is
  // to come and their labels can't change under the reader mid-visit.
  const [today] = useState(() => localIsoDay(new Date()))
  const favourites = useMemo(() => myFavourites(anime), [anime])
  const airing = useMemo(() => currentlyAiring(anime, today), [anime, today])
  const coming = useMemo(() => comingNext(anime, today), [anime, today])
  const best = useMemo(() => bestUnseen(anime), [anime])
  const years = useMemo(() => yearByYear(anime), [anime])
  const partners = useMemo(() => worksOftenWith(anime, name), [anime, name])

  // Each strip shows only whole tiles until it is scrolled, filling the row where it can.
  const strips = useWholeTileStrips({ airing: airing.length, coming: coming.length, best: best.length })

  return (
    <>
      {favourites.length > 0 && <Favourites items={favourites} />}

      {(airing.length > 0 || coming.length > 0 || best.length > 0) && (
        <div ref={strips.rowRef} className="studio-page__row studio-page__row--strips" style={strips.rowStyle}>
          {airing.length > 0 && (
            <StripBox
              strip="airing"
              title="Currently airing"
              width={strips.widths?.airing ?? null}
              restoreKey="studio-airing"
              tiles={airing.map((item) => ({ item, meta: <MalScore item={item} className="studio-strip__score" /> }))}
            />
          )}
          {coming.length > 0 && (
            <StripBox
              strip="coming"
              title="Coming next"
              width={strips.widths?.coming ?? null}
              restoreKey="studio-coming"
              tiles={coming.map(({ anime: item, label }) => ({ item, meta: label }))}
            />
          )}
          {best.length > 0 && (
            <StripBox
              strip="best"
              title="Best you haven't seen"
              width={strips.widths?.best ?? null}
              restoreKey="studio-best"
              tiles={best.map((item) => ({ item, meta: <MalScore item={item} className="studio-strip__score" /> }))}
            />
          )}
        </div>
      )}

      {(years.length > 0 || partners.length > 0) && (
        <div className="studio-page__row">
          {years.length > 0 && (
            <section className="studio-page__box studio-page__years">
              <div className="studio-page__box-header">
                <h2>Anime per year</h2>
                <ChartKey />
              </div>
              <YearChart bars={years} />
            </section>
          )}
          {partners.length > 0 && (
            <section
              className={
                years.length > 0
                  ? 'studio-page__box studio-page__partners-box family--studio'
                  : 'studio-page__box studio-page__partners-box studio-page__partners-box--alone family--studio'
              }
            >
              <h2>Works often with</h2>
              <PartnerList partners={partners} />
            </section>
          )}
        </div>
      )}

      <EverythingTheyMade name={name} anime={anime} hideNsfw={hideNsfw} />
    </>
  )
}

// ---- My favourites (studio-pages "My favourites", design.md D14) -------------------------

const FAVOURITE_MEDALS = ['gold', 'silver', 'bronze', 'plain', 'plain'] as const

// My best-ranked anime of the studio as medal cards, as the recap's podium crowns its top
// five: gold, silver and bronze, then two plain, my favourite first and largest. Each
// carries its place, picture, title, my score and its type and year, and opens its
// anime. Three or more fill the row; one or two keep their own width.
function Favourites({ items }: { items: StudioAnimeDto[] }) {
  return (
    <section
      className={
        items.length >= 3
          ? 'studio-page__box studio-page__favourites'
          : 'studio-page__box studio-page__favourites studio-page__favourites--few'
      }
    >
      <h2>My favourites</h2>
      <ol className={`studio-favourites studio-favourites--${items.length}`}>
        {items.map((item, index) => (
          <li key={item.animeId} className={`studio-favourite studio-favourite--${FAVOURITE_MEDALS[index]}`}>
            <Link to={`/anime/${item.animeId}`} className="studio-favourite__link" title={displayTitleOf(item)}>
              <span className="studio-favourite__badge" aria-hidden="true">
                {index + 1}
              </span>
              <span className="studio-favourite__poster">
                <PosterPicture src={item.pictureUrl} className="studio-favourite__picture" tier="tile" draggable={false} />
              </span>
              <span className="studio-favourite__text">
                <span className="studio-favourite__title">{displayTitleOf(item)}</span>
                <span className="studio-favourite__meta">
                  <ScoreChip role="mine" size="compact">
                    <span className="visually-hidden">My score </span>
                    {item.entry!.myScore}
                  </ScoreChip>
                  <span className="studio-favourite__type">{cardMeta(item)}</span>
                </span>
              </span>
            </Link>
          </li>
        ))}
      </ol>
    </section>
  )
}

// ---- marks and scores ---------------------------------------------------------------

// My status on an anime of mine, in that status's colour, with my score when I have one
// (studio-pages "Everything they made shows the studio's anime with mine marked"). It is
// laid over the poster's foot, so a marked card is the same size as any other.
function StatusMark({ entry }: { entry: StudioEntryDto }) {
  return (
    <span className={`studio-mark studio-mark--${STATUS_CLASS[entry.status]}`}>
      {STATUS_LABELS[entry.status]}
      {entry.myScore !== null && ` · ${entry.myScore}`}
    </span>
  )
}

// A card's or tile's MyAnimeList score, drawn only as showsMalScore allows (design.md
// D7); otherwise nothing at all takes its place.
function MalScore({ item, className }: { item: StudioAnimeDto; className: string }) {
  const { hidden, alwaysShowCompletedScores } = useScoreVisibility()
  if (item.malScore === null || !showsMalScore(item.entry, hidden, alwaysShowCompletedScores)) return null
  return <span className={`${className} score--mal`}>{item.malScore.toFixed(2)}</span>
}

// ---- the poster strips ----------------------------------------------------------------

type StripTile = { item: StudioAnimeDto; meta: ReactNode }

// The strips in the page's order: Currently airing, Coming next, Best you haven't seen.
type StripKey = 'airing' | 'coming' | 'best'
const STRIP_ORDER: readonly StripKey[] = ['airing', 'coming', 'best']

// A figure for each strip: how many tiles it holds, or how wide it is drawn.
type PerStrip = Record<StripKey, number>

// How the strips are drawn so they show only whole tiles until scrolled and fill the row
// edge to edge where they can (design.md D5, D14, D15): the tile width all share and each
// strip's width, worked out by stripLayout from the row as the stylesheet lays it out,
// measured before the first paint and again whenever the row is resized (the window, the
// width where the boxes stack, a scrollbar coming or going). The row is as wide as the
// page whatever its boxes, and the standard tile width is read from the stylesheet rather
// than from a tile, so sizing them can't feed back into the measure. `counts` holds each
// strip's tiles, 0 for one not drawn. Null until measured, when the strips are laid out
// by the stylesheet alone.
function useWholeTileStrips(counts: PerStrip) {
  const rowRef = useRef<HTMLDivElement>(null)
  const [layout, setLayout] = useState<{ tile: number; widths: PerStrip } | null>(null)
  const { airing, coming, best } = counts
  useLayoutEffect(() => {
    const row = rowRef.current
    if (row === null) return
    const held: PerStrip = { airing, coming, best }
    const drawn = STRIP_ORDER.filter((key) => held[key] > 0)
    const measure = () => {
      const box = row.querySelector<HTMLElement>('.studio-page__strip-box')
      const strip = row.querySelector<HTMLElement>('.studio-strip')
      if (box === null || strip === null) return
      const px = (value: string) => parseFloat(value) || 0
      // A box's heading is drawn at its own width (StudioPage.css), so its box is never
      // narrower than that.
      const heading = (key: string) =>
        row.querySelector<HTMLElement>(`[data-strip="${key}"] h2`)?.getBoundingClientRect().width ?? 0
      const rowStyle = getComputedStyle(row)
      const boxStyle = getComputedStyle(box)
      const geometry = {
        rowWidth: row.getBoundingClientRect().width,
        rowGap: px(rowStyle.columnGap),
        boxChrome:
          px(boxStyle.paddingLeft) +
          px(boxStyle.paddingRight) +
          px(boxStyle.borderLeftWidth) +
          px(boxStyle.borderRightWidth),
        tile: px(rowStyle.getPropertyValue('--strip-tile-base')),
        tileGap: px(getComputedStyle(strip).columnGap),
        headings: drawn.map(heading),
        stacked: rowStyle.flexWrap === 'wrap',
      }
      if (geometry.tile <= 0 || drawn.length === 0) return
      const shown = stripLayout(geometry, drawn.map((key) => held[key]))
      const sized = { tileGap: geometry.tileGap, tile: shown.tile }
      const widths: PerStrip = { airing: 0, coming: 0, best: 0 }
      drawn.forEach((key, index) => {
        widths[key] = stripWidth(shown.shown[index], sized)
      })
      setLayout((prev) =>
        prev !== null && prev.tile === shown.tile && STRIP_ORDER.every((key) => prev.widths[key] === widths[key])
          ? prev
          : { tile: shown.tile, widths },
      )
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(row)
    return () => observer.disconnect()
  }, [airing, coming, best])
  return {
    rowRef,
    rowStyle: layout === null ? undefined : ({ '--strip-tile': `${layout.tile}px` } as CSSProperties),
    widths: layout === null ? null : layout.widths,
  }
}

// A strip's box, as wide as the tiles its strip shows (design.md D5).
function StripBox({
  strip,
  title,
  width,
  restoreKey,
  tiles,
}: {
  strip: StripKey
  title: string
  width: number | null
  restoreKey: string
  tiles: StripTile[]
}) {
  return (
    <section className="studio-page__box studio-page__strip-box" data-strip={strip}>
      <h2>{title}</h2>
      <PosterStrip restoreKey={restoreKey} width={width} tiles={tiles} />
    </section>
  )
}

// Fixed-size poster tiles that scroll sideways within the strip, by drag or by the
// trackpad, with no scrollbar, as the profile's strips do; the offset is restored on Back.
function PosterStrip({ restoreKey, width, tiles }: { restoreKey: string; width: number | null; tiles: StripTile[] }) {
  const strip = useStripScroll(restoreKey)
  return (
    <div
      className={strip.fits ? 'studio-strip studio-strip--fits' : 'studio-strip'}
      style={width !== null ? { width } : undefined}
      ref={strip.ref}
      {...strip.handlers}
    >
      {tiles.map(({ item, meta }) => (
        <Link
          key={item.animeId}
          to={`/anime/${item.animeId}`}
          className="studio-strip__tile"
          draggable={false}
          title={displayTitleOf(item)}
        >
          <span className="studio-strip__poster">
            <PosterPicture
              src={item.pictureUrl}
              className="studio-strip__picture"
              tier="tile"
              draggable={false}
            />
            {item.entry && <StatusMark entry={item.entry} />}
          </span>
          <span className="studio-strip__title">{displayTitleOf(item)}</span>
          <span className="studio-strip__meta">{meta}</span>
        </Link>
      ))}
    </div>
  )
}

// ---- Anime per year (design.md D5) -------------------------------------------------------

// What the two colours of a bar stand for.
function ChartKey() {
  return (
    <span className="studio-chart__key" aria-hidden="true">
      <span className="studio-chart__key-item">
        <span className="studio-chart__swatch studio-chart__swatch--watched" />
        Watched
      </span>
      <span className="studio-chart__key-item">
        <span className="studio-chart__swatch" />
        Not watched
      </span>
    </span>
  )
}

// One bar per year from the first premiere to the last, its count above it: the part I
// watched at its foot in the mine colour, the rest neutral. Each year's figures are its
// tooltip and its text for assistive technology. The years scroll sideways within the
// chart when they don't fit.
function YearChart({ bars }: { bars: YearBar[] }) {
  const tallest = Math.max(1, ...bars.map((bar) => bar.total))
  const listRef = useRef<HTMLOListElement>(null)
  const labelled = labelledYears(bars, useYearPitch(listRef, bars.length))
  return (
    <div className="studio-chart">
      <ol ref={listRef} className="studio-chart__years" aria-label="Anime per year">
        {bars.map((bar) => {
          const text = `${bar.year}: ${bar.total} anime, ${bar.watched} watched`
          return (
            <li key={bar.year} className="studio-chart__year" title={text}>
              <span className="studio-chart__column" aria-hidden="true">
                {bar.total > 0 && <span className="studio-chart__count">{bar.total}</span>}
                <span className="studio-chart__total" style={{ '--share': bar.total / tallest } as CSSProperties}>
                  <span
                    className="studio-chart__watched"
                    style={{ '--share': bar.total === 0 ? 0 : bar.watched / bar.total } as CSSProperties}
                  />
                </span>
              </span>
              <span className="studio-chart__label" aria-hidden="true">
                {labelled.has(bar.year) && <span className="studio-chart__label-text">{bar.year}</span>}
              </span>
              <span className="visually-hidden">{text}</span>
            </li>
          )
        })}
      </ol>
    </div>
  )
}

// How far apart the chart draws its years, in px, measured before the first paint and
// again whenever the chart is resized, so the year labels thin out as the bars narrow.
// The labels take no width of their own, so they can't change what is measured.
function useYearPitch(ref: RefObject<HTMLOListElement | null>, count: number): number {
  const [pitch, setPitch] = useState(24)
  useLayoutEffect(() => {
    const list = ref.current
    if (list === null || count === 0) return
    const measure = () => {
      const style = getComputedStyle(list)
      const padding = parseFloat(style.paddingLeft) + parseFloat(style.paddingRight)
      setPitch((list.scrollWidth - padding) / count)
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(list)
    return () => observer.disconnect()
  }, [ref, count])
  return pitch
}

// ---- Works often with --------------------------------------------------------------------

// Small chips, each with the studio's seal and how many anime the two share.
function PartnerList({ partners }: { partners: StudioPartner[] }) {
  return (
    <ul className="studio-page__partners">
      {partners.map((partner) => (
        <li key={partner.name}>
          <Link to={studioPageHref(partner.name)} className="studio-page__partner" title={`${partner.count} anime together`}>
            <StudioSeal name={partner.name} small className="studio-page__partner-mark" />
            <span className="studio-page__partner-name">{partner.name}</span>
            <span className="studio-page__partner-count">
              {partner.count}
              <span className="visually-hidden"> anime</span>
            </span>
          </Link>
        </li>
      ))}
    </ul>
  )
}

// ---- Everything they made (design.md D5, D10) ------------------------------------------

function EverythingTheyMade({ name, anime, hideNsfw }: { name: string; anime: StudioAnimeDto[]; hideNsfw: boolean }) {
  const [storedShow, setShow] = useRestorableState<StudioShow>(`studio:${name}:show`, DEFAULT_STUDIO_SHOW)
  const [types, setTypes] = useRestorableState<string[]>(`studio:${name}:types`, [])
  const [storedSort, setSort] = useRestorableState<StudioSort>(`studio:${name}:sort`, DEFAULT_STUDIO_SORT)
  const show = isStudioShow(storedShow) ? storedShow : DEFAULT_STUDIO_SHOW
  const sort = isStudioSort(storedSort) ? storedSort : DEFAULT_STUDIO_SORT

  const grid = useMemo(() => studioGrid(anime, show, types, sort), [anime, show, types, sort])
  const typeOptions = useMemo(() => studioTypeOptions(anime, types), [anime, types])

  // How far the reveal has gone, kept with the view it belongs to, as the compare page
  // keeps its own: a new Show, Type or Sort reads as the first screenful in the very
  // render that brings it, and the layout effect stores that, rather than a reset during
  // render that a reveal step still queued could be applied over.
  const viewIdentity = JSON.stringify([show, types, sort, hideNsfw])
  const [reveal, setReveal] = useRestorableState<{ view: string; count: number }>(`studio:${name}:visible`, {
    view: viewIdentity,
    count: PAGE_SIZE,
  })
  const visibleCount = reveal.view === viewIdentity ? reveal.count : PAGE_SIZE
  const setVisibleCount = useCallback<Dispatch<SetStateAction<number>>>(
    (update) =>
      setReveal((prev) => {
        const count = prev.view === viewIdentity ? prev.count : PAGE_SIZE
        return { view: viewIdentity, count: typeof update === 'function' ? update(count) : update }
      }),
    [setReveal, viewIdentity],
  )
  useLayoutEffect(() => {
    setReveal((prev) => (prev.view === viewIdentity ? prev : { view: viewIdentity, count: PAGE_SIZE }))
  }, [viewIdentity, setReveal])

  // A new setter per view and per step, so the reveal's observer is made again after
  // each, and reports at once whether the end of the grid is still in view.
  const sentinelRef = useRef<HTMLDivElement>(null)
  const revealMore = useCallback<Dispatch<SetStateAction<number>>>(
    (update) => setVisibleCount(update),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [setVisibleCount, visibleCount],
  )
  useScrollReveal(sentinelRef, grid.length, PAGE_SIZE, revealMore)
  const gridRef = useCompleteLastRow(grid, visibleCount, setVisibleCount)
  const shown = grid.slice(0, visibleCount)

  return (
    <section className="studio-page__box studio-page__everything">
      <div className="studio-page__everything-header">
        <h2>Everything they made</h2>
        <div className="studio-page__toolbar">
          <div className="studio-page__show" role="group" aria-label="Show">
            {STUDIO_SHOW_OPTIONS.map((option) => (
              <button
                key={option.value}
                type="button"
                aria-pressed={show === option.value}
                className={
                  show === option.value
                    ? 'studio-page__show-option studio-page__show-option--active'
                    : 'studio-page__show-option'
                }
                onClick={() => setShow(option.value)}
              >
                {option.label}
              </button>
            ))}
          </div>
          <FilterMultiSelect
            label="Type"
            options={typeOptions}
            widthOptions={MEDIA_TYPE_FILTER_OPTIONS}
            selected={types}
            onChange={setTypes}
          />
          <select
            className="studio-page__sort"
            value={sort}
            onChange={(event) => setSort(event.target.value as StudioSort)}
            aria-label="Sort"
          >
            {STUDIO_SORT_OPTIONS.map((option) => (
              <option key={option.value} value={option.value}>
                {option.label}
              </option>
            ))}
          </select>
        </div>
      </div>
      <p className="studio-page__count">{grid.length} anime</p>
      {grid.length === 0 ? (
        <p className="studio-page__empty">No anime match the current filters.</p>
      ) : (
        <div ref={gridRef} className="studio-page__grid">
          {shown.map((item) => (
            <AnimeCard
              key={item.animeId}
              animeId={item.animeId}
              title={item.title}
              englishTitle={item.englishTitle}
              pictureUrl={item.pictureUrl}
              className="anime-card--fluid studio-page__card"
            >
              {item.entry && (
                <span className="studio-page__card-mark">
                  <StatusMark entry={item.entry} />
                </span>
              )}
              <span className="anime-card__meta">
                <span>{cardMeta(item)}</span>
                <MalScore item={item} className="anime-card__meta-score" />
              </span>
            </AnimeCard>
          ))}
        </div>
      )}
      <div ref={sentinelRef} className="studio-page__sentinel" />
    </section>
  )
}

// `TYPE · YEAR`, the premiere year left off when none is stored.
function cardMeta(item: StudioAnimeDto): string {
  const year = premiereYear(item)
  return year === null ? mediaTypeLabel(item.mediaType) : `${mediaTypeLabel(item.mediaType)} · ${year}`
}
