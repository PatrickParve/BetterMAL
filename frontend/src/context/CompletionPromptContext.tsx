import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react'
import type { IncrementTarget, UserAnimeEntryDto, UserAnimeEntryEditRequest } from '../api/types.ts'
import { ApiError, getEntryResume, RewatchFinishedQuestion, updateEntry } from '../api/client.ts'
import { CompletionScoreOverlay } from '../components/CompletionScoreOverlay.tsx'
import { FinishDateOverlay } from '../components/FinishDateOverlay.tsx'
import { RewatchFinishedOverlay } from '../components/RewatchFinishedOverlay.tsx'
import { asksWhenFinished, onlyLogKnowsRewatch, withFinishAnswer, type FinishAnswer } from '../utils/anime.ts'
import { useActionFailure } from './ActionFailureContext.tsx'

type PromptState = {
  animeId: number
  animeTitle: string
  pictureUrl: string | null
  currentScore: number | null
  // anime-ranking: carried through so the prompt can decide whether
  // save-and-rank is offered for the chosen score (add-anime-ranking
  // tasks.md 6.5) — the entry's status is always Completed by the time this
  // prompt opens, so only the media type needs to travel with it.
  mediaType: string | null
  onClosed: (saved: UserAnimeEntryDto | null) => void
}

// The box that is open before a save: "When did you finish it?" or "Did you finish
// this rewatch?".
type QuestionState = { target: IncrementTarget; onClose: () => void } & (
  | { asks: 'finishDate'; onAnswer: (answer: FinishAnswer, date: string) => void }
  | { asks: 'rewatchFinished'; onAnswer: (finished: boolean) => void }
)

type CompletionPromptContextValue = {
  increment: (target: IncrementTarget) => Promise<void>
  setEpisodesWatched: (target: IncrementTarget, value: number) => Promise<void>
}

const CompletionPromptContext = createContext<CompletionPromptContextValue | null>(null)

