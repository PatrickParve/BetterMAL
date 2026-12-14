import type { WrappedSongDto } from '../../api/types.ts'
import { songName } from './music.ts'
import type { WrappedMusic } from './useWrappedMusic.ts'
import './WrappedMusicPlayer.css'

// The player's music strip (add-year-wrapped design.md D16): the song playing, its artists,
// and the anime and label it is from, a play and pause for the music, and a mute for the rest
// of the show. It sits in the player's bottom bar, outside the card, so a saved image never
// carries it. The song is a button when the slide has several, and pressing it plays the next.

export function WrappedMusicPlayer({
  music,
  animeTitleOf,
}: {
  music: WrappedMusic
  // The display title of the anime a song is from.
  animeTitleOf: (song: WrappedSongDto) => string
}) {
  const { song, position, cannotPlay, paused, muted } = music
  if (!song) return null

  const anime = animeTitleOf(song)
  const title = songName(song, anime)
  const sub = cannotPlay ? "Can't be played right now" : [song.artists.join(', '), anime, song.label].filter(Boolean).join(' · ')
  const body = (
    <>
      <span className="wrapped-music__text">
        <span className="wrapped-music__title">{title}</span>
        <span className="wrapped-music__sub">{sub}</span>
      </span>
      {position && <span className="wrapped-music__count">{`${position.index} of ${position.count}`}</span>}
    </>
  )

  return (
    <div className="wrapped-music" role="group" aria-label="Music">
      {position ? (
        <button
          type="button"
          className="wrapped-music__song wrapped-music__song--button"
          onClick={music.nextSong}
          aria-label={`Song ${position.index} of ${position.count}: ${title}, play the next song`}
        >
          {body}
        </button>
      ) : (
        <div className="wrapped-music__song">{body}</div>
      )}
      <button
        type="button"
        className="wrapped-music__button"
        onClick={music.togglePaused}
        disabled={muted || cannotPlay}
        aria-label={paused ? 'Play the music' : 'Pause the music'}
      >
        {paused ? <PlayIcon /> : <PauseIcon />}
      </button>
      <button
        type="button"
        className="wrapped-music__button"
        onClick={music.toggleMuted}
        aria-pressed={muted}
        aria-label={muted ? 'Unmute the music' : 'Mute the music'}
      >
        {muted ? <MutedIcon /> : <SpeakerIcon />}
      </button>
    </div>
  )
}

function PlayIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="currentColor" aria-hidden="true">
      <path d="M8 5.5v13a1 1 0 0 0 1.5.86l10.5-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5Z" />
    </svg>
  )
}

function PauseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="currentColor" aria-hidden="true">
      <rect x="6" y="5" width="4.5" height="14" rx="1.2" />
      <rect x="13.5" y="5" width="4.5" height="14" rx="1.2" />
    </svg>
  )
}

function SpeakerIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4Z" fill="currentColor" />
      <path d="M15.5 9a4 4 0 0 1 0 6" />
      <path d="M18 6.5a7.5 7.5 0 0 1 0 11" />
    </svg>
  )
}

function MutedIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4Z" fill="currentColor" />
      <path d="M16 9.5l5 5" />
      <path d="M21 9.5l-5 5" />
    </svg>
  )
}
