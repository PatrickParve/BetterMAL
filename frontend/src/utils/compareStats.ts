import type { AnimeStatsDto, ScoreDistributionBucketDto, TasteComboDto, WatchStatus } from '../api/types.ts'
import type { CompareRow } from './compare.ts'

// The compare page's stats (add-compare-stats design.md D1, D2): one side's figures,
// worked out in the browser by the rules the profile's figures follow on the server, so
// my column reads what my profile reads. Each function names the C# it mirrors, and the
// two have to move together. JavaScript numbers are the same IEEE-754 doubles as C#'s,
// so the same operations in the same order give the same bits; that is why weighted
// scores are compared with === and no epsilon, as GroupRanking.CompareGroups does.

// One anime of one side's list: that side's hold on it, and what the app has stored
// about the anime itself (null or empty where nothing is known).
export type StatsEntry = {
  status: WatchStatus
  score: number | null
  episodesWatched: number
  rewatchCount: number
  mediaType: string | null
  totalEpisodes: number | null
  averageEpisodeDurationSeconds: number | null
  genres: readonly string[]
  studios: readonly string[]
  // An ISO day, YYYY-MM-DD.
  airedFrom: string | null
}

// A genre or a studio. `weightedScore` is rounded to two decimals, as the server sends it.
export type StatsGroup = {
  name: string
  animeCount: number
  scoredCount: number
  weightedScore: number | null
}

export type StatsSeason = 'winter' | 'spring' | 'summer' | 'fall'

export type StatsYear = { year: number; scoredCount: number; weightedScore: number }
export type StatsSeasonRank = { year: number; season: StatsSeason; scoredCount: number; weightedScore: number }

export type SideStats = {
  stats: AnimeStatsDto
  // Scores 1 to 10, ascending, as the profile's distribution gets them.
  buckets: ScoreDistributionBucketDto[]
  scored: number
  meanScore: number | null
  genres: { mostWatched: StatsGroup[]; highestRated: StatsGroup[] }
  studios: { mostWatched: StatsGroup[]; highestRated: StatsGroup[] }
  trios: TasteComboDto[]
  years: StatsYear[]
  seasons: StatsSeasonRank[]
}

// How many rows each list of the compare page shows.
export const COMPARE_STATS_LIMIT = 5

// ProfileService.AssumedMinutesPerEpisode, the runtime of an episode whose length isn't
// stored.
const ASSUMED_EPISODE_SECONDS = 24 * 60
// TasteStatsBuilder's trust thresholds, and RecapRankingBuilder's.
const GENRE_TRUST_THRESHOLD = 10
const STUDIO_TRUST_THRESHOLD = 5
const SEASON_TRUST_THRESHOLD = 5
const YEAR_TRUST_THRESHOLD = 20
// TasteStatsBuilder.MinimumCombinationAnime: a combination of one anime is not a combination.
const MINIMUM_COMBINATION_ANIME = 2
// TasteNames.Demographics, matched exactly as MyAnimeList stores them.
const DEMOGRAPHICS: ReadonlySet<string> = new Set(['Shounen', 'Seinen', 'Shoujo', 'Josei', 'Kids'])
const SEASONS: readonly StatsSeason[] = ['winter', 'spring', 'summer', 'fall']
// What .NET's char.IsWhiteSpace takes for white space, for string.IsNullOrWhiteSpace.
const BLANK = /^[\t\n\v\f\r \u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]*$/

// The rows of one side, as entries.
export function statsEntries(rows: readonly CompareRow[], side: 'mine' | 'theirs'): StatsEntry[] {
  const entries: StatsEntry[] = []
  for (const row of rows) {
    const held = row[side]
    if (!held) continue
    entries.push({
      status: held.status,
      score: held.score,
      episodesWatched: held.episodesWatched,
      rewatchCount: held.rewatchCount,
      mediaType: row.mediaType,
      totalEpisodes: row.totalEpisodes,
      averageEpisodeDurationSeconds: row.averageEpisodeDurationSeconds,
      genres: row.genres,
      studios: row.studios,
      airedFrom: row.airedFrom,
    })
  }
  return entries
}

