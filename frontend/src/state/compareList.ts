import type { ListFileEntry, ListFileKind, ListFileLabel } from '../utils/compareFile.ts'

// The list the compare page sets beside mine, whether it was read from a list file or,
// by user name, from MyAnimeList (compare-with-a-mal-user design.md D9). It is held in
// memory for as long as the tab is open (add-list-comparison design.md D2). It outlives
// the page, so leaving for an anime and coming back, or opening the page afresh from My
// list or Settings, shows the same comparison. A reload drops it, and so do Clear and
// the next list. It is never written to localStorage, sessionStorage or IndexedDB: it is
// someone else's list.
//
// `token` goes up by one for every list held, so a read keyed on it (the lookup of the
// list's anime) belongs to exactly one list.

export type ComparedList = {
  kind: ListFileKind | 'malUser'
  label: ListFileLabel
  // A MyAnimeList user's entries come in the shape a file's have.
  entries: ListFileEntry[]
}

export type HeldList = {
  token: number
  list: ComparedList
}

let held: HeldList | null = null
let lastToken = 0
const listeners = new Set<() => void>()

function notify() {
  for (const listener of listeners) listener()
}

export function getHeldList(): HeldList | null {
  return held
}

export function holdList(list: ComparedList): void {
  held = { token: ++lastToken, list }
  notify()
}

export function clearHeldList(): void {
  if (held === null) return
  held = null
  notify()
}

// For useSyncExternalStore.
export function subscribeHeldList(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}
