import { seasonLabel } from '../../utils/anime.ts'
import { formatStatValue, STAT_LABELS } from '../../utils/animeStats.ts'
import type { CompareSummary } from '../../utils/compare.ts'
import type { SideStats, StatsGroup } from '../../utils/compareStats.ts'
import { tasteMeta, type TasteBasis } from '../../utils/tasteRankings.ts'
import { TasteBasisTabs } from '../Taste/TasteBasisTabs.tsx'
import { PairedDistribution } from './PairedDistribution.tsx'
import { ScoreGaps } from './ScoreGaps.tsx'
import { SideBySideCombos } from './SideBySideCombos.tsx'
import { SideBySideList, type SideBySideRow, type StatsFamily } from './SideBySideList.tsx'
import './CompareStats.css'

type CompareStatsProps = {
  mine: SideStats
  theirs: SideStats
  summary: CompareSummary
  // The stored tab of each box. A stored Highest rated that isn't offered reads as
  // Most watched, without the stored value being rewritten.
  genresBasis: TasteBasis
  onGenresBasis: (basis: TasteBasis) => void
  studiosBasis: TasteBasis
  onStudiosBasis: (basis: TasteBasis) => void
}

// The compare page's stats area (comparison-stats, add-compare-stats design.md D9):
// my figures beside theirs, in four rows on a wide window and stacked on a narrow one.
// In the first, Anime stats sits above Score gaps beside Rating distribution, and the
// three end level. A box with nothing to show on either side is not drawn.
export function CompareStats({ mine, theirs, summary, genresBasis, onGenresBasis, studiosBasis, onStudiosBasis }: CompareStatsProps) {
  const anyScored = mine.scored > 0 || theirs.scored > 0
  const firstRow = !anyScored ? 'single' : summary.averageGap !== null ? 'full' : 'pair'
  // The twelve figures in two halves side by side, so the box is as short as the rest.
  const halves = [STAT_LABELS.slice(0, 6), STAT_LABELS.slice(6)]
  const anyGenres = mine.genres.mostWatched.length > 0 || theirs.genres.mostWatched.length > 0
  const anyStudios = mine.studios.mostWatched.length > 0 || theirs.studios.mostWatched.length > 0
  const anyYears = mine.years.length > 0 || theirs.years.length > 0
  const anySeasons = mine.seasons.length > 0 || theirs.seasons.length > 0

  return (
    <div className="compare-stats">
      <div className={`compare-stats__row compare-stats__row--first-${firstRow}`}>
        <section className="compare-stats__box compare-stats__box--stats">
          <h2>Anime stats</h2>
          <div className="compare-stats__stat-tables">
            {halves.map((half) => (
              <table key={half[0].key} className="compare-stats__table">
                <thead>
                  <tr>
                    <td />
                    <th scope="col" className="compare-stats__col--mine">
                      Mine
                    </th>
                    <th scope="col" className="compare-stats__col--theirs">
                      Theirs
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {half.map(({ key, label }) => (
                    <tr key={key}>
                      <th scope="row">{label}</th>
                      <td className="compare-stats__value--mine">{formatStatValue(key, mine.stats[key])}</td>
                      <td className="compare-stats__value--theirs">{formatStatValue(key, theirs.stats[key])}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            ))}
          </div>
        </section>
        {anyScored && <PairedDistribution mine={mine} theirs={theirs} />}
        {summary.averageGap !== null && (
          <ScoreGaps gaps={summary.gaps} scoredByBoth={summary.scoredByBoth} averageGap={summary.averageGap} />
        )}
      </div>

      {(anyGenres || anyStudios) && (
        <div className="compare-stats__row compare-stats__row--pair">
          {anyGenres && (
            <TasteBox title="Top genres" family="genre" noun="genres" mine={mine.genres} theirs={theirs.genres} stored={genresBasis} onSelect={onGenresBasis} />
          )}
          {anyStudios && (
            <TasteBox title="Top studios" family="studio" noun="studios" mine={mine.studios} theirs={theirs.studios} stored={studiosBasis} onSelect={onStudiosBasis} />
          )}
        </div>
      )}

      {(mine.trios.length > 0 || theirs.trios.length > 0) && <SideBySideCombos mine={mine.trios} theirs={theirs.trios} />}

      {(anyYears || anySeasons) && (
        <div className="compare-stats__row compare-stats__row--pair">
          {anyYears && (
            <SideBySideList
              title="Favourite years"
              family="year"
              mine={mine.years.map((year) => ({ key: String(year.year), label: String(year.year), meta: rankedMeta(year) }))}
              theirs={theirs.years.map((year) => ({ key: String(year.year), label: String(year.year), meta: rankedMeta(year) }))}
              emptyText="No years"
            />
          )}
          {anySeasons && (
            <SideBySideList
              title="Favourite seasons"
              family="season"
              mine={mine.seasons.map(seasonRow)}
              theirs={theirs.seasons.map(seasonRow)}
              emptyText="No seasons"
            />
          )}
        </div>
      )}
    </div>
  )
}

// Top genres or Top studios: the profile's two tabs, one choice ordering both sides.
// Highest rated is offered only while a side has a genre or studio with a scored anime.
function TasteBox({
  title,
  family,
  noun,
  mine,
  theirs,
  stored,
  onSelect,
}: {
  title: string
  family: StatsFamily
  noun: 'genres' | 'studios'
  mine: SideStats['genres']
  theirs: SideStats['genres']
  stored: TasteBasis
  onSelect: (basis: TasteBasis) => void
}) {
  const rated = mine.highestRated.length > 0 || theirs.highestRated.length > 0
  const basis: TasteBasis = rated ? stored : 'count'
  const rows = (side: SideStats['genres']): SideBySideRow[] =>
    (basis === 'count' ? side.mostWatched : side.highestRated).map((group: StatsGroup) => ({
      key: group.name,
      label: group.name,
      meta: tasteMeta(group, basis),
    }))
  return (
    <SideBySideList
      title={title}
      family={family}
      mine={rows(mine)}
      theirs={rows(theirs)}
      emptyText={basis === 'score' ? 'Nothing scored' : noun === 'genres' ? 'No genres' : 'No studios'}
      controls={rated ? <TasteBasisTabs label={`Order ${noun} by`} selected={basis} onSelect={onSelect} /> : undefined}
    />
  )
}

// A favourite year's or season's figure, as the profile's favourites read.
function rankedMeta(row: { scoredCount: number; weightedScore: number }): string {
  return `${row.scoredCount} scored · ${row.weightedScore.toFixed(2)}`
}

function seasonRow(row: SideStats['seasons'][number]): SideBySideRow {
  return { key: `${row.year}-${row.season}`, label: `${seasonLabel(row.season)} ${row.year}`, meta: rankedMeta(row) }
}
