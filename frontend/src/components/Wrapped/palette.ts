import type { WrappedSlideKey } from '../../utils/wrapped.ts'

// Each slide's fixed paints (add-year-wrapped design.md D12): a dark base, a two-stop
// gradient, a glow, and the colours of its text. They are literals and not theme tokens
// because the canvas cannot read a theme and a saved image must not depend on one, so a slide
// looks the same in the light and the dark theme. The families take their light-theme values
// from index.css (`--family-*`) and are mixed toward the base so white text clears 4.5:1 on
// every stop; the accent slides are shades of the app's `#aa3bff` varied in hue.

export type SlidePaint = {
  // The darkest colour of the slide: what the player's backdrop deepens to.
  base: string
  // The card's gradient, from its top-left to its bottom-right.
  from: string
  to: string
  // A glow in the card's top-right corner: `glow` is the rgb of a radial gradient that fades
  // from `glowAlpha` to nothing over `glowRadius`.
  glow: [number, number, number]
  glowAlpha: number
  // Text, and text that should recede.
  text: string
  dim: string
  // A translucent surface for tiles and list rows, and a stronger one for a score badge.
  tile: string
  badge: string
  // What stands in a box for a picture that is missing or cannot be drawn.
  placeholder: string
}

const BASE = '#0b0a12'

function channel(hex: string, offset: number): number {
  return parseInt(hex.slice(offset, offset + 2), 16)
}

function toHex(value: number): string {
  return Math.round(value).toString(16).padStart(2, '0')
}

// `a` mixed toward `b` by `t` (0 is `a`, 1 is `b`), as an opaque hex colour.
function mix(a: string, b: string, t: number): string {
  const channels = [1, 3, 5].map((offset) => channel(a, offset) * (1 - t) + channel(b, offset) * t)
  return `#${channels.map(toHex).join('')}`
}

function rgbOf(hex: string): [number, number, number] {
  return [channel(hex, 1), channel(hex, 3), channel(hex, 5)]
}

// A slide's paint from the two colours of its family. The gradient is the family pulled toward
// the base (0.35 and 0.55) and the glow is the family's own lighter end.
function family(from: string, to: string, glow: string = from): SlidePaint {
  return {
    base: BASE,
    from: mix(from, BASE, 0.35),
    to: mix(to, BASE, 0.55),
    glow: rgbOf(glow),
    glowAlpha: 0.38,
    text: '#ffffff',
    dim: 'rgba(255, 255, 255, 0.76)',
    tile: 'rgba(255, 255, 255, 0.11)',
    badge: 'rgba(255, 255, 255, 0.2)',
    placeholder: 'rgba(255, 255, 255, 0.14)',
  }
}

// The accent `#aa3bff` and its neighbours in hue, so the run of slides in the accent does
// not look alike.
const ACCENT = '#aa3bff'
const ACCENT_VARIANTS = {
  violet: family(ACCENT, '#6d28d9'),
  indigo: family('#7c6cff', '#4338ca', '#8b7bff'),
  magenta: family('#d946ef', '#86198f', '#e879f9'),
  orchid: family('#c16bff', '#7e22ce', '#d29bff'),
  blue: family('#6a8dff', '#3730a3', '#7ea0ff'),
  rose: family('#e45bd0', '#9d174d', '#f08ae0'),
}

// The recap's season family, orange to yellow.
const SEASON = family('#c2410c', '#a16207', '#fb923c')

// The recap's genre family, green to yellow-green, in five shades so the run of genre slides
// does not look alike: emerald, teal, green, lime and forest.
const GENRE_SHADES = [
  family('#047857', '#4d7c0f', '#34d399'),
  family('#0f766e', '#0e7490', '#2dd4bf'),
  family('#15803d', '#3f6212', '#4ade80'),
  family('#4d7c0f', '#a16207', '#a3e635'),
  family('#166534', '#047857', '#86efac'),
]

// The recap's studio family, pink.
const STUDIO = family('#b3196e', '#8a1458', '#e444ac')

// The recap's hot-take family, red to orange.
const HOT = family('#b91c1c', '#c2410c', '#f87171')

const PAINTS: Record<WrappedSlideKey, SlidePaint> = {
  opening: ACCENT_VARIANTS.violet,
  'hours-watched': ACCENT_VARIANTS.indigo,
  'top-series': ACCENT_VARIANTS.orchid,
  'busiest-day': ACCENT_VARIANTS.blue,
  'longest-streak': ACCENT_VARIANTS.magenta,
  'favourite-genre': GENRE_SHADES[0],
  'top-studio': STUDIO,
  'hottest-take': HOT,
  'top-show': ACCENT_VARIANTS.violet,
  'season-favourites': SEASON,
  'favourite-movie': ACCENT_VARIANTS.rose,
  'favourite-romance': GENRE_SHADES[1],
  'favourite-action': GENRE_SHADES[2],
  'favourite-isekai': GENRE_SHADES[3],
  'favourite-fantasy': GENRE_SHADES[4],
  'favourite-drama': GENRE_SHADES[0],
  'rewatched-favourites': ACCENT_VARIANTS.indigo,
  'top-5': ACCENT_VARIANTS.magenta,
  summary: ACCENT_VARIANTS.violet,
}

// The paint of one slide, by its key.
export function paintFor(key: WrappedSlideKey): SlidePaint {
  return PAINTS[key]
}
