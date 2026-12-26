import { memo, useEffect, useState } from 'react'
import type { StageEngine } from '../engine/stage.ts'
import { STAYING } from '../sound/songPlan.ts'
import type { StageScene } from './stageData.ts'

// What a screen reader is told of a Wrapped (redesign-wrapped-engine design.md D14): a scene's place
// and its words, once it is at rest and stays. One that is passed quickly says nothing, and one that
// comes again is told again.
export const Spoken = memo(function Spoken({ engine, scenes }: { engine: StageEngine; scenes: readonly StageScene[] }) {
  const [told, setTold] = useState('')
  useEffect(() => {
    let timer = 0
    const stop = engine.listen((event, i) => {
      if (event !== 'atRest' && event !== 'leaving') return
      clearTimeout(timer)
      if (event === 'leaving') setTold('')
      else timer = window.setTimeout(() => setTold(`Scene ${i + 1} of ${scenes.length}. ${scenes[i].spoken}`), STAYING * 1000)
    })
    return () => {
      stop()
      clearTimeout(timer)
    }
  }, [engine, scenes])
  return (
    <p className="visually-hidden" aria-live="polite">
      {told}
    </p>
  )
})
