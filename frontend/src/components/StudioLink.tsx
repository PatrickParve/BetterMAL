import { Fragment } from 'react'
import { Link } from 'react-router-dom'
import { studioPageHref } from '../utils/anime.ts'

// A studio's name as a link to its page in the app (studio-links "Studio names open
// the studio's page", add-studio-pages design.md D6). It opens in the same tab, so
// Back returns to the page it was followed from, restored as it was left; the
// studio's links to AniList and MyAnimeList are on its page. The text is the name
// exactly as MyAnimeList credits it. Colours are the surrounding text's own: the
// info box and the series stats already colour a `dd a` as text at rest and the
// accent on hover.
export function StudioLink({ name, className }: { name: string; className?: string }) {
  return (
    <Link to={studioPageHref(name)} className={className}>
      {name}
    </Link>
  )
}

// Several studios named together: each its own link, and the commas between them
// outside every link, so a click on a separator follows nothing.
export function StudioLinks({ names }: { names: string[] }) {
  return (
    <>
      {names.map((name, index) => (
        <Fragment key={name}>
          {index > 0 && ', '}
          <StudioLink name={name} />
        </Fragment>
      ))}
    </>
  )
}
