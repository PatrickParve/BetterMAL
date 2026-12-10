import type { ParsedListFile } from '../utils/compareFile.ts'

// The list file the compare page has read, held in memory for as long as the tab
// is open (add-list-comparison design.md D2). It outlives the page, so leaving
// for an anime and coming back, or opening the page afresh from My list or
// Settings, shows the same comparison. A reload drops it, and so do Clear and a
// newly read file. It is never written to localStorage, sessionStorage or
// IndexedDB: the file is someone else's list.
//
// `token` goes up by one for every file held, so a read keyed on it (the lookup of
// the file's anime) belongs to exactly one file.

export type HeldListFile = {
  token: number
  file: ParsedListFile
}

let held: HeldListFile | null = null
let lastToken = 0
const listeners = new Set<() => void>()

function notify() {
  for (const listener of listeners) listener()
}

export function getHeldListFile(): HeldListFile | null {
  return held
}

export function holdListFile(file: ParsedListFile): void {
  held = { token: ++lastToken, file }
  notify()
}

export function clearHeldListFile(): void {
  if (held === null) return
  held = null
  notify()
}

// For useSyncExternalStore.
export function subscribeHeldListFile(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}
