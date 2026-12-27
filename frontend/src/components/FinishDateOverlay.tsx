import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Modal } from './Modal.tsx'
import { FinishDateQuestion, type FinishDateQuestionHandle } from './FinishDateQuestion.tsx'
import type { FinishAnswer } from '../utils/anime.ts'
import './FinishDateOverlay.css'

type FinishDateOverlayProps = {
  animeTitle: string
  onAnswer: (answer: FinishAnswer, date: string) => void
  // Cancel, Escape or a press outside: nothing is saved.
  onClose: () => void
}

// The box a progress row opens when a count typed to the end has to ask when I
// finished the anime (CompletionPromptContext). It stays up, inert, while the
// answer is being saved, so the page doesn't light up for a moment before the
// score prompt follows.
export function FinishDateOverlay({ animeTitle, onAnswer, onClose }: FinishDateOverlayProps) {
  const [answer, setAnswer] = useState<FinishAnswer | null>(null)
  const [date, setDate] = useState('')
  const [saving, setSaving] = useState(false)
  const questionRef = useRef<FinishDateQuestionHandle>(null)

  // The count field that had the focus is gone, so the keyboard goes on here.
  useEffect(() => questionRef.current?.focus(), [])

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!questionRef.current?.checkAnswered() || answer === null) return
    setSaving(true)
    onAnswer(answer, date)
  }

  return (
    <Modal onClose={onClose} labelledBy="finish-date-title" className="modal--finish-date">
      <form className="finish-date" onSubmit={handleSubmit}>
        <h2 id="finish-date-title" className="finish-date__title">
          {animeTitle}
        </h2>
        <fieldset className="finish-date__fieldset" disabled={saving}>
          <FinishDateQuestion
            ref={questionRef}
            answer={answer}
            date={date}
            onAnswer={(next, nextDate) => {
              setAnswer(next)
              setDate(nextDate)
            }}
          />
        </fieldset>
        <div className="finish-date__buttons">
          <button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </button>
          <button type="submit" className="finish-date__save" disabled={saving}>
            {saving ? 'Saving…' : 'Save'}
          </button>
        </div>
      </form>
    </Modal>
  )
}
