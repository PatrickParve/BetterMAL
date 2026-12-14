import { useCallback, useEffect, useRef, useState } from 'react'
import { getWrapped } from '../api/client.ts'
import type { WrappedDto } from '../api/types.ts'
import { useReconnectRetry } from './useReconnectRetry.ts'

export type WrappedRead = {
  wrapped: WrappedDto | null
  // True from the start of a read until it settles. `wrapped` is null while it is true.
  loading: boolean
  // The read failed and there is no Wrapped to show.
  failed: boolean
  // What Try again calls: reads it again with the loading presentation.
  retry: () => void
}

// A year's Wrapped, read once when the player opens (add-year-wrapped design.md D15). It is
// the player's own page-local read, so it is never held in a page's restorable state: a
// reopened player reads again. A failed read can be tried again, and reloads by itself once
// the server is reachable again (useReconnectRetry), once per failure as every read does.
export function useWrapped(year: number): WrappedRead {
  const [wrapped, setWrapped] = useState<WrappedDto | null>(null)
  const [failed, setFailed] = useState(false)
  // Which read is current, so a slow answer for a read that was since replaced (a retry), or
  // for a player that has closed, never lands.
  const generationRef = useRef(0)

  const run = useCallback(() => {
    const generation = ++generationRef.current
    getWrapped(year)
      .then((read) => {
        if (generationRef.current === generation) setWrapped(read)
      })
      .catch(() => {
        if (generationRef.current === generation) setFailed(true)
      })
  }, [year])

  useEffect(() => {
    run()
    return () => {
      generationRef.current += 1
    }
  }, [run])

  const failedNow = failed && wrapped === null
  const rearm = useReconnectRetry(failedNow, () => {
    setFailed(false)
    run()
  })

  const retry = useCallback(() => {
    rearm()
    setFailed(false)
    run()
  }, [rearm, run])

  return { wrapped, loading: wrapped === null && !failedNow, failed: failedNow, retry }
}