// Every figure the compare page shows for one side.
export function sideStats(entries: readonly StatsEntry[]): SideStats {
  const wholeListMean = scoredMean(entries)
  // taste-stats' counted set: every entry but Plan to watch.
  const counted = entries.filter((entry) => entry.status !== 'PlanToWatch')
  const genres = rankGroups(counted, genresOf, GENRE_TRUST_THRESHOLD, wholeListMean)
  const studios = rankGroups(counted, studiosOf, STUDIO_TRUST_THRESHOLD, wholeListMean)
  const { buckets, scored, meanScore } = scoreDistribution(entries)
  const { seasons, years } = favouriteSeasonsAndYears(entries)
  return {
    stats: animeStats(entries),
    buckets,
    scored,
    meanScore,
    genres: { mostWatched: genres.mostWatched.slice(0, COMPARE_STATS_LIMIT), highestRated: genres.highestRated.slice(0, COMPARE_STATS_LIMIT) },
    studios: { mostWatched: studios.mostWatched.slice(0, COMPARE_STATS_LIMIT), highestRated: studios.highestRated.slice(0, COMPARE_STATS_LIMIT) },
    trios: trios(counted, wholeListMean, COMPARE_STATS_LIMIT),
    years: years.slice(0, COMPARE_STATS_LIMIT),
    seasons: seasons.slice(0, COMPARE_STATS_LIMIT),
  }
}

// ---- rounding --------------------------------------------------------------------

// .NET's Math.Round(double, int): scale by 10^digits, round half to even, scale back, for
// a value under 1e16 (larger ones are returned as they are). Plain toFixed rounds half up,
// and on the exact binary value, so a mean of 7.125 would read 7.13 instead of 7.12.
export function roundLikeServer(x: number, digits: number): number {
  if (!(Math.abs(x) < 1e16)) return x
  const power = 10 ** digits
  return roundHalfToEven(x * power) / power
}

function roundHalfToEven(x: number): number {
  const floor = Math.floor(x)
  const fraction = x - floor
  if (fraction < 0.5) return floor
  if (fraction > 0.5) return floor + 1
  return floor % 2 === 0 ? floor : floor + 1
}

// ---- names -------------------------------------------------------------------------

// TasteStatsBuilder.CompareNames: alphabetical ignoring case, as .NET's OrdinalIgnoreCase
// compares (code unit by code unit, each uppercased), then exactly, so two names that
// differ only in case still order the same way every time. Never localeCompare.
export function compareNames(a: string, b: string): number {
  const length = Math.min(a.length, b.length)
  for (let i = 0; i < length; i++) {
    const unitA = a.charCodeAt(i)
    const unitB = b.charCodeAt(i)
    if (unitA === unitB) continue
    const upperA = upperUnit(unitA)
    const upperB = upperUnit(unitB)
    if (upperA !== upperB) return upperA - upperB
  }
  if (a.length !== b.length) return a.length - b.length
  return a < b ? -1 : a > b ? 1 : 0
}

// A code unit's simple uppercase: one whose uppercase is more than one unit keeps its own.
function upperUnit(unit: number): number {
  if (unit < 0x80) return unit >= 0x61 && unit <= 0x7a ? unit - 0x20 : unit
  const upper = String.fromCharCode(unit).toUpperCase()
  return upper.length === 1 ? upper.charCodeAt(0) : unit
}

// TasteStatsBuilder.GenresOf: the stored names minus the five demographics and blanks,
// each once.
function genresOf(entry: StatsEntry): string[] {
  return distinct(entry.genres.filter((name) => !BLANK.test(name) && !DEMOGRAPHICS.has(name)))
}

// TasteStatsBuilder.StudiosOf: the stored names minus blanks, each once.
function studiosOf(entry: StatsEntry): string[] {
  return distinct(entry.studios.filter((name) => !BLANK.test(name)))
}

function distinct(names: readonly string[]): string[] {
  return [...new Set(names)]
}

// ---- anime stats ----------------------------------------------------------------------

// ProfileService.BuildStats over WatchMath: Episodes counts first viewings, movies and
// music left out; Rewatched ep counts every rewatched episode, films included, plus the
// episodes of a rewatch in progress; Days sums both over every entry.
export function animeStats(entries: readonly StatsEntry[]): AnimeStatsDto {
  const stats: AnimeStatsDto = {
    days: 0,
    watching: 0,
    completed: 0,
    onHold: 0,
    dropped: 0,
    planToWatch: 0,
    totalEntries: entries.length,
    rewatched: 0,
    rewatchedEpisodes: 0,
    episodes: 0,
    movies: 0,
    rewatching: 0,
  }
  let totalSeconds = 0
  for (const entry of entries) {
    if (entry.status === 'Watching') stats.watching++
    else if (entry.status === 'Completed') stats.completed++
    else if (entry.status === 'OnHold') stats.onHold++
    else if (entry.status === 'Dropped') stats.dropped++
    else if (entry.status === 'PlanToWatch') stats.planToWatch++
    else if (entry.status === 'Rewatching') stats.rewatching++
    if (entry.rewatchCount > 0) stats.rewatched++

    const firstViewing = firstViewingEpisodes(entry)
    const rewatched = rewatchEpisodesIncludingCurrentRun(entry)
    stats.rewatchedEpisodes += rewatched
    const movie = isMediaType(entry, 'MOVIE')
    if (!movie && !isMediaType(entry, 'MUSIC')) stats.episodes += firstViewing
    if (movie && entry.episodesWatched > 0) stats.movies++
    totalSeconds += (firstViewing + rewatched) * episodeSeconds(entry)
  }
  stats.days = roundLikeServer(totalSeconds / 86400, 1)
  return stats
}

