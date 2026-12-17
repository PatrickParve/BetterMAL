import { useEffect, useSyncExternalStore } from 'react'
import { getWrappedYears } from '../api/client.ts'
import type { WrappedYearDto } from '../api/types.ts'

// Which years have a Wrapped, shared by every page that offers one (add-year-wrapped design.md
// D3): one read for the whole session however many pages ask, kept at module level beside the
// store it feeds, and read again by the first page that asks on another local day
// (make-wrapped-a-full-screen-page design.md D2). The server leaves out a year whose Wrapped
// isn't available yet, so a tab left open past midnight on 19 December would otherwise never
// learn that 2026 has arrived. The old list stays on screen until the new one answers, so a
// control that was drawn doesn't blink out. A read that failed is made again by the next page
// that asks. Until one has answered the list is null, which the entries treat as "not known
// yet".
type YearsState = {
  status: 'idle' | 'loading' | 'ready' | 'failed'
  years: WrappedYearDto[] | null
  // The local day the list in `years` was read on, so a page asking on another day reads again.
  readOn: string | null
}

let state: YearsState = { status: 'idle', years: null, readOn: null }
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

// The device's own calendar day, as the Wrapped's window rule reads it.
function localDay(now: Date): string {
  return `${now.getFullYear()}-${now.getMonth() + 1}-${now.getDate()}`
}

function ensureRead() {
  if (state.status === 'loading') return
  const day = localDay(new Date())
  if (state.status === 'ready' && state.readOn === day) return
  // A list read on an earlier day, or one that is not known yet: keep what there is meanwhile.
  const { years, readOn } = state
  setState({ status: 'loading', years, readOn })
  getWrappedYears()
    .then((read) => setState({ status: 'ready', years: read, readOn: day }))
    .catch(() => setState({ status: 'failed', years, readOn }))
}

// The years that have a Wrapped, or null until the read has answered. `enabled` is whether this
// page needs the answer at all: Home, the profile and my list ask only inside the 20-31
// December window, so nothing is read on any other day.
export function useWrappedYears(enabled: boolean): WrappedYearDto[] | null {
  const { years } = useSyncExternalStore(subscribe, getSnapshot)
  useEffect(() => {
    if (enabled) ensureRead()
  }, [enabled])
  return years
}
