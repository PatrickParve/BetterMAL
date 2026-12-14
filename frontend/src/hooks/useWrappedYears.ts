import { useEffect, useSyncExternalStore } from 'react'
import { getWrappedYears } from '../api/client.ts'
import type { WrappedYearDto } from '../api/types.ts'

// Which years have a Wrapped, shared by every page that offers one (add-year-wrapped design.md
// D3): one read for the whole session, however many pages ask, kept at module level beside the
// store it feeds. A read that failed is made again by the next page that asks, and until one
// has answered the list is null, which the entries treat as "not known yet".
type YearsState = { status: 'idle' | 'loading' | 'ready' | 'failed'; years: WrappedYearDto[] | null }

let state: YearsState = { status: 'idle', years: null }
const listeners = new Set<() => void>()

function setState(next: YearsState) {
  state = next
  listeners.forEach((listener) => listener())
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

function getSnapshot(): YearsState {
  return state
}

function ensureRead() {
  if (state.status === 'loading' || state.status === 'ready') return
  setState({ status: 'loading', years: null })
  getWrappedYears()
    .then((years) => setState({ status: 'ready', years }))
    .catch(() => setState({ status: 'failed', years: null }))
}

// The years that have a Wrapped, or null until the read has answered (and after one that
// failed). `enabled` is whether this page needs the answer at all: Home, the profile and my
// list ask only inside the 20-31 December window, so nothing is read on any other day.
export function useWrappedYears(enabled: boolean): WrappedYearDto[] | null {
  const { years } = useSyncExternalStore(subscribe, getSnapshot)
  useEffect(() => {
    if (enabled) ensureRead()
  }, [enabled])
  return years
}
