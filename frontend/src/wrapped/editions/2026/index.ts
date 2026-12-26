import type { WrappedStoryDto } from '../../../api/types.ts'
import type { Point } from '../../engine/camera.ts'
import { P } from '../../engine/curves.ts'
import type { Edition, StageData, StageScene } from '../../stage/stageData.ts'
import { cast, type Cast } from './cast.ts'
import type { Scene, SceneKey } from './scene.ts'
import { busiest } from './scenes/busiest.tsx'
import { days } from './scenes/days.tsx'
import { favourites } from './scenes/favourites.tsx'
import { genre } from './scenes/genre.tsx'
import { hours } from './scenes/hours.tsx'
import { months } from './scenes/months.tsx'
import { opening } from './scenes/opening.tsx'
import { rewatched } from './scenes/rewatched.tsx'
import { seasons } from './scenes/seasons.tsx'
import { series } from './scenes/series.tsx'
import { streak } from './scenes/streak.tsx'
import { studio } from './scenes/studio.tsx'
import { summary } from './scenes/summary.tsx'
import { take } from './scenes/take.tsx'
import { topFive } from './scenes/topFive.tsx'
import { topMovie } from './scenes/topMovie.tsx'
import { topShow } from './scenes/topShow.tsx'
import { plan } from './songs.ts'
import './edition.css'

// The Wrapped of 2026's design (redesign-wrapped-scenes design.md D1): a year's story goes in, and
// the scenes it has something for come out, with their songs and their places in one space. `scenes/`
// lays each out, `cast.ts` says who stands where, `songs.ts` what plays and `order.ts` in which order.
// This is the design's.
const SCENES: ((story: WrappedStoryDto, cast: Cast) => Scene | null)[] = [
  opening,
  hours,
  months,
  series,
  days,
  busiest,
  streak,
  genre,
  studio,
  take,
  seasons,
  favourites,
  rewatched,
  topMovie,
  topShow,
  topFive,
]

// How far each scene begins beside, above and beyond where the one before it came to rest (script
// 848-863, and Top movie's, which the script doesn't have). The studio begins 640 px lower than there,
// as much as its view starts less high (design.md D14): it comes to rest where it did, and so the clouds
// of the scenes before it lie where they did, seen from there and from every scene after it.
const APART: Record<SceneKey, Point> = {
  opening: [0, 0, 0],
  hours: [300, -150, -2600],
  months: [-400, 200, -2600],
  series: [350, -100, -2600],
  days: [-300, 150, -2600],
  busiest: [300, -150, -2700],
  streak: [400, -200, -2600],
  genre: [-350, 120, -2600],
  studio: [300, 840, -2600],
  take: [-300, -150, -2600],
  seasons: [250, 100, -2600],
  favourites: [-250, -100, -2600],
  rewatched: [300, 150, -2600],
  topMovie: [-300, -120, -2600],
  topShow: [0, 0, -3200],
  topFive: [-300, 120, -2600],
  summary: [0, -100, -3000],
}

// For each time a Wrapped is opened: chance decides once whose song opens it, however often the scenes
// are laid out before they are drawn.
export function open(luck = Math.random()): Edition {
  return (story, same) => {
    const parts = cast(story, same, luck)
    const scenes = SCENES.slice(0, story.animeCount > 0 ? undefined : 1).flatMap((scene) => scene(story, parts) ?? [])
    if (story.animeCount > 0) scenes.push(summary(story, parts, scenes.flatMap(({ figure }) => (figure ? [figure] : []))))
    const byKey = new Map(scenes.map((scene) => [scene.key, scene]))
    const played = plan(parts, [...byKey.keys()]).map(([key, songs]) => ({ scene: byKey.get(key)!, songs }))
    return { data: inSpace(played, scenes), compare: parts.compare }
  }
}

const plus = (a: Point, b: Point): Point => [a[0] + b[0], a[1] + b[1], a[2] + b[2]]
const minus = (a: Point, b: Point): Point => [a[0] - b[0], a[1] - b[1], a[2] - b[2]]

// `scenes` are in the design's order, `played` in this year's. The clouds hang in the design's, where they
// leave each scene's words dark: a scene that plays elsewhere is still seen against its own.
function inSpace(played: { scene: Scene; songs: StageScene['songs'] }[], scenes: readonly Scene[]): StageData {
  const data: StageData = { scenes: [], nebulae: [], threads: {}, calendar: {}, comet: {} }
  const origins = placesOf(played.map(({ scene }) => scene))
  const hung = placesOf(scenes)
  for (const { scene, songs } of played) {
    const { key, view, calendar, comet, threads, wall } = scene
    const origin = origins.get(key)!
    const among = hung.get(key)!
    data.scenes.push({
      key,
      name: scene.name,
      World: scene.World,
      Type: scene.Type,
      spoken: scene.spoken,
      songs,
      origin,
      path: view.path(origin),
      ready: scene.ready,
      switchOn: scene.switchOn ?? 0.55,
      sky: scene.sky ?? 1,
      skyShift: minus(among, origin),
    })
    for (const [texture, x, y, z, w, h, alpha] of scene.nebulae) data.nebulae.push([texture, ...plus(among, [x, y, z]), w, h, alpha])
    if (threads) data.threads[key] = threads.map(([x1, y1, z1, x2, y2, z2, at]) => [...plus(origin, [x1, y1, z1]), ...plus(origin, [x2, y2, z2]), at])
    if (calendar) data.calendar[key] = { ...calendar, pts: calendar.pts.map(([x, y, z, ...day]) => [...plus(origin, [x, y, z]), ...day]) }
    if (comet) data.comet[key] = { ...comet, pts: comet.pts.map(([x, y, z, ...day]) => [...plus(origin, [x, y, z]), ...day]) }
    if (wall) data.wall = { scene: key, ...wall }
  }
  return data
}

// Where each of these scenes stands when they follow each other.
function placesOf(scenes: readonly Scene[]): Map<SceneKey, Point> {
  const origins = new Map<SceneKey, Point>()
  let before: { scene: Scene; rests: Point } | undefined
  for (const scene of scenes) {
    const start = scene.view.cameraAt(0)
    const origin = before ? minus(plus(before.rests, wayTo(scene.key, before.scene)), start) : ([0, 0, 0] as Point)
    origins.set(scene.key, origin)
    before = { scene, rests: plus(origin, scene.view.final) }
  }
  return origins
}

// The way to the busiest day goes through its own star when the calendar is what comes before it.
function wayTo(key: SceneKey, { calendar, view }: Scene): Point {
  const star = key === 'busiest' && calendar?.pts.find(([, , , , , flag]) => flag === 2)
  if (!star) return APART[key]
  const [, , deep] = APART[key]
  const through = -deep / P
  return [through * (star[0] - view.final[0]), through * (star[1] - view.final[1]), deep]
}
