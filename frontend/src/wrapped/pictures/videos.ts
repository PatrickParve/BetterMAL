import type { SceneEvent, SceneHosts } from '../engine/stage.ts'
import { arrived, lost } from './ahead.ts'

// The videos in landscapes' places (redesign-wrapped-engine design.md D9). `ahead.ts` fetches one
// with its scene's pictures, and it covers the landscape once its first picture is there. It plays,
// silent and over and over, from when its scene switches on until that has left the screen. With
// reduced motion it stands on its first picture. One the browser won't play gives way to the
// landscape.
export interface Videos {
  follow: (event: SceneEvent, scene: number) => void
  close: () => void
}

export function videosOf(hosts: readonly SceneHosts[]): Videos {
  const still = window.matchMedia('(prefers-reduced-motion: reduce)')
  // Those whose scene is on the screen.
  const seen = new Set<HTMLVideoElement>()

  const fromStart = (video: HTMLVideoElement) => {
    if (video.currentTime > 0) video.currentTime = 0
    if (still.matches) {
      video.pause()
      return
    }
    video.play().then(
      () => arrived(video),
      // One that is told to stop before it has begun is refused as well, by another name.
      (refused: DOMException) => {
        if (refused.name === 'NotAllowedError') void lost(video)
      },
    )
  }
  const onChange = () => seen.forEach(fromStart)
  still.addEventListener('change', onChange)

  return {
    follow(event, scene) {
      if (event !== 'playing' && event !== 'gone') return
      for (const video of hosts[scene].world.querySelectorAll('video')) {
        if (event === 'playing') {
          seen.add(video)
          fromStart(video)
        } else {
          seen.delete(video)
          video.pause()
        }
      }
    },
    close() {
      still.removeEventListener('change', onChange)
      seen.forEach((video) => video.pause())
    },
  }
}
