import { useCallback, useRef } from 'react'
import { Navigate, useNavigate, useParams } from 'react-router-dom'
import { WrappedPlayer } from '../components/Wrapped/WrappedPlayer.tsx'
import { guardWrappedYear, wrappedRecapPath } from '../utils/wrapped.ts'

// A year's Wrapped, at /wrapped/:year, outside the navbar's layout (make-wrapped-a-full-screen-page
// design.md D1). The address is the only place the year comes from, and this guard is the only
// place that decides whether it may be shown (D2): an address that isn't a year the recap can
// address, or whose Wrapped isn't available yet, is replaced by that year's yearly recap before
// anything is read or drawn, so Back skips it. The recap's own guard corrects a year that is
// not one.
// How long after leaving a Wrapped a mouse click is swallowed. The ✕ sits where the navbar's Settings
// link does on every page, so a double click on it leaves with the first click and would open Settings
// with the second, which lands on whatever the Wrapped covered. A click's `detail` is 0 when it comes
// from the keyboard, and those are left alone.
const CLICK_SHIELD_MS = 400

function shieldClicks() {
  const swallow = (event: MouseEvent) => {
    if (event.detail === 0) return
    event.preventDefault()
    event.stopPropagation()
  }
  window.addEventListener('click', swallow, true)
  setTimeout(() => window.removeEventListener('click', swallow, true), CLICK_SHIELD_MS)
}

export function WrappedPage() {
  const { year: yearText } = useParams()
  const guard = guardWrappedYear(yearText, new Date())
  if (guard.redirect !== null) return <Navigate replace to={guard.redirect} />
  // Keyed by year, so a different year's address is always a fresh visit with its own state.
  return <WrappedVisit key={guard.year} year={guard.year} />
}

function WrappedVisit({ year }: { year: number }) {
  const navigate = useNavigate()
  const navigateRef = useRef(navigate)
  navigateRef.current = navigate

  // Escape and ✕ (design D3). When this tab's history holds an earlier page of the app, a true
  // Back, which restores that page as it was left. React Router counts its own entries in
  // `history.state.idx`, which is 0 on a page opened by its address, in a new tab or by a reload
  // of the first one. Then the way out is the year's recap, taking this address's place, so Back
  // doesn't return here. It runs once per visit: `navigate(-1)` is asynchronous, so a second
  // press before it lands would otherwise go back two pages.
  const leftRef = useRef(false)
  const leaveWrapped = useCallback(() => {
    if (leftRef.current) return
    leftRef.current = true
    shieldClicks()
    const position = (window.history.state as { idx?: number } | null)?.idx ?? 0
    if (position > 0) navigateRef.current(-1)
    else navigateRef.current(wrappedRecapPath(year), { replace: true })
  }, [year])

  return (
    <main aria-labelledby="wrapped-player-title">
      <WrappedPlayer year={year} onClose={leaveWrapped} />
    </main>
  )
}
