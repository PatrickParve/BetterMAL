import type { WrappedStoryAnimeDto, WrappedStoryDto } from '../../../api/types.ts'
import { firstOther } from '../../pictures/sameArtwork.ts'
import type { Same } from '../../stage/stageData.ts'

// Who stands where in a year's Wrapped, and in which picture (redesign-wrapped-scenes design.md
// D2, D9). Where an anime is what a scene tells, it has its own picture. Anywhere else it only
// decorates: in one place of the whole Wrapped, and in another picture than its own when a scene
// tells it. So no picture comes twice but an answer's own, and one drawing counts as one picture,
// whether it stands upright or wide.

export type Anime = WrappedStoryAnimeDto
export type Cast = ReturnType<typeof cast>

// An anime at a place, in the picture it has there.
export interface Placed {
  anime: Anime
  picture: string
}

// Pixels across from which a landscape can stand at the end of the flight.
const WIDE = 1800

// Best first, and those I never scored after all others.
export const byRank = (a: Anime, b: Anime) => (a.rank ?? Number.MAX_SAFE_INTEGER) - (b.rank ?? Number.MAX_SAFE_INTEGER)

// The seasons of one show share TMDB's pictures.
const showOf = (one: Anime) => one.show ?? `anime/${one.animeId}`

const firstWord = ({ title }: Anime) => title.toLowerCase().split(/[^\p{L}\p{N}]+/u).find(Boolean)
const seemsRelated = (a: Anime, b: Anime) => showOf(a) === showOf(b) || firstWord(a) === firstWord(b)

// The most small cards one scene draws.
export const MOST_SMALL = 400

