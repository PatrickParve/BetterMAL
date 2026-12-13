// A genre's, studio's, demographic's, source's or era's link into my list: its values
// ticked in the matching filter and every status but Plan to watch selected, so my
// list holds exactly the anime its count covers. A demographic ticks the genre
// filter, which holds demographics as well as genres. Shared by the profile's Top
// genres and splits, and a studio page's Watched figure (add-studio-pages design.md
// D5), so the studio page opens my list exactly as the profile's studio rows did.
export function watchedLink(filter: 'genre' | 'studio' | 'source' | 'era', values: string[]): string {
  const params = new URLSearchParams({ focus: 'watched' })
  for (const value of values) params.append(filter, value)
  return `/my-list?${params.toString()}`
}
