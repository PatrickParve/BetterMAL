import type { Edition } from '../stage/stageData.ts'

// Which edition a year's Wrapped plays in (redesign-wrapped-engine design.md D12), each in a chunk of
// its own that only an opened Wrapped fetches. One is called by the first year it was made for.
const EDITIONS: Record<number, () => Promise<Edition>> = {
  2026: async () => (await import('./2026/index.ts')).open(),
}

// Up to 2026 it is the first edition, and later the newest that isn't made for a later year.
export function editionOf(year: number, made: readonly number[]): number {
  const until = made.filter((one) => one <= year)
  return until.length > 0 ? Math.max(...until) : Math.min(...made)
}

export const openEdition = (year: number): Promise<Edition> => EDITIONS[editionOf(year, Object.keys(EDITIONS).map(Number))]()
