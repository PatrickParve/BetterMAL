import type { AnimeStatsDto } from '../api/types.ts'

// The twelve Anime stats, with the names and in the order the profile shows them
// (profile-stats "Anime stats computed from local data"). The compare page sets the
// same twelve side by side (add-compare-stats design.md D9).
export const STAT_LABELS: { key: keyof AnimeStatsDto; label: string }[] = [
  { key: 'totalEntries', label: 'Total entries' },
  { key: 'completed', label: 'Completed' },
  { key: 'watching', label: 'Watching' },
  { key: 'rewatching', label: 'Rewatching' },
  { key: 'planToWatch', label: 'Plan to watch' },
  { key: 'onHold', label: 'On-hold' },
  { key: 'dropped', label: 'Dropped' },
  { key: 'days', label: 'Days' },
  { key: 'rewatched', label: 'Rewatched' },
  { key: 'rewatchedEpisodes', label: 'Rewatched ep' },
  { key: 'episodes', label: 'Episodes' },
  { key: 'movies', label: 'Movies' },
]

export function formatStatValue(key: keyof AnimeStatsDto, value: number | null): string {
  if (value === null) return '—'
  if (key === 'days') return value.toFixed(1)
  return String(value)
}
