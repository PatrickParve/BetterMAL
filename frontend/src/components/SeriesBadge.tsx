import './SeriesBadge.css'

// The "SERIES · N entries" line shown beneath a series result's title, in
// both the type-ahead dropdown row and the results-page card's meta slot
// (design.md decision 7) — entryCount covers every member, extras included
// (decision 8).
export function SeriesBadge({ entryCount }: { entryCount: number }) {
  return (
    <span className="series-badge">
      <span className="series-badge__pill">Series</span>
      {entryCount} {entryCount === 1 ? 'entry' : 'entries'}
    </span>
  )
}

// The studio suggestion's line beneath its name: the series badge with a studio
// modifier, "STUDIO · N anime", where N counts the stored anime that credit the
// studio (navigation-and-search "A studio suggestion is marked as a studio").
export function StudioBadge({ animeCount }: { animeCount: number }) {
  return (
    <span className="series-badge series-badge--studio">
      <span className="series-badge__pill">Studio</span>
      {animeCount} anime
    </span>
  )
}
