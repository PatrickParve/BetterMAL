import { useEffect, useRef, useState } from 'react'
import { useDebouncedValue } from './useDebouncedValue.ts'

// The anime type-ahead's local stage rate: these searches read memory, so they can be eager.
const DEBOUNCE_MS = 120

// A dropdown lists up to five rows (theme-search "Typing in OP/ED mode suggests songs",
// studio-search "Typing in Studios mode suggests studios").
const SUGGESTION_COUNT = 5

/** One search the app answers from what it has stored: up to `limit` rows for a query, best first. */
export type StoredSearch<T> = (query: string, limit: number, signal: AbortSignal) => Promise<T[]>

// The type-ahead behind the search page's bar in the modes the app answers from stored data,
// OP/ED and Studios (improve-search-page design.md D10, add-my-top-anime-studio-search-and-
// instant-games design.md D11). It keeps useAnimeSearch's contract, so the page bar drives
// them all the same way: a response fills the rows and only an interaction opens the
// dropdown. `open` is set true only by reopen() (typing, focusing) and false only by
// dismiss() (submit, Escape, a press outside), and no response ever touches it, so a late
// answer can't open a dropdown over the results page. Rows outlive a dismissal so refocusing
// is instant, but reopen() drops them unless they are for the text now in the field, so a
// dropdown never shows suggestions fetched for another query.
//
// There is one stage, not two: every suggestion comes from stored data, so there is no
// slower, fuller answer to merge in later and no later response replaces rows already shown
// for the text in the field. A request that a later keystroke or a dismissal supersedes is
// aborted rather than left to finish: a dismissed field issues no search and abandons the
// one it has out (navigation-and-search "Search submission keeps the query text").
//
// The page bar hands each of these the field's text only while its mode is the one chosen,
// and an empty string otherwise (SearchPageBar). It then holds nothing to show, so switching
// modes can't carry one mode's suggestions into another.
//
// `search` must be the same function on every render: a new one starts the search again.
export function useStoredSearch<T>(query: string, search: StoredSearch<T>) {
  const [results, setResults] = useState<T[]>([])
  const [open, setOpen] = useState(false)
  const trimmedQuery = query.trim()
  const debouncedQuery = useDebouncedValue(trimmedQuery, DEBOUNCE_MS)
  // The query the rows on screen were fetched for, or null when there are none: what
  // reopen() compares the field's text to.
  const displayedQueryRef = useRef<string | null>(null)

  useEffect(() => {
    if (!open) return
    // The debounce is still catching up with the field (the text changed a moment ago,
    // say from the address, and the field was focused before it settled): wait for it
    // rather than fetch for the text the field held before. Typing runs this too, so
    // the request for the previous text is abandoned as soon as the next key lands.
    if (debouncedQuery !== trimmedQuery) return
    if (debouncedQuery.length === 0) {
      setResults([])
      displayedQueryRef.current = null
      return
    }

    const controller = new AbortController()
    search(debouncedQuery, SUGGESTION_COUNT, controller.signal)
      .then((matches) => {
        setResults(matches)
        displayedQueryRef.current = debouncedQuery
      })
      .catch((err: unknown) => {
        if (err instanceof DOMException && err.name === 'AbortError') return
        setResults([])
        displayedQueryRef.current = debouncedQuery
      })

    return () => controller.abort()
  }, [open, debouncedQuery, trimmedQuery, search])

  function dismiss() {
    setOpen(false)
  }

  function reopen() {
    if (displayedQueryRef.current !== trimmedQuery) {
      setResults([])
      displayedQueryRef.current = null
    }
    setOpen(true)
  }

  return { results, open, dismiss, reopen }
}
