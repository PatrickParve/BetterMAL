import { Link, type LinkProps } from 'react-router-dom'
import { wrappedPath } from '../../utils/wrapped.ts'
import { useLettering } from './useLettering.ts'
import { WrappedSky } from './WrappedSky.tsx'
import './WrappedLink.css'

// The one look of every way into a Wrapped (redesign-wrapped-scenes design.md D15): its start screen,
// small, with words on its sky and the ring after them. `WrappedBar` and `WrappedButton` give it their
// words, their size and their place.
export function WrappedLink({ year, typefaces, className, children, ...link }: { year: number; typefaces: string[] } & Omit<LinkProps, 'to'>) {
  const lettering = useLettering(typefaces)
  return (
    <Link
      {...link}
      to={wrappedPath(year)}
      className={`wrapped-link${lettering ? ' wrapped-link--written' : ''}${lettering === 'plain' ? ' wrapped-link--plain' : ''} ${className}`}
    >
      <WrappedSky />
      {children}
      <span className="wrapped-link__ring" aria-hidden="true">
        <svg viewBox="0 0 30 30">
          <path d="M11 7.5l12.5 7.5-12.5 7.5z" fill="currentColor" />
        </svg>
      </span>
    </Link>
  )
}
