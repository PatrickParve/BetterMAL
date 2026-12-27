import { Navigate, useParams } from 'react-router-dom'
import { useLeaveWrapped } from '../hooks/useLeaveWrapped.ts'
import { todayIso } from '../utils/appTime.ts'
import { guardWrappedYear, wrappedName } from '../utils/wrapped.ts'
import { openEdition } from '../wrapped/editions/index.ts'
import { WrappedStage } from '../wrapped/WrappedStage.tsx'

// A year's Wrapped, at /wrapped/:year, outside the navbar's layout (make-wrapped-a-full-screen-page
// design.md D1). The address is the only place the year comes from, and this guard is the only
// place that decides whether it may be shown (D2): an address that isn't a year the recap can
// address, or whose Wrapped isn't available yet, is replaced by that year's yearly recap before
// anything is read or drawn, so Back skips it. The recap's own guard corrects a year that is
// not one.
export function WrappedPage() {
  const { year: yearText } = useParams()
  const guard = guardWrappedYear(yearText, todayIso())
  if (guard.redirect !== null) return <Navigate replace to={guard.redirect} />
  // Keyed by year, so a different year's address is always a fresh visit with its own state.
  return <WrappedVisit key={guard.year} year={guard.year} />
}

// The stage, with the edition the year plays in (redesign-wrapped-scenes design.md D11).
function WrappedVisit({ year }: { year: number }) {
  const leave = useLeaveWrapped(year)
  return (
    <main aria-label={wrappedName(year)}>
      <WrappedStage year={year} edition={() => openEdition(year)} onLeave={leave} />
    </main>
  )
}
