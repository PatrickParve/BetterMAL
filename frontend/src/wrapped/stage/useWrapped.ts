import { useCallback, useEffect, useState } from 'react'
import { fetchWrappedPictures, getWrappedStory } from '../../api/client.ts'
import type { WrappedStoryDto } from '../../api/types.ts'
import { useScoreVisibility } from '../../context/ScoreVisibilityContext.tsx'
import { useReconnectRetry } from '../../hooks/useReconnectRetry.ts'
import type { SceneHosts } from '../engine/stage.ts'
import { wakeScenes } from '../pictures/ahead.ts'
import { Comparison } from '../pictures/sameArtwork.ts'
import type { Edition, StageData } from './stageData.ts'
import { loadTypefaces } from './typefaces.ts'

// Everything a Wrapped needs before its first scene (redesign-wrapped-engine design.md D9, D10, D11):
// the year's story, the TMDB pictures that were never fetched, the typefaces, which pictures show the
// same artwork, the scenes laid out and drawn, and the first one's pictures. All of it begins when the
// stage opens, whether or not the Wrapped was started. Once it was, each wait has its limit, and what
// comes later is done without: a story is always there, a picture may not be. Until then it waits for
// what the scenes are laid out with, but not for a first picture that hangs: one that comes late fades
// in anyway.

// Seconds. The pictures from TMDB have ten in all: the fetching, then the story read again. Four are
// for the typefaces, the comparing and the first scene's pictures together.
const FETCHING = 9
const READING_AGAIN = 1
const FIRST_SCENE = 4

// The scenes, with the two elements each is drawn into. Whoever has drawn them says so.
export interface LaidOut {
  data: StageData
  hosts: SceneHosts[]
  drawn: () => void
}

interface Preparing {
  scenes: LaidOut | null
  // The first scene can begin.
  ready: boolean
  // It is TMDB that is being waited for.
  fetching: boolean
  failed: boolean
}

const NOTHING: Preparing = { scenes: null, ready: false, fetching: false, failed: false }

// `asked` settles when the Wrapped is started.
export function useWrapped(year: number, layOut: Edition, asked: Promise<void>): Preparing & { retry: () => void } {
  const { hidden, alwaysShowCompletedScores } = useScoreVisibility()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState(NOTHING)

  useEffect(() => {
    const leaving = new AbortController()
    const { signal } = leaving
    const scores = { hidden, alwaysShowCompletedScores }
    const say = (what: Partial<Preparing>) => {
      if (!signal.aborted) setState((was) => ({ ...was, ...what }))
    }

    async function prepare() {
      void loadTypefaces('')
      let story: WrappedStoryDto
      try {
        story = await getWrappedStory(year, scores)
      } catch {
        say({ failed: true })
        return
      }
      if (signal.aborted) return
      if (story.picturesToFetch > 0) {
        say({ fetching: true })
        await limit(FETCHING, asked)(fetchWrappedPictures(year, scores, signal).catch(() => {}))
        if (signal.aborted) return
        const again = getWrappedStory(year, scores, true).catch(() => undefined)
        story = (await limit(READING_AGAIN, asked)(again)) ?? story
        say({ fetching: false })
      }
      const within = limit(FIRST_SCENE, asked)
      await within(loadTypefaces(JSON.stringify(story)))
      if (signal.aborted) return
      // Laid out anew with the answers the edition wanted, until it wants no more or the time is up.
      const comparison = new Comparison(story)
      let { data, compare } = layOut(story, comparison.same)
      for (let work = comparison.compare(compare); work; work = comparison.compare(compare)) {
        const inTime = await within(work.then(() => true))
        if (signal.aborted) return
        ;({ data, compare } = layOut(story, comparison.same))
        if (!inTime) break
      }
      const hosts = data.scenes.map(() => ({ world: document.createElement('div'), type: document.createElement('div') }))
      await new Promise<void>((drawn) => say({ scenes: { data, hosts, drawn } }))
      const first = wakeScenes(hosts.slice(0, 1))
      await within(limit(FIRST_SCENE, Promise.resolve())(first))
      say({ ready: true })
    }

    setState(NOTHING)
    prepare().catch((bug: unknown) => {
      // An edition that can't lay out its scenes, not a read that failed: it belongs in the console.
      reportError(bug)
      say({ failed: true })
    })
    return () => leaving.abort()
  }, [year, hidden, alwaysShowCompletedScores, layOut, asked, attempt])

  const again = useCallback(() => setAttempt((n) => n + 1), [])
  const rearm = useReconnectRetry(state.failed, again)
  const retry = useCallback(() => {
    rearm()
    again()
  }, [rearm, again])

  return { ...state, retry }
}

// Waits for things together, no longer than `seconds` after the Wrapped was started, or after now
// if it already was.
function limit(seconds: number, asked: Promise<void>): <T>(work: Promise<T>) => Promise<T | undefined> {
  const late = asked.then(() => new Promise<undefined>((done) => setTimeout(() => done(undefined), seconds * 1000)))
  return (work) => Promise.race([work, late])
}
