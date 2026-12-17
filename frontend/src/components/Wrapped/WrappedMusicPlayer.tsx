import type { WrappedSongDto } from '../../api/types.ts'
import { songName } from './music.ts'
import type { WrappedMusic } from './useWrappedMusic.ts'
import './WrappedMusicPlayer.css'

// The player's music (add-year-wrapped design.md D16; make-wrapped-a-full-screen-page design.md
// D9): a mute button for the rest of the show and, beside it, a music icon whose details (the
// song, its artists, and the anime and label it is from) open to its right while the pointer or
// keyboard focus is on it, at most `--wrapped-music-details-max` wide, whatever the song, with a
// long title or artist list ending in an ellipsis. It sits in the window's top-left corner, outside
// the scene. Mute comes first so that it never moves, whether the details are open or the icon is
// gone (muting hides the icon). The icon and its details are one element: a button
// when the slide has several songs, which plays the next one wherever it is pressed, and a
// focusable group with the same name when it has one.

export function WrappedMusicPlayer({
  music,
  animeTitleOf,
}: {
  music: WrappedMusic
  // The display title of the anime a song is from.
  animeTitleOf: (song: WrappedSongDto) => string
}) {
  const { song, several, cannotPlay, muted } = music

  const anime = song ? animeTitleOf(song) : ''
  const title = song ? songName(song, anime) : ''
  const sub = cannotPlay ? "Can't be played right now" : song ? [song.artists.join(', '), anime, song.label].filter(Boolean).join(' · ') : ''
  const body = (
    <>
      <span className="wrapped-music__note">
        <NoteIcon />
      </span>
      <span className="wrapped-music__details">
        <span className="wrapped-music__inner">
          <span className="wrapped-music__text">
            <span className="wrapped-music__title">{title}</span>
            <span className="wrapped-music__sub">{sub}</span>
          </span>
        </span>
      </span>
    </>
  )
  const problem = cannotPlay ? ", can't be played right now" : ''

  return (
    <div className="wrapped-music" role="group" aria-label="Music">
      <button
        type="button"
        className="wrapped-music__mute"
        onClick={music.toggleMuted}
        aria-pressed={muted}
        aria-label={muted ? 'Unmute the music' : 'Mute the music'}
      >
        {muted ? <MutedIcon /> : <SpeakerIcon />}
      </button>
      {!muted &&
        song &&
        (several ? (
          <button
            type="button"
            className="wrapped-music__song wrapped-music__song--button"
            onClick={music.nextSong}
            aria-label={`Song: ${title}${problem}, play the next song`}
          >
            {body}
          </button>
        ) : (
          <div className="wrapped-music__song" role="group" tabIndex={0} aria-label={`Song: ${title}${problem}`}>
            {body}
          </div>
        ))}
    </div>
  )
}

function NoteIcon() {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor" aria-hidden="true">
      <path d="M9 4.6a1 1 0 0 1 1.2-1l8 1.6a1 1 0 0 1 .8 1V15a3.2 3.2 0 1 1-2-3V7.2L11 6v9.8A3.2 3.2 0 1 1 9 12.9V4.6Z" />
    </svg>
  )
}

function SpeakerIcon() {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4Z" fill="currentColor" />
      <path d="M15.5 9a4 4 0 0 1 0 6" />
      <path d="M18 6.5a7.5 7.5 0 0 1 0 11" />
    </svg>
  )
}

function MutedIcon() {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4Z" fill="currentColor" />
      <path d="M16 9.5l5 5" />
      <path d="M21 9.5l-5 5" />
    </svg>
  )
}
