import { useEffect, useRef, useState, type CSSProperties } from 'react'
import './WrappedSky.css'

// The start screen's sky behind every way into a Wrapped (redesign-wrapped-scenes design.md D16): stars
// that fly past and clouds that come nearer. Its stylesheet alone moves it, and while it is out of sight it
// rests. `content-visibility` would see to that in Chrome, but in Safari all of it goes on behind it.
export function WrappedSky() {
  const sky = useRef<HTMLSpanElement>(null)
  const [rests, setRests] = useState(false)
  useEffect(() => {
    const watch = new IntersectionObserver((told) => setRests(!told[told.length - 1].isIntersecting))
    if (sky.current) watch.observe(sky.current)
    return () => watch.disconnect()
  }, [])
  return (
    <span ref={sky} className={`wrapped-sky${rests ? ' wrapped-sky--rests' : ''}`}>
      <span className="wrapped-sky__clouds" />
      <span className="wrapped-sky__clouds" />
      {[0, 1, 2, 3, 4].map((plane) => (
        <span key={plane} className="wrapped-sky__stars" style={{ '--plane': plane } as CSSProperties} />
      ))}
    </span>
  )
}
