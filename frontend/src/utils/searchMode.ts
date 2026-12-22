// The search page's modes (improve-search-page design.md D4, navigation-and-search "The
// search page has its own search bar"). The mode lives in the URL beside the query, as
// `mode=op-ed` or `mode=studios`: no `mode`, or any other value, is Anime, so a link with no
// mode, a legacy link and a mistyped one all open the page as it always was. The values are
// the words the switch shows.
//
// Plain TypeScript with no imports, so a scratch Node script can run it with
// `--experimental-strip-types`.
export type SearchMode = 'anime' | 'op-ed' | 'studios'

export function parseSearchMode(value: string | null): SearchMode {
  return value === 'op-ed' || value === 'studios' ? value : 'anime'
}

/**
 * The address of a submitted search. Anime mode writes no `mode` (a navbar search is an
 * Anime search, and the address is the one that has always meant it); the others write
 * theirs. Nothing else is carried over: a new search starts from the default sort and
 * every type, as it does from the navbar.
 */
export function searchResultsUrl(query: string, mode: SearchMode): string {
  const base = `/search?q=${encodeURIComponent(query)}`
  return mode === 'anime' ? base : `${base}&mode=${mode}`
}

/**
 * A copy of the page's parameters set to a mode, every other parameter kept. `sort` and
 * `type` stay in the address in the other modes, unused, so switching back to Anime
 * restores them.
 */
export function withSearchMode(params: URLSearchParams, mode: SearchMode): URLSearchParams {
  const next = new URLSearchParams(params)
  if (mode === 'anime') next.delete('mode')
  else next.set('mode', mode)
  return next
}