// Until `same` knows of two pictures, the one in question is passed over and the pair stands in
// `compare`: once those are known, this is asked again. `luck`, from 0 up to 1, says whose song opens the
// Wrapped where several could.
export function cast(story: WrappedStoryDto, same: Same, luck = 0) {
  const compare: [string, string][] = []
  const byId = new Map(story.anime.map((one) => [one.animeId, one]))
  const all = (ids: readonly number[] = []) => ids.flatMap((id) => byId.get(id) ?? [])
  // Parts of the story, each with the anime it names.
  const told = <T extends { animeId: number }>(parts: readonly T[] = []) =>
    parts.flatMap((part) => all([part.animeId]).map((anime) => ({ ...part, anime })))

  const [topShow = null] = told(story.topShow ? [story.topShow] : [])
  const top = topShow?.anime
  const topFive = all(story.topFive)
  const byTime = all(story.byTime.map(({ animeId }) => animeId))
  const walk = byTime.filter((one) => one !== top && !topFive.includes(one))
  // Another season of the top show would hint at the reveal.
  const hints = (one: Anime) => top !== undefined && showOf(one) === showOf(top)

  // ---- landscapes where a scene tells an anime: the best it has
  const landscapes = handOut((one) => one.landscapes.map(({ url }) => url), same, compare)
  const withLandscape = <T extends { anime: Anime }>(part: T) => ({ ...part, landscape: landscapes.give(part.anime) })

  const reveal = topShow && withLandscape(topShow)
  const [take = null] = told(story.take ? [story.take] : []).map(withLandscape)
  const seasons = told(story.seasons).map(withLandscape)
  const [movie = null] = told(story.movie ? [story.movie] : []).map(withLandscape)

  // ---- posters that decorate
  const own = new Map<string, string[]>()
  for (const one of story.anime) if (one.pictureUrl) own.set(showOf(one), [...(own.get(showOf(one)) ?? []), one.pictureUrl])
  const seconds = handOut((one) => one.otherPictures, same, compare)
  const giveSecond = (one: Anime) => seconds.give(one, [...(own.get(showOf(one)) ?? []), ...landscapes.given(one)])

  // Pictures that are mostly different count as such until it is known.
  const isAmong = (picture: string, shown: readonly string[]) => {
    const known = shown.map((other) => {
      const is = same(other, picture)
      if (is === undefined) compare.push([other, picture])
      return is
    })
    return known.includes(true)
  }

  // Two anime can have one drawing, a season and its recap for example, and a poster can be cut from a
  // landscape. So an own picture isn't shown where another anime's stands already or is told, or a
  // landscape of its show, when it is the same. That is only asked about anime that seem to belong
  // together.
  const inOwnPicture = story.anime.filter((one) => one.isAnswer)
  const ownOf = (some: readonly Anime[]) => some.flatMap(({ pictureUrl }) => pictureUrl ?? [])
  const repeats = (one: Anime) => {
    const related = inOwnPicture.filter((other) => other !== one && seemsRelated(one, other))
    return one.pictureUrl !== null && isAmong(one.pictureUrl, [...ownOf(related), ...landscapes.given(one)])
  }

  const decorating = new Set(top ? [top] : [])
  const decorate = (places: number, from: readonly Anime[]) => {
    const placed: Placed[] = []
    for (const anime of from) {
      if (placed.length === places || decorating.has(anime)) continue
      const picture = anime.isAnswer ? giveSecond(anime) : repeats(anime) ? null : anime.pictureUrl
      if (!picture) continue
      decorating.add(anime)
      if (!anime.isAnswer) inOwnPicture.push(anime)
      placed.push({ anime, picture })
    }
    return placed
  }

  // In a small year there aren't enough for all: the places I look at longest come first.
  const beforeWall = all(story.genre?.frontIds)
  const streak = decorate(3, all(story.streak?.animeIds))
  const front = decorate(1, beforeWall)
  const favourite = decorate(1, topFive)
  // Whose song opens the Wrapped stands largest beside the title (D19): of those that won nothing and have
  // an opening, one with my highest score.
  const free = walk.filter((one) => !one.isAnswer && !hints(one) && !decorating.has(one) && one.songs.some(({ kind }) => kind === 'Opening')).sort(byRank)
  const most = Math.max(...free.map((one) => one.myScore ?? 0))
  const highest = free.filter((one) => (one.myScore ?? 0) === most)
  const pick = Math.floor(luck * highest.length)
  const near = decorate(1, [...highest.slice(pick), ...highest.slice(0, pick), ...free])
  near.push(...decorate(6 - favourite.length - near.length, walk))
  front.push(...decorate(2, beforeWall))
  const passing = decorate(6, walk)
  const far = decorate(12, walk)
  // The favourite's is the third place near the title.
  near.splice(2, 0, ...favourite)

  // ---- landscapes that only pass, and the one the flight ends beside
  // None is the drawing of a poster that decorates or of a card that a scene tells. They are the ones to
  // give way, since an anime has more landscapes than posters.
  const nextToPass = (one: Anime) => {
    const posters = [...ownOf(inOwnPicture.filter((other) => showOf(other) === showOf(one))), ...seconds.given(one)]
    const upright: string[] = []
    let next = landscapes.next(one)
    while (next && isAmong(next, posters)) {
      upright.push(next)
      next = landscapes.next(one, [], upright)
    }
    return next
  }
  const givePassing = (one: Anime) => landscapes.take(one, nextToPass(one))

  // The flight has none of the top show's own show.
  const others = walk.filter((one) => !hints(one))
  const loved = topFive.filter((one) => !hints(one))

  const best = [...[...others].sort(byRank), ...[...loved].reverse()]
  const isWide = (one: Anime) => {
    const next = nextToPass(one)
    return one.landscapes.some(({ url, width }) => url === next && width >= WIDE)
  }
  const last = best.find(isWide) ?? best.find(nextToPass)
  const end = last ? { anime: last, landscape: givePassing(last) } : null

  const stills = top ? [1, 2, 3, 4].flatMap(() => givePassing(top) ?? []) : []

  // The first 24 by time come late, because the Opening has just shown most of them.
  const seen = byTime.slice(0, 24)
  const line = [...others.filter((one) => !seen.includes(one)), ...others.filter((one) => seen.includes(one)), ...loved]
  const flight: Placed[] = []
  // A show gives another one only when every other has given as many, and three at most.
  for (const given of [0, 1, 2]) {
    for (const anime of line) {
      if (flight.length === 11 || landscapes.given(anime).length > given) continue
      const picture = givePassing(anime)
      if (picture) flight.push({ anime, picture })
    }
  }

  // The flight's cards come last: of those anime that have no landscape in it.
  const flown = [...flight.map(({ anime }) => anime), last]
  const cards = decorate(6, walk.filter((one) => !flown.includes(one)))

  // ---- those told, as many as their scenes show
  const series = all(story.topSeries?.animeIds)
  const namesake = series.find((one) => one.animeId === story.topSeries?.namesakeId)
  const around = series.filter((one) => one !== namesake).slice(0, 12)

  return {
    byId,
    // The Opening's: at rest near its words, flying past, and far behind.
    near,
    passing,
    far,
    // The flight through the hours: cards, then landscapes, then the one it ends beside.
    cards,
    flight,
    end,
    // In the story's order, so the namesake can stand anywhere in it.
    series: series.filter((one) => one === namesake || around.includes(one)),
    namesake,
    busiest: told(story.busiestDay?.anime).slice(0, 4),
    streak,
    front,
    wall: all(story.genre?.animeIds).slice(0, MOST_SMALL),
    studio: all(story.studio?.animeIds).slice(0, 11),
    take,
    seasons,
    favourites: told(story.genreFavourites),
    rewatched: told(story.rewatched?.anime).slice(0, 5),
    movie,
    topShow: reveal,
    // What the view flies past on its way to the top show.
    stills,
    topFive,
    compare,
  }
}

// Hands an anime's pictures out, best first: none twice, none that is the same artwork as one already
// given of its show or as one of `shown`, and none of `but`.
function handOut(picturesOf: (one: Anime) => string[], same: Same, compare: [string, string][]) {
  const gone = new Set<string>()
  const byShow = new Map<string, string[]>()
  const given = (one: Anime) => byShow.get(showOf(one)) ?? []
  const next = (one: Anime, shown: readonly string[] = [], but: readonly string[] = []) =>
    firstOther(picturesOf(one).filter((url) => !gone.has(url) && !but.includes(url)), [...shown, ...given(one)], same, compare)
  const take = (one: Anime, url: string | undefined) => {
    if (!url) return null
    gone.add(url)
    byShow.set(showOf(one), [...given(one), url])
    return url
  }
  return { given, next, take, give: (one: Anime, shown?: readonly string[]) => take(one, next(one, shown)) }
}