// WatchMath.EpisodeSeconds.
function episodeSeconds(entry: StatsEntry): number {
  return entry.averageEpisodeDurationSeconds ?? ASSUMED_EPISODE_SECONDS
}

// WatchMath.FirstViewingEpisodes: a rewatch in progress has finished its first viewing.
function firstViewingEpisodes(entry: StatsEntry): number {
  return entry.status === 'Rewatching' ? (entry.totalEpisodes ?? entry.episodesWatched) : entry.episodesWatched
}

// WatchMath.RewatchEpisodesIncludingCurrentRun: a full run per recorded rewatch, plus
// the episodes of a rewatch in progress.
function rewatchEpisodesIncludingCurrentRun(entry: StatsEntry): number {
  return (
    entry.rewatchCount * (entry.totalEpisodes ?? entry.episodesWatched) +
    (entry.status === 'Rewatching' ? entry.episodesWatched : 0)
  )
}

// WatchMath.IsMovie and IsMusic: the media type, ignoring case.
function isMediaType(entry: StatsEntry, upper: 'MOVIE' | 'MUSIC'): boolean {
  const type = entry.mediaType
  if (type === null || type.length !== upper.length) return false
  for (let i = 0; i < type.length; i++) {
    if (upperUnit(type.charCodeAt(i)) !== upper.charCodeAt(i)) return false
  }
  return true
}

// ---- the rating distribution -----------------------------------------------------------

// ProfileService.BuildScoreDistribution: every scored entry, Plan to watch included.
export function scoreDistribution(entries: readonly StatsEntry[]): {
  buckets: ScoreDistributionBucketDto[]
  scored: number
  meanScore: number | null
} {
  const counts = new Array<number>(11).fill(0)
  let scored = 0
  let sum = 0
  for (const entry of entries) {
    if (entry.score === null) continue
    counts[entry.score]++
    scored++
    sum += entry.score
  }
  const buckets: ScoreDistributionBucketDto[] = []
  for (let score = 1; score <= 10; score++) buckets.push({ score, count: counts[score] })
  return { buckets, scored, meanScore: scored > 0 ? roundLikeServer(sum / scored, 2) : null }
}

// RecapRankingBuilder.ScoredMean: C, the side's mean over every scored entry of its whole
// list, Plan to watch included; null when nothing is scored.
export function scoredMean(entries: readonly StatsEntry[]): number | null {
  let count = 0
  let sum = 0
  for (const entry of entries) {
    if (entry.score === null) continue
    count++
    sum += entry.score
  }
  return count > 0 ? sum / count : null
}

// ---- groups ----------------------------------------------------------------------------

type Group = {
  name: string
  count: number
  scored: number
  weighted: number | null
  histogram: number[]
}

// GroupRanking.WeightedAverage: W = (v / (v + m)) * R + (m / (v + m)) * C, in that order.
function weightedAverage(scoreSum: number, v: number, mean: number, m: number): number {
  const r = scoreSum / v
  return (v / (v + m)) * r + (m / (v + m)) * mean
}

// GroupRanking.CompareGroups: the weighted score, the scored count, the scores from 10
// down to 1, then the caller's last key. Negative means a ranks ahead of b.
function compareGroups(
  a: { weighted: number; scored: number; histogram: number[] },
  b: { weighted: number; scored: number; histogram: number[] },
  thenBy: () => number,
): number {
  if (a.weighted !== b.weighted) return a.weighted > b.weighted ? -1 : 1
  if (a.scored !== b.scored) return a.scored > b.scored ? -1 : 1
  for (let score = 10; score >= 1; score--) {
    if (a.histogram[score] !== b.histogram[score]) return a.histogram[score] > b.histogram[score] ? -1 : 1
  }
  return thenBy()
}

