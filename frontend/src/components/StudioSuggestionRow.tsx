import { StudioBadge } from './SeriesBadge.tsx'
import { StudioSeal } from './StudioSeal.tsx'

// A studio's row in a search dropdown (navigation-and-search "A studio suggestion is marked
// as a studio", add-studio-pages design.md D9): the studio's small seal in the picture slot,
// and its name with the "Studio" badge and its number of anime beneath it, in the row height
// SearchBar.css gives every suggestion. Shared by the anime dropdowns, which one studio can
// lead, and the search page's Studios mode, which lists nothing else, so a studio looks the
// same in each.
export function StudioSuggestionRow({
  name,
  animeCount,
  onPick,
}: {
  name: string
  animeCount: number
  onPick: (name: string) => void
}) {
  return (
    <li>
      <button type="button" className="search-bar__result search-bar__result--studio" onClick={() => onPick(name)}>
        <StudioSeal name={name} small className="search-bar__studio-mark" />
        <span className="search-bar__result-text">
          <span className="search-bar__result-title">{name}</span>
          <StudioBadge animeCount={animeCount} />
        </span>
      </button>
    </li>
  )
}
