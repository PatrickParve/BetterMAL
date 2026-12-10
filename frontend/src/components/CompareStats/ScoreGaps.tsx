import type { ScoreGaps as ScoreGapCounts } from '../../utils/compare.ts'
import { formatShare } from '../../utils/scoreShare.ts'

const GAP_LABELS = ['Same score', '1 apart', '2 apart', '3 apart', '4+ apart']

// The Score gaps box (comparison-stats "Score gaps" and "The average gap"): of the
// anime we've both scored, how many are how far apart, each bar relative to the
// largest of the five, then the average gap. Drawn only while something is scored on
// both sides.
export function ScoreGaps({ gaps, scoredByBoth, averageGap }: { gaps: ScoreGapCounts; scoredByBoth: number; averageGap: number }) {
  const largest = Math.max(0, ...gaps)
  return (
    <section className="compare-stats__box compare-stats__box--gaps">
      <h2>Score gaps</h2>
      <div className="compare-stats__gaps">
        {GAP_LABELS.map((label, index) => {
          const count = gaps[index]
          return (
            <div key={label} className="compare-stats__gap-row">
              <span className="compare-stats__gap-label">{label}</span>
              <div className="compare-stats__track">
                <div className="compare-stats__bar compare-stats__bar--gap" style={{ width: `${largest > 0 ? (count / largest) * 100 : 0}%` }} />
              </div>
              <span className="compare-stats__count">{count}</span>
              <span className="compare-stats__share">{formatShare(count, scoredByBoth) ?? ''}</span>
            </div>
          )
        })}
      </div>
      <p className="compare-stats__average">Average gap: {averageGap.toFixed(1)}</p>
    </section>
  )
}