// TasteStatsBuilder.CompareWeightedThenNames: a score ahead of none, then the caller's key.
function compareWeightedThen(a: number | null, b: number | null, thenBy: () => number): number {
  if (a !== null && b !== null) {
    if (a !== b) return a > b ? -1 : 1
  } else if (a !== null) {
    return -1
  } else if (b !== null) {
    return 1
  }
  return thenBy()
}

// Tallies a group's entries: its count, scored count, score sum and histogram.
function tally(name: string, members: readonly StatsEntry[], wholeListMean: number | null, threshold: number): Group {
  const histogram = new Array<number>(11).fill(0)
  let scored = 0
  let sum = 0
  for (const entry of members) {
    if (entry.score === null) continue
    histogram[entry.score]++
    scored++
    sum += entry.score
  }
  const weighted = scored > 0 && wholeListMean !== null ? weightedAverage(sum, scored, wholeListMean, threshold) : null
  return { name, count: members.length, scored, weighted, histogram }
}

function toStatsGroup(group: Group): StatsGroup {
  return {
    name: group.name,
    animeCount: group.count,
    scoredCount: group.scored,
    weightedScore: group.weighted === null ? null : roundLikeServer(group.weighted, 2),
  }
}

// TasteStatsBuilder.RankGroups: every genre or studio of the counted set, in both orders.
// Most watched is the anime count, then the weighted score (one with a score first), then
// the name; Highest rated holds only the groups with a weighted score, in CompareGroups'
// order ending on the name.
export function rankGroups(
  counted: readonly StatsEntry[],
  namesOf: (entry: StatsEntry) => string[],
  threshold: number,
  wholeListMean: number | null,
): { mostWatched: StatsGroup[]; highestRated: StatsGroup[] } {
  const byName = new Map<string, StatsEntry[]>()
  for (const entry of counted) {
    for (const name of namesOf(entry)) {
      const members = byName.get(name)
      if (members) members.push(entry)
      else byName.set(name, [entry])
    }
  }
  const groups = [...byName].map(([name, members]) => tally(name, members, wholeListMean, threshold))

  const mostWatched = [...groups].sort((a, b) =>
    a.count !== b.count ? (a.count > b.count ? -1 : 1) : compareWeightedThen(a.weighted, b.weighted, () => compareNames(a.name, b.name)),
  )
  const highestRated = groups
    .filter((group): group is Group & { weighted: number } => group.weighted !== null)
    .sort((a, b) => compareGroups(a, b, () => compareNames(a.name, b.name)))
  return { mostWatched: mostWatched.map(toStatsGroup), highestRated: highestRated.map(toStatsGroup) }
}

export function genreGroups(counted: readonly StatsEntry[], wholeListMean: number | null) {
  return rankGroups(counted, genresOf, GENRE_TRUST_THRESHOLD, wholeListMean)
}

export function studioGroups(counted: readonly StatsEntry[], wholeListMean: number | null) {
  return rankGroups(counted, studiosOf, STUDIO_TRUST_THRESHOLD, wholeListMean)
}

// ---- trios -----------------------------------------------------------------------------

