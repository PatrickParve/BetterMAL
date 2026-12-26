import { Component, lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { getHealth } from '../api/client.ts'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { useReconnectRetry } from '../hooks/useReconnectRetry.ts'
import { pointedAtWithFinger } from './stage/finger.ts'
import { forgetStartingPress, startingPress, watchWaysOut } from './stage/fullScreen.ts'
import type { Edition } from './stage/stageData.ts'
import './WrappedStage.css'

const Stage = lazy(async () => ({ default: (await import('./stage/Stage.tsx')).Stage }))

interface Opened {
  year: number
  edition: () => Promise<Edition>
  onLeave: () => void
}

// The stage of a Wrapped and the year's edition, fetched when one is opened, so that no other page
// pays for them (redesign-wrapped-engine design.md D1). On a phone, which would fetch it all for
// nothing, a line instead.
export function WrappedStage(opened: Opened) {
  const [onPhone] = useState(pointedAtWithFinger)
  if (!onPhone) return <Playing {...opened} />
  return (
    <div className="wrapped-black wrapped-elsewhere">
      <p>Your Wrapped plays on a computer</p>
      <Link to="/">Home</Link>
    </div>
  )
}

// Until the stage is there, black. The ways out are open from the first moment (D4), and `onLeave`
// says where they lead.
function Playing({ year, edition, onLeave }: Opened) {
  const [laidOutBy] = useState(edition)
  const [startedAt] = useState(startingPress)
  const leaveRef = useRef(onLeave)
  leaveRef.current = onLeave
  useLayoutEffect(() => {
    forgetStartingPress()
    return watchWaysOut(() => leaveRef.current())
  }, [])
  return (
    <StageFiles>
      <Suspense fallback={<div className="wrapped-black" />}>
        <Stage year={year} edition={laidOutBy} startedAt={startedAt} />
      </Suspense>
    </StageFiles>
  )
}

// Their files can fail to come: the server is away, or BetterMAL was updated since this page was
// opened, and they go by other names now.
class StageFiles extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }

  static getDerivedStateFromError() {
    return { failed: true }
  }

  render() {
    return this.state.failed ? <StageFailed /> : this.props.children
  }
}

function StageFailed() {
  const rearm = useReconnectRetry(true, () => void loadAgain())
  // No read has asked yet whether the server is there. If it isn't, the notice says so, and this
  // comes back with it.
  useEffect(() => {
    getHealth().catch(() => {})
  }, [])
  return (
    <div className="wrapped-black">
      <div className="wrapped-notice">
        <LoadFailedNotice
          what="this Wrapped"
          onRetry={() => {
            rearm()
            void loadAgain()
          }}
        />
      </div>
    </div>
  )
}

// A browser remembers a file of the app that failed for as long as the page is open, so the page is
// loaded again. WebKit remembers it even then, if it was asked for ahead of its use, as Vite does,
// until it is fetched another way.
async function loadAgain() {
  try {
    await getHealth()
  } catch {
    return
  }
  const files = document.querySelectorAll<HTMLLinkElement>('link[rel="modulepreload"]')
  await Promise.allSettled([...files].map(({ href }) => fetch(href, { cache: 'reload' })))
  window.location.reload()
}
