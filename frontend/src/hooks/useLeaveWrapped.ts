import { useCallback, useRef } from 'react'
import { useNavigate } from 'react-router-dom'
import { wrappedRecapPath } from '../utils/wrapped.ts'

// The way out of a year's Wrapped (make-wrapped-a-full-screen-page design D3), for its page. When this
// tab's history holds an earlier page of the app, a true Back, which restores that page as it was
// left. React Router counts its own entries in `history.state.idx`, which is 0 on a page opened by its
// address, in a new tab or by a reload of the first one. Then the way out is the year's recap, taking
// this address's place, so Back doesn't return here. It runs once per visit: `navigate(-1)` is
// asynchronous, so a second call before it lands would otherwise go back two pages. Returns whether
// this one left.
export function useLeaveWrapped(year: number): () => boolean {
  const navigate = useNavigate()
  const navigateRef = useRef(navigate)
  navigateRef.current = navigate

  const leftRef = useRef(false)
  return useCallback(() => {
    if (leftRef.current) return false
    leftRef.current = true
    const position = (window.history.state as { idx?: number } | null)?.idx ?? 0
    if (position > 0) navigateRef.current(-1)
    else navigateRef.current(wrappedRecapPath(year), { replace: true })
    return true
  }, [year])
}