// TasteStatsBuilder.Combinations at size 3: every three genres an anime of the counted set
// carries, named alphabetically, kept when at least two anime carry them; ordered by
// count, then weighted score at the genre threshold, then the names
// (TasteStatsBuilder.CompareNameLists).
//
// Counted by number, not by name, since a long list can make a great many trios (5,000
// anime of eight genres each make 280,000; add-compare-stats task 6.3). Each genre name is
// ranked once in compareNames' order, and a trio is keyed by its three ranks as one number.
// A trio keeps only what tally() reads of its anime: their count, scored count and score
// sum. Because the ranks follow compareNames, a trio's names come out alphabetically, and
// comparing two trios' ranks in turn compares their names as CompareNameLists does.
export function trios(counted: readonly StatsEntry[], wholeListMean: number | null, limit: number): TasteComboDto[] {
  const carried: { score: number | null; genres: string[] }[] = []
  const rankOf = new Map<string, number>()
  for (const entry of counted) {
    const genres = genresOf(entry)
    if (genres.length < 3) continue
    carried.push({ score: entry.score, genres })
    for (const name of genres) rankOf.set(name, 0)
  }
  const names = [...rankOf.keys()].sort(compareNames)
  names.forEach((name, rank) => rankOf.set(name, rank))
  const size = names.length
  const byKey = new Map<number, Trio>()
  for (const { score, genres } of carried) {
    const ranks = genres.map((name) => rankOf.get(name)!).sort((a, b) => a - b)
    for (let i = 0; i < ranks.length; i++) {
      for (let j = i + 1; j < ranks.length; j++) {
        const pair = (ranks[i] * size + ranks[j]) * size
        for (let k = j + 1; k < ranks.length; k++) {
          let trio = byKey.get(pair + ranks[k])
          if (trio === undefined) {
            trio = { ranks: [ranks[i], ranks[j], ranks[k]], count: 0, scored: 0, sum: 0, weighted: null }
            byKey.set(pair + ranks[k], trio)
          }
          trio.count++
          if (score !== null) {
            trio.scored++
            trio.sum += score
          }
        }
      }
    }
  }
  const kept: Trio[] = []
  for (const trio of byKey.values()) {
    if (trio.count < MINIMUM_COMBINATION_ANIME) continue
    trio.weighted = trio.scored > 0 && wholeListMean !== null ? weightedAverage(trio.sum, trio.scored, wholeListMean, GENRE_TRUST_THRESHOLD) : null
    kept.push(trio)
  }
  return kept
    .sort((a, b) =>
      a.count !== b.count ? (a.count > b.count ? -1 : 1) : compareWeightedThen(a.weighted, b.weighted, () => compareRanks(a.ranks, b.ranks)),
    )
    .slice(0, limit)
    .map((trio) => ({ genres: trio.ranks.map((rank) => names[rank]), animeCount: trio.count }))
}

type Trio = { ranks: [number, number, number]; count: number; scored: number; sum: number; weighted: number | null }

function compareRanks(a: readonly number[], b: readonly number[]): number {
  return a[0] - b[0] || a[1] - b[1] || a[2] - b[2]
}

// ---- favourite seasons and years ----------------------------------------------------------

// ProfileService.BuildFavouriteSeasonsAndYears over RecapRankingBuilder: the scored
// entries with an air date, Plan to watch included, grouped by the year and by the
// season their air date falls in, ranked by CompareGroups and then newest first.
export function favouriteSeasonsAndYears(entries: readonly StatsEntry[]): {
  seasons: StatsSeasonRank[]
  years: StatsYear[]
} {
  const mean = scoredMean(entries)
  if (mean === null) return { seasons: [], years: [] }

  const bySeason = new Map<number, StatsEntry[]>()
  const byYear = new Map<number, StatsEntry[]>()
  for (const entry of entries) {
    if (entry.airedFrom === null || entry.score === null) continue
    const { year, seasonIndex } = seasonOf(entry.airedFrom)
    const point = year * 4 + seasonIndex
    const inSeason = bySeason.get(point)
    if (inSeason) inSeason.push(entry)
    else bySeason.set(point, [entry])
    const inYear = byYear.get(year)
    if (inYear) inYear.push(entry)
    else byYear.set(year, [entry])
  }

  const seasons = [...bySeason]
    .map(([point, members]) => ({ point, group: tally('', members, mean, SEASON_TRUST_THRESHOLD) as Group & { weighted: number } }))
    .sort((a, b) => compareGroups(a.group, b.group, () => newestFirst(a.point, b.point)))
    .map(({ point, group }) => ({
      year: Math.floor(point / 4),
      season: SEASONS[point % 4],
      scoredCount: group.scored,
      weightedScore: roundLikeServer(group.weighted, 2),
    }))
  const years = [...byYear]
    .map(([year, members]) => ({ year, group: tally('', members, mean, YEAR_TRUST_THRESHOLD) as Group & { weighted: number } }))
    .sort((a, b) => compareGroups(a.group, b.group, () => newestFirst(a.year, b.year)))
    .map(({ year, group }) => ({ year, scoredCount: group.scored, weightedScore: roundLikeServer(group.weighted, 2) }))
  return { seasons, years }
}

// RecapRankingBuilder.NewestFirst.
function newestFirst(a: number, b: number): number {
  return a > b ? -1 : a < b ? 1 : 0
}

// SeasonCalendar.GetSeasonFor, read from the ISO day's own digits with no Date, so no time
// zone can shift it: winter is January to March, spring April to June, summer July to
// September, fall October to December.
function seasonOf(isoDay: string): { year: number; seasonIndex: number } {
  const year = Number(isoDay.slice(0, 4))
  const month = Number(isoDay.slice(5, 7))
  return { year, seasonIndex: Math.floor((month - 1) / 3) }
}
