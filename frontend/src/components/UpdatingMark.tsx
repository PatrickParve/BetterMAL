import type { ReactNode } from 'react'
import './UpdatingMark.css'

type UpdatingMarkProps = {
  active: boolean
  // What the dot means, as the name's tooltip and for screen readers.
  words: string
  // The name the dot stands beside.
  children: ReactNode
}

// The season and year pages' updating indicator: a small grey dot just after
// the name while what is on screen is being refreshed (design D6 of
// polish-profile-series-and-season-pages). Grey, because the app's accent dots
// mean "new". It takes no room, so nothing moves when it comes or goes.
export function UpdatingMark({ active, words, children }: UpdatingMarkProps) {
  return (
    <span className="updating-mark" title={active ? words : undefined}>
      {children}
      {active && (
        <>
          <span className="updating-mark__dot" aria-hidden="true" />
          <span className="visually-hidden"> {words}</span>
        </>
      )}
    </span>
  )
}
