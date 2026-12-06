// The score board's grouping rule, shared by the recap's board and the profile's
// all-time board (add-profile-score-board design.md D3) so the two lay their slots out
// alike. It lives here rather than in ScoreBoardOverlay.tsx because a component file
// may only export components.

// What the board draws and orders a slot by. RecapRowDto and ScoreBoardItemDto both
// have these fields, so either page's rows can fill a board.
export type ScoreBoardItem = {
  animeId: number
  title: string
  englishTitle: string | null
  pictureUrl: string | null
  myScore: number | null
  myRank: number | null
}

export type ScoreBoardGroup<T extends ScoreBoardItem = ScoreBoardItem> = { score: number; items: T[] }

// Ten ascending slots for scores 1-10, matching
// ProfileService.BuildScoreDistribution's shape (design.md decision 3) —
// computed over every included entry of the period, not the top 10's
// media-type-narrowed set (design.md decision 4). Carries the entries
// themselves, not only a count, so the rating distribution's buckets and the
// score board's slots (add-recap-score-board-and-hold-scroll's design.md
// decision 1) are both derived from this one selection rule and can never
// disagree about how many anime carry a score.
// anime-ranking: within a slot, anime are ordered by rank — best-ranked
// first, unranked last (ordered by title among other unranked members) —
// per list-recaps spec "The score board lays a period out by score".
export function compareByRankThenTitle(a: ScoreBoardItem, b: ScoreBoardItem): number {
  if (a.myRank != null && b.myRank != null) return a.myRank - b.myRank
  if (a.myRank != null) return -1
  if (b.myRank != null) return 1
  return a.title.localeCompare(b.title)
}

export function scoreGroupsOf<T extends ScoreBoardItem>(items: T[]): ScoreBoardGroup<T>[] {
  const byScore = new Map<number, T[]>()
  for (const item of items) {
    if (item.myScore == null) continue
    const list = byScore.get(item.myScore)
    if (list) list.push(item)
    else byScore.set(item.myScore, [item])
  }
  return Array.from({ length: 10 }, (_, i) => i + 1).map((score) => ({
    score,
    items: (byScore.get(score) ?? []).sort(compareByRankThenTitle),
  }))
}
