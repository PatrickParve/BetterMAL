import { Fragment, type CSSProperties, type ReactNode } from 'react'
import { displayPictureUrl, type PictureTier } from '../../utils/anime.ts'
import type { Place, View } from './place.ts'

// What every edition builds its scenes from (redesign-wrapped-engine design.md D1, D2, D9, D15):
// cards, landscapes, small pictures of a whole set, words, and the dark behind words. Each takes
// its place from a `View` (place.ts) and is moved by `stage/stage.css` and the engine alone, so a
// piece is drawn once and holds no state.
//
// A picture carries its address in `data-src`, and gets it as its `src` when its scene is next
// (pictures/ahead.ts), which also says when it can't be had: with no picture, a card reads the anime's
// title. None has a text for a screen reader: a scene says what it shows in its `spoken`.

interface Piece {
  at: Place
  // Added to the piece's own classes: `fo`, `mv`, `kb`, `fl`, `sx`, `sxx`, `smt`, and how words look.
  className?: string
}

const place = (at: Place) => at as CSSProperties
const classes = (...names: (string | undefined | false)[]) => names.filter(Boolean).join(' ')
// The size of a card's title: `part` of its width. The stylesheet can't say so, since WebKit counts the
// stage's zoom (stage/fit.ts) twice in `cqw`.
const titleSize = (at: Place, part: number): CSSProperties => ({ fontSize: `calc(${at.width} * ${part})` })

function Picture({ url, tier, position }: { url: string; tier: PictureTier | 'original'; position?: string }) {
  return (
    <img
      data-src={tier === 'original' ? url : displayPictureUrl(url, tier)}
      data-full={url}
      alt=""
      draggable={false}
      style={position ? { objectPosition: position } : undefined}
    />
  )
}

function Lines({ lines }: { lines: readonly string[] }) {
  return lines.map((line, i) => (
    <Fragment key={i}>
      {i > 0 && <br />}
      {line}
    </Fragment>
  ))
}

// ---- among the pictures

interface CardPiece extends Piece {
  picture: string | null
  title: string
  // Which part of a picture that isn't a card's shape is kept.
  position?: string
}

function CardFace({ at, picture, title, position }: Omit<CardPiece, 'className'>) {
  return (
    <div className="tl">
      <div className="g" />
      <i className="p1" />
      <i className="p2" />
      <i className="p3" />
      <div className={classes('a', !picture && 'none')}>
        {picture && <Picture url={picture} tier="card" position={position} />}
        <span className="name" style={titleSize(at, 0.081)}>
          {title}
        </span>
      </div>
      <b className="sh" />
    </div>
  )
}

// A picture on an acetate frame, which turns toward the pointer.
export function Card({ at, className, ...face }: CardPiece) {
  return (
    <div className={classes('e cel', className)} style={place(at)}>
      <CardFace at={at} {...face} />
    </div>
  )
}

// A card of a month's stack: pointed at, it lifts out of it and says what it is.
export function MonthCard({ at, className, picture, title }: CardPiece) {
  return (
    <div className={classes('e mh', className)} style={place(at)}>
      <div className={classes('mi at', !picture && 'none')}>
        {picture && <Picture url={picture} tier="row" />}
        <span className="name" style={titleSize(at, 0.14)}>
          {title}
        </span>
        <div className="cap">{title}</div>
      </div>
    </div>
  )
}

// A card of the wall that ripples: `column` and `row` are its place on the grid the edition hands
// to the stage.
export function WallCard({ at, picture, title, column, row }: { at: Place; picture: string | null; title: string; column: number; row: number }) {
  return (
    <div className="e wvh" data-c={column} data-r={row} style={place(at)}>
      <div className={classes('wv at', !picture && 'none')}>
        {picture && <Picture url={picture} tier="row" />}
        <span className="name" style={titleSize(at, 0.14)}>
          {title}
        </span>
      </div>
    </div>
  )
}

