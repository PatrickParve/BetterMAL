import { useRef } from 'react'
import { Link } from 'react-router-dom'
import type { StudioSearchResultDto } from '../api/types.ts'
import { useCompleteLastRow } from '../hooks/useCompleteLastRow.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { useScrollReveal } from '../hooks/useScrollReveal.ts'
import { studioPageHref } from '../utils/anime.ts'
import { PosterPicture } from './PosterPicture.tsx'
import { StudioSeal } from './StudioSeal.tsx'
import './StudioResults.css'

// How many more cards each pass of the sentinel reveals, as the anime results do.
const CHUNK_SIZE = 48

// The search page's Studios results (studio-search "Studio results are cards that open the
// studio's page", add-my-top-anime-studio-search-and-instant-games design.md D10): the
// matching studios as cards, in the server's order. Each is one link to the studio's page,
// holding its seal, its whole name, how many stored anime it has and up to three posters of
// its best-known ones. The posters only show what the studio is known for, so a screen reader
// passes over them. The caller has already decided there are studios to list: "no studios
// found" and a failed read are the page's own notes.
//
// Cards are revealed as a sentinel below them scrolls into view, a step topped up so its last
// row is never short while there is more to come. The count revealed is restorable view
// state, so Back returns to the same depth.
export function StudioResults({ studios }: { studios: StudioSearchResultDto[] }) {
  const [visibleCount, setVisibleCount] = useRestorableState('studioVisibleCount', CHUNK_SIZE)
  const sentinelRef = useRef<HTMLDivElement>(null)

  useScrollReveal(sentinelRef, studios.length, CHUNK_SIZE, setVisibleCount)
  const gridRef = useCompleteLastRow(studios, visibleCount, setVisibleCount)

  return (
    <>
      <ul ref={gridRef} className="studio-results">
        {studios.slice(0, visibleCount).map((studio) => (
          <li key={studio.name}>
            <Link to={studioPageHref(studio.name)} className="studio-card">
              <StudioSeal name={studio.name} small className="studio-card__mark" />
              <span className="studio-card__text">
                <span className="studio-card__name">{studio.name}</span>
                <span className="studio-card__count">{studio.animeCount} anime</span>
              </span>
              {studio.pictureUrls.length > 0 && (
                <span className="studio-card__posters" aria-hidden="true">
                  {studio.pictureUrls.map((url, index) => (
                    <PosterPicture key={index} src={url} className="studio-card__poster" tier="tile" loading="lazy" />
                  ))}
                </span>
              )}
            </Link>
          </li>
        ))}
      </ul>
      <div ref={sentinelRef} className="studio-results__sentinel" />
    </>
  )
}