// Mounts a single overlay instance at the app root, mirroring
// EntryEditorContext. Both the "+" button and the inline episode-count edit
// route through here — via useEpisodeIncrement() or useSetEpisodesWatched()
// — instead of calling updateEntry directly, so the completion prompt can't
// be forgotten at a new call site. A typed count also asks "When did you finish
// it?" here first, where it has to (add-time-zone-setting-and-fix-dates design
// D10), and both ask "Did you finish this rewatch?" where the server asks it
// (fix-log-records-rewatches-and-undo design D10).
export function CompletionPromptProvider({ children }: { children: ReactNode }) {
  const [prompt, setPrompt] = useState<PromptState | null>(null)
  const [question, setQuestion] = useState<QuestionState | null>(null)
  const reportActionFailure = useActionFailure()

  // Leave the count as-is; the notice is what accounts for it
  // (action-failure-notices: "The system SHALL NOT silently roll an action back
  // and say nothing").
  const reportFailure = useCallback(
    (target: IncrementTarget, err: unknown) =>
      reportActionFailure({
        title: `Couldn't update ${target.animeTitle}`,
        reason: err instanceof ApiError ? err.reason : null,
      }),
    [reportActionFailure],
  )

  // Not another row's, opened since this one was closed while it was saving.
  const closeQuestion = useCallback(
    (target: IncrementTarget) => setQuestion((shown) => (shown?.target === target ? null : shown)),
    [],
  )

  // Null when I close the box instead.
  const askIfFinished = useCallback(
    (target: IncrementTarget) =>
      new Promise<boolean | null>((resolve) =>
        setQuestion({
          asks: 'rewatchFinished',
          target,
          onAnswer: resolve,
          onClose: () => {
            closeQuestion(target)
            resolve(null)
          },
        }),
      ),
    [closeQuestion],
  )

  // Closes over reportFailure alongside setPrompt; both are stable for the
  // life of the app (reportFailure via ActionFailureProvider's own stable
  // useCallback chain), so this identity still never changes.
  const save = useCallback(async (target: IncrementTarget, edit: UserAnimeEntryEditRequest) => {
    const request = { ...target.extraEdit, ...edit }
    let saved: UserAnimeEntryDto
    let finished: boolean | null = null
    try {
      saved = await updateEntry(target.animeId, request)
    } catch (err) {
      if (!(err instanceof RewatchFinishedQuestion)) {
        reportFailure(target, err)
        return
      }

      // Nothing is saved yet, and nothing will be when I close the box.
      finished = await askIfFinished(target)
      if (finished === null) return
      try {
        saved = await updateEntry(target.animeId, { ...request, rewatchFinished: finished, askedAt: err.askedAt })
      } catch (failure) {
        reportFailure(target, failure)
        return
      } finally {
        closeQuestion(target)
      }
    }
    target.onSaved(saved)
    // Backed out of a rewatch: that completes nothing, so there is nothing to score.
    if (finished === false) return

    // list-editing: "Completion prompt fires only on entering Completed" — a
    // scored rewatch already carries a score from its first viewing, so it's
    // the only rewatch left out here (an unscored rewatch prompts exactly
    // like a first completion). Every completion reachable from this
    // progress-row path now concerns an anime that has aired in full (the
    // backend refuses any other completion), so `completedAt` no longer
    // distinguishes a real finish from anything else — dropped.
    // "Triggering view refreshes after the completion prompt closes" — only a
    // saved score refreshes the triggering view, so a completion that never
    // opens the prompt, or whose prompt closes without saving, reports itself
    // through onPhantomCompleted instead of onCompleted.
    const becameCompleted = target.previousStatus !== 'Completed' && saved.status === 'Completed'
    if (!becameCompleted) return

    // One I had set aside counts too. Only the server can tell it, and the rewatch
    // count it raised says so.
    const isRewatch =
      target.previousStatus === 'Rewatching' || (target.rewatchCount !== null && saved.rewatchCount > target.rewatchCount)
    if (isRewatch && target.currentScore != null) {
      target.onPhantomCompleted?.({ kind: 'RewatchCompletion', rewatchCountAfter: saved.rewatchCount })
      return
    }

    setPrompt({
      animeId: target.animeId,
      animeTitle: target.animeTitle,
      pictureUrl: target.pictureUrl,
      currentScore: target.currentScore,
      mediaType: target.mediaType,
      onClosed: (savedResult) => {
        if (savedResult !== null) {
          target.onCompleted?.(savedResult)
        } else {
          target.onPhantomCompleted?.(
            isRewatch ? { kind: 'RewatchCompletion', rewatchCountAfter: saved.rewatchCount } : { kind: 'FirstCompletion' },
          )
        }
      },
    })
  }, [reportFailure, closeQuestion, askIfFinished])

  // Never asks when I finished it, though "+" also takes a film from 0 to its
  // total: watching the last episode now is what it says.
  const increment = useCallback(
    (target: IncrementTarget) => save(target, { episodesWatched: target.episodesWatched + 1 }),
    [save],
  )

  // The row stays locked until this settles, so closing the question settles it
  // too, with nothing saved. A rewatch I set aside isn't asked about, and where
  // only the log knows it as one, the server says so first.
  const setEpisodesWatched = useCallback(async (target: IncrementTarget, value: number) => {
    const edit = { episodesWatched: value }
    const entry = { status: target.previousStatus, episodesWatched: target.episodesWatched, completedAt: target.completedAt }
    const edited = { status: target.previousStatus, episodesWatched: value }
    let asks = asksWhenFinished(target, entry, edited)
    if (asks && onlyLogKnowsRewatch(target, entry)) {
      try {
        asks = asksWhenFinished(target, entry, edited, (await getEntryResume(target.animeId)).status)
      } catch (err) {
        reportFailure(target, err)
        return
      }
    }
    if (!asks) return save(target, edit)

    const answered = await new Promise<UserAnimeEntryEditRequest | null>((resolve) =>
      setQuestion({
        asks: 'finishDate',
        target,
        onAnswer: (answer, date) => resolve(withFinishAnswer(edit, answer, date)),
        onClose: () => {
          setQuestion(null)
          resolve(null)
        },
      }),
    )
    if (answered === null) return
    await save(target, answered)
    closeQuestion(target)
  }, [save, reportFailure, closeQuestion])

  function handleClose(saved: UserAnimeEntryDto | null) {
    const onClosed = prompt?.onClosed
    setPrompt(null)
    onClosed?.(saved)
  }

  const value = useMemo(() => ({ increment, setEpisodesWatched }), [increment, setEpisodesWatched])

  return (
    <CompletionPromptContext.Provider value={value}>
      {children}
      {question?.asks === 'finishDate' && (
        <FinishDateOverlay animeTitle={question.target.animeTitle} onAnswer={question.onAnswer} onClose={question.onClose} />
      )}
      {question?.asks === 'rewatchFinished' && (
        <RewatchFinishedOverlay animeTitle={question.target.animeTitle} onAnswer={question.onAnswer} onClose={question.onClose} />
      )}
      {prompt && (
        <CompletionScoreOverlay
          key={prompt.animeId}
          animeId={prompt.animeId}
          animeTitle={prompt.animeTitle}
          pictureUrl={prompt.pictureUrl}
          currentScore={prompt.currentScore}
          mediaType={prompt.mediaType}
          onClose={handleClose}
        />
      )}
    </CompletionPromptContext.Provider>
  )
}

export function useEpisodeIncrement(): (target: IncrementTarget) => Promise<void> {
  const ctx = useContext(CompletionPromptContext)
  if (!ctx) throw new Error('useEpisodeIncrement must be used within a CompletionPromptProvider')
  return ctx.increment
}

export function useSetEpisodesWatched(): (target: IncrementTarget, value: number) => Promise<void> {
  const ctx = useContext(CompletionPromptContext)
  if (!ctx) throw new Error('useSetEpisodesWatched must be used within a CompletionPromptProvider')
  return ctx.setEpisodesWatched
}
