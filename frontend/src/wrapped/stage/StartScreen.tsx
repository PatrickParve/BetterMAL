import { useSyncExternalStore } from 'react'
import { useDelayedFlag } from '../../hooks/useDelayedFlag.ts'
import type { StageEngine } from '../engine/stage.ts'

// What stands over the sky until the first scene begins (redesign-wrapped-engine design.md D9):
// whose Wrapped it is, that it is ready, and a ring to press. Started `early`, before it could
// begin, only the ring stays, and turns once the wait is long enough to say so. `passedOver` by a
// press that started the Wrapped on another page, it shows nothing before that.
export function StartScreen({
  engine,
  year,
  signature,
  early,
  passedOver,
  fetching,
  failed,
}: {
  engine: StageEngine
  year: number
  signature: string
  early: boolean
  passedOver: boolean
  fetching: boolean
  failed: boolean
}) {
  const begun = useSyncExternalStore(engine.listen, () => engine.show.cur >= 0)
  const waits = useDelayedFlag(early && !begun && !failed)
  return (
    <div
      className={`start${early ? ' early' : ''}${passedOver ? ' passed' : ''}${waits ? ' waits' : ''}${begun ? ' gone' : failed ? ' off' : ''}`}
      aria-hidden={begun || failed}
    >
      <div className="lbl" aria-hidden={early}>
        {signature}
      </div>
      <div className="dsp it" aria-hidden={early}>
        Your {year} is ready.
      </div>
      <div className="go">
        <div className="ring">
          <svg width="30" height="30" viewBox="0 0 30 30" aria-hidden="true">
            <path d="M11 7.5l12.5 7.5-12.5 7.5z" fill="#ff5530" />
          </svg>
        </div>
        <div className="lbl" aria-live="polite">
          {waits && fetching ? 'Getting your pictures' : ''}
        </div>
      </div>
    </div>
  )
}
