import { useEffect, useRef, useState } from 'react'
import { Modal } from './Modal.tsx'
import './FinishDateOverlay.css'

type RewatchFinishedOverlayProps = {
  animeTitle: string
  onAnswer: (finished: boolean) => void
  // Cancel, Escape or a press outside: nothing is saved.
  onClose: () => void
}

// The box a progress row opens when it took a rewatch to its last episode in a rush
// (CompletionPromptContext), in the frame of FinishDateOverlay. Like that one it stays
// up, inert, while the answer is being saved.
export function RewatchFinishedOverlay({ animeTitle, onAnswer, onClose }: RewatchFinishedOverlayProps) {
  const [saving, setSaving] = useState(false)
  const questionRef = useRef<HTMLParagraphElement>(null)

  // The keyboard goes on from the question: with the focus on an answer, one more press
  // of Enter for the "+" would give it.
  useEffect(() => questionRef.current?.focus(), [])

  function answer(finished: boolean) {
    setSaving(true)
    onAnswer(finished)
  }

  return (
    <Modal onClose={onClose} labelledBy="rewatch-finished-title rewatch-finished-question" className="modal--finish-date">
      <div className="finish-date">
        <h2 id="rewatch-finished-title" className="finish-date__title">
          {animeTitle}
        </h2>
        <p ref={questionRef} id="rewatch-finished-question" className="finish-date__question" tabIndex={-1}>
          Did you finish this rewatch?
        </p>
        <div className="finish-date__buttons">
          <button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </button>
          <button type="button" onClick={() => answer(false)} disabled={saving}>
            No
          </button>
          <button type="button" onClick={() => answer(true)} disabled={saving}>
            Yes
          </button>
        </div>
      </div>
    </Modal>
  )
}
