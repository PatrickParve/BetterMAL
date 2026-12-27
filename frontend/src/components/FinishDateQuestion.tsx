import { useId, useImperativeHandle, useRef, useState, type Ref } from 'react'
import { DateField } from './DateField.tsx'
import type { FinishAnswer } from '../utils/anime.ts'
import './FinishDateQuestion.css'

const ANSWERS: { value: FinishAnswer; label: string }[] = [
  { value: 'today', label: 'Today' },
  { value: 'date', label: 'Pick a date' },
  { value: 'unknown', label: "I don't know" },
]

export type FinishDateQuestionHandle = {
  /** Focuses the question as a whole: a focus ring on the first answer would read as chosen. */
  focus: () => void
  /** True once it is answered. Otherwise points the question out and moves the focus to it. */
  checkAnswered: () => boolean
}

type FinishDateQuestionProps = {
  ref: Ref<FinishDateQuestionHandle>
  answer: FinishAnswer | null
  /** The date that goes with the answer Pick a date, empty while it isn't filled in. */
  date: string
  onAnswer: (answer: FinishAnswer, date: string) => void
}

// "When did you finish it?" (list-editing, "Completing an anime I had not
// started asks when I finished it"): Today, a date or I don't know, with nothing
// chosen beforehand. The entry editor and the progress rows' box both ask it
// with this, and keep the answer themselves. The answers are native radio
// buttons, drawn as ordinary ones, so the arrow keys, Space and a screen reader
// work as in any radio group.
export function FinishDateQuestion({ ref, answer, date, onAnswer }: FinishDateQuestionProps) {
  const answered = answer !== null && (answer !== 'date' || date !== '')
  // Save was pressed without an answer, and nothing has been answered since.
  const [missed, setMissed] = useState(false)
  const pointedOut = missed && !answered
  const boxRef = useRef<HTMLDivElement>(null)
  const answersRef = useRef<HTMLDivElement>(null)
  const id = useId()

  // The date's first blank dropdown, or the first answer where none is chosen. The
  // whole question comes into view, not only what has the focus.
  function focusWhatIsMissing() {
    const box = boxRef.current!
    const dropdowns = [...box.querySelectorAll('select')]
    const missing = dropdowns.find((dropdown) => dropdown.value === '') ?? box.querySelector('input')
    missing?.focus({ preventScroll: true })
    box.scrollIntoView({ block: 'nearest' })
  }

  useImperativeHandle(ref, () => ({
    focus: () => answersRef.current?.focus(),
    checkAnswered: () => {
      setMissed(!answered)
      if (!answered) focusWhatIsMissing()
      return answered
    },
  }))

  function give(next: FinishAnswer, nextDate: string) {
    setMissed(false)
    onAnswer(next, nextDate)
  }

  return (
    <div ref={boxRef} className={`finish-question${pointedOut ? ' finish-question--missed' : ''}`}>
      <span id={`${id}-label`} className="finish-question__label">
        When did you finish it?
      </span>
      <div
        ref={answersRef}
        className="finish-question__answers"
        role="radiogroup"
        tabIndex={-1}
        aria-labelledby={`${id}-label`}
        aria-required="true"
        aria-invalid={pointedOut}
      >
        {ANSWERS.map(({ value, label }) => (
          <label key={value} className="finish-question__answer">
            <input
              type="radio"
              name={`${id}-answer`}
              checked={answer === value}
              onChange={() => give(value, '')}
            />
            {label}
          </label>
        ))}
      </div>
      {answer === 'date' && (
        <DateField
          value={date}
          onChange={(next) => give('date', next)}
          label="finish date"
          idPrefix={`${id}-date`}
          dropdownsOnly
        />
      )}
    </div>
  )
}
