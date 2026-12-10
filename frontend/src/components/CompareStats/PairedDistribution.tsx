import type { ScoreDistributionBucketDto } from '../../api/types.ts'
import { scoreTier } from '../../utils/anime.ts'
import { formatShare } from '../../utils/scoreShare.ts'
// The score numerals take the profile distribution's tier colours from its own classes,
// so the two pages share one 10-to-1 colour mapping.
import '../ScoreDistribution.css'

export type SideDistribution = {
  buckets: readonly ScoreDistributionBucketDto[]
  scored: number
  meanScore: number | null
}

const SCORES = [10, 9, 8, 7, 6, 5, 4, 3, 2, 1]

// The Rating distribution box (comparison-stats "The rating distribution pairs our
// scores"): per score my line above theirs, each bar its line's share of that side's
// scored anime relative to the largest share on either side ("Paired bars compare
// shares"), then Scored and Mean score for both of us.
export function PairedDistribution({ mine, theirs }: { mine: SideDistribution; theirs: SideDistribution }) {
  const shares = [mine, theirs].flatMap((side) => side.buckets.map((bucket) => shareOf(side, bucket.count)))
  const largest = Math.max(0, ...shares)
  return (
    <section className="compare-stats__box compare-stats__box--dist">
      <div className="compare-stats__header-row">
        <h2>Rating distribution</h2>
        <div className="compare-stats__legend" aria-hidden="true">
          <span className="compare-stats__legend-item compare-stats__legend-item--mine">Mine</span>
          <span className="compare-stats__legend-item compare-stats__legend-item--theirs">Theirs</span>
        </div>
      </div>
      <div className="compare-stats__dist">
        {SCORES.map((score) => (
          <div
            key={score}
            className={`compare-stats__dist-row score-distribution__row--tiered score-distribution__row--tier-${scoreTier(score)}`}
          >
            <span className="score-distribution__label compare-stats__dist-score">{score}</span>
            <DistributionLine side="mine" count={countAt(mine, score)} distribution={mine} largest={largest} />
            <DistributionLine side="theirs" count={countAt(theirs, score)} distribution={theirs} largest={largest} />
          </div>
        ))}
      </div>
      <table className="compare-stats__table compare-stats__table--summary">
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
          <tr>
            <th scope="row">Scored</th>
            <td className="compare-stats__value--mine">{mine.scored}</td>
            <td className="compare-stats__value--theirs">{theirs.scored}</td>
          </tr>
          <tr>
            <th scope="row">Mean score</th>
            <td className="compare-stats__value--mine">{mine.meanScore?.toFixed(2) ?? '—'}</td>
            <td className="compare-stats__value--theirs">{theirs.meanScore?.toFixed(2) ?? '—'}</td>
          </tr>
        </tbody>
      </table>
    </section>
  )
}

function shareOf(side: SideDistribution, count: number): number {
  return side.scored > 0 ? count / side.scored : 0
}

function countAt(side: SideDistribution, score: number): number {
  return side.buckets.find((bucket) => bucket.score === score)?.count ?? 0
}

function DistributionLine({
  side,
  count,
  distribution,
  largest,
}: {
  side: 'mine' | 'theirs'
  count: number
  distribution: SideDistribution
  largest: number
}) {
  const share = formatShare(count, distribution.scored)
  const width = largest > 0 ? (shareOf(distribution, count) / largest) * 100 : 0
  return (
    <div className={`compare-stats__line compare-stats__line--${side}`}>
      <span className="visually-hidden">{side === 'mine' ? 'Mine' : 'Theirs'}</span>
      <div className="compare-stats__track">
        <div className="compare-stats__bar" style={{ width: `${width}%` }} />
      </div>
      <span className="compare-stats__count">{count}</span>
      <span className="compare-stats__share">{share ?? ''}</span>
    </div>
  )
}