// One card of a whole set, which the view draws back from. From `--far` on, a second drawing of its picture shows,
// made for the size it is seen at in the end: `--rest` (pictures/far.ts).
export function Small({ at, className, picture, title }: Piece & { picture: string | null; title: string }) {
  return (
    <div className={classes('e at', !picture && 'none', className)} style={place(at)}>
      {picture && <Picture url={picture} tier="row" />}
      {picture && <canvas className="far" />}
      <span className="name" style={titleSize(at, 0.14)}>
        {title}
      </span>
    </div>
  )
}

interface LandscapePiece extends Piece {
  picture: string | null
  // One that comes to rest large, so its own size is worth waiting for.
  large?: boolean
  position?: string
  // Plays in the landscape's place while its scene is on.
  video?: string
  // What its scene shows there instead when there is no picture, or none can be had.
  without?: ReactNode
  // The dark for the words that stand on it: a `Shade` each time words do.
  children?: ReactNode
}

export function Landscape({ at, className, picture, large, position, video, without, children }: LandscapePiece) {
  if (!picture && !video) return without
  return (
    <>
      <div className={classes('e pl', className)} style={place(at)}>
        {picture && <Picture url={picture} tier={large ? 'original' : 'hero'} position={position} />}
        {video && <video data-src={video} muted loop playsInline preload="auto" tabIndex={-1} />}
        {children}
      </div>
      {without && <div className="w-grp instead">{without}</div>}
    </>
  )
}

// The dark in a landscape's lower left corner behind the words there (`View.shade`): `goes` when
// they leave before their scene does.
export function Shade({ at, goes }: { at: Place; goes?: boolean }) {
  return <div className={classes('shade', goes && 'sxx')} style={place(at)} />
}

export function WorldWords({ at, className, lines, children }: Piece & { lines?: readonly string[]; children?: ReactNode }) {
  return (
    <div className={classes('e wt', className)} style={place(at)}>
      {lines ? <Lines lines={lines} /> : children}
    </div>
  )
}

export function WorldPool({ at, className }: Piece) {
  return <div className={classes('e pool', className)} style={place(at)} />
}

// ---- fixed to the screen

export function Words({ at, className, lines, children }: Piece & { lines?: readonly string[]; children?: ReactNode }) {
  return (
    <div className={classes('t', className)} style={place(at)}>
      {lines ? <Lines lines={lines} /> : children}
    </div>
  )
}

export function Pool({ at, className }: Piece) {
  return <div className={classes('t pool', className)} style={place(at)} />
}

export function HeldCard({ at, className, ...face }: CardPiece) {
  return (
    <div className={classes('t cel', className)} style={place(at)}>
      <CardFace at={at} {...face} />
    </div>
  )
}

// The dark under the bottom line (`View.foot`), while a landscape lies there: `goes` when it
// leaves again before its scene does.
export function Foot({ at, goes }: { at: Place; goes?: boolean }) {
  return <div className={classes('t foot', goes ? 'sxx' : 'sx')} style={place(at)} />
}

// A short title card [intro]: it comes up in place, holds, and is gone before the scene opens up.
export function TitleCard({ view, big, small, t, until, y = 500 }: { view: View; big: string; small: string; t: number; until: number; y?: number }) {
  const middle = { ax: '-50%', ay: '-50%' }
  return (
    <>
      <Pool className="sxx ipool" at={view.pool({ sx: 960, sy: y + 40, w: 1500, h: 620 }, { t: t - 0.2, o: 1, gone: until + 0.05 })} />
      <Words className="dsp it sxx" at={view.words({ sx: 960, sy: y, size: 132 }, { t, gone: until }, middle)}>
        {big}
      </Words>
      <Words className="lbl sxx ivo" at={view.words({ sx: 960, sy: y + 96, size: 19 }, { t: t + 0.25, gone: until }, { ax: '-50%' })}>
        {small}
      </Words>
    </>
  )
}
