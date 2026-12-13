import type { TasteBasis } from '../../utils/tasteRankings.ts'
import './TasteBasisTabs.css'

// Top genres' and Top studios' two orders (profile-stats "Top genres and Top
// studios"): the same two tabs on both, Most watched first. `Highest rated` is
// offered only while some row has a scored anime; the caller leaves the tabs out
// otherwise. Shared by the profile and the compare page's stats
// (add-compare-stats design.md D9).
const TASTE_BASIS_TABS: { value: TasteBasis; label: string }[] = [
  { value: 'count', label: 'Most watched' },
  { value: 'score', label: 'Highest rated' },
]

export function TasteBasisTabs({
  label,
  selected,
  onSelect,
}: {
  label: string
  selected: TasteBasis
  onSelect: (basis: TasteBasis) => void
}) {
  return <OrderTabs label={label} tabs={TASTE_BASIS_TABS} selected={selected} onSelect={onSelect} />
}

// A row of order tabs in the profile's scope-control look, the selected one carrying the
// section's family: the two above, and Top studios' three (Most watched, Highest rated,
// Time spent) on the profile and in a studio page's overlay (add-studio-pages design.md
// D12). The caller passes only the tabs it offers.
export function OrderTabs<T extends string>({
  label,
  tabs,
  selected,
  onSelect,
}: {
  label: string
  tabs: readonly { value: T; label: string }[]
  selected: T
  onSelect: (value: T) => void
}) {
  return (
    <div className="profile-media-tabs profile-media-tabs--family" role="tablist" aria-label={label}>
      {tabs.map((tab) => (
        <button
          key={tab.value}
          type="button"
          role="tab"
          aria-selected={selected === tab.value}
          className={
            selected === tab.value ? 'profile-media-tabs__tab profile-media-tabs__tab--active' : 'profile-media-tabs__tab'
          }
          onClick={() => onSelect(tab.value)}
        >
          {tab.label}
        </button>
      ))}
    </div>
  )
}
