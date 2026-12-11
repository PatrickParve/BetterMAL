// My arrangement of a game of Timeline's cards, kept in this browser until the check
// (add-timeline-game design.md D3). The server holds the game and the order it was
// dealt in; the order I've put the cards in since is written here after every drop,
// so leaving, reloading or closing the tab and coming back finds them where I left
// them. Another browser has none of it, and shows the order dealt. Check sends the
// order on screen, so nothing here is ever needed on the server.
//
// One entry, `{ runId, order }`. It is used only for the game it names, and only
// while it holds exactly that game's five ids; anything else counts as nothing
// stored. It is removed when the game is checked or ended, when a new game replaces
// it, and when a board finds an entry left by an earlier game, so nothing outlives
// its game. Run ids only grow, so an entry for a later game than the one on screen
// belongs to a game this screen hasn't caught up with yet (another tab started it),
// and is left for that game's board. Storage can throw (a private window, blocked
// site data), and then there is simply nothing stored: the board shows the order
// dealt.
export const ARRANGEMENT_KEY = 'bettermal.timeline.arrangement'

type StoredArrangement = { runId: number; order: number[] }

function readEntry(): StoredArrangement | null {
  try {
    const raw = window.localStorage.getItem(ARRANGEMENT_KEY)
    if (raw === null) return null
    const stored = JSON.parse(raw) as Partial<StoredArrangement> | null
    if (stored === null || typeof stored !== 'object') return null
    if (!Number.isInteger(stored.runId) || !Array.isArray(stored.order)) return null
    return { runId: stored.runId as number, order: stored.order as number[] }
  } catch {
    return null
  }
}

// The same five ids, each once, in any order.
function sameCards(order: readonly unknown[], ids: readonly number[]): boolean {
  return order.length === ids.length && new Set(order).size === order.length && order.every((id) => ids.includes(id as number))
}

function removeEntry(): void {
  try {
    window.localStorage.removeItem(ARRANGEMENT_KEY)
  } catch {
    // Nothing could have been stored either.
  }
}

// The order stored for this game, when there is one that holds exactly its five
// cards, or null for the order dealt. An entry an earlier game left behind is
// removed here.
export function readArrangement(runId: number, ids: readonly number[]): number[] | null {
  const entry = readEntry()
  if (entry === null) return null
  if (entry.runId < runId) {
    removeEntry()
    return null
  }
  return entry.runId === runId && sameCards(entry.order, ids) ? [...entry.order] : null
}

export function writeArrangement(runId: number, order: readonly number[]): void {
  try {
    window.localStorage.setItem(ARRANGEMENT_KEY, JSON.stringify({ runId, order }))
  } catch {
    // Nowhere to keep it: a reload shows the order dealt.
  }
}

// The game `runId` is over, or a game this new has replaced it: its arrangement, or
// an earlier game's, goes. One a later game wrote stays (see above).
export function clearArrangement(runId: number): void {
  const entry = readEntry()
  if (entry !== null && entry.runId > runId) return
  removeEntry()
}
