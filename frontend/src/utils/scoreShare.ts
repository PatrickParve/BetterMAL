// A count's share of a side's scored anime, as the rating distribution shows it. `<1%`
// covers a bucket that has anime in it but rounds down to nothing: showing a flat 0%
// there would read as "no anime has this score", which is false. No share at all
// renders when nothing is rated, since a percentage of zero is a meaningless
// comparison. Shared by the profile's distribution and the compare page's paired one
// and score gaps (add-compare-stats design.md D9).
export function formatShare(count: number, totalRated: number): string | null {
  if (totalRated === 0) return null
  const rounded = Math.round((count / totalRated) * 100)
  if (count > 0 && rounded === 0) return '<1%'
  return `${rounded}%`
}
