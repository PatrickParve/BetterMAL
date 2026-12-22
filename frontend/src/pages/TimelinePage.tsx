import { useMemo, useState } from 'react'
import { ApiError, getTimelinePool, getTimelineState, startTimeline } from '../api/client.ts'
import type { GameSettings, TimelineCheckDto, TimelineGameDto, TimelineStateDto } from '../api/types.ts'
import { GameLobby } from '../components/Games/GameLobby.tsx'
import { TIMELINE } from '../components/Games/games.ts'
import { beginRead, landOnGame, playingProgress, recordProgress } from '../components/Games/gameTiles.ts'
import {
  readStoredSettings,
  settingsKey,
  withinYears,
  writeStoredSettings,
  type GameLobbySettings,
} from '../components/Games/gameSettings.ts'
import { SetupPosters } from '../components/Games/SetupPosters.tsx'
import { clearArrangement } from '../components/Games/timelineArrangement.ts'
import { TimelineBoard } from '../components/Games/TimelineBoard.tsx'
import type { FinishedTimelineGame } from '../components/Games/timelineGame.ts'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { usePageData } from '../hooks/usePageData.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { preloadPictures } from '../utils/preloadPictures.ts'
import './TimelinePage.css'

// Timeline (add-timeline-game design.md D9). One read of the game's state, then the
// board while a game is in progress and the setup screen otherwise, as the other games'
// pages do. The game itself lives on the server, so the page carries only what it needs
// to draw: the read and the setup screen's settings. A checked game stays on the board
// until I leave it, and nothing about it is kept on the server or in the browser's
// storage: the one place it is held is this history entry's snapshot, so going to
// another page and coming Back, or Forward, finds it as I left it (timeline-game "A
// checked game can be returned to"); Back to start, Escape and Play again drop it. Whether
// a game is in progress is recorded for its Games tile as the server says it (gameTiles.ts).

// The longest the page waits for a game's pictures; a slow one is drawn when it comes. The
// setup screen waits for none.
const PRELOAD_WAIT_MS = 1200

// The settings this game last played with in this browser; each game keeps its own.
const SETTINGS_KEY = 'bettermal.timeline.settings'

const NOT_ENOUGH = 'Not enough anime for these settings.'

// The five cards' pictures, at the size the board draws them, so a game opens with
// them drawn.
function preloadCards(game: TimelineGameDto): Promise<void> {
  return preloadPictures(
    game.cards.map((card) => card.pictureUrl),
    'tile',
    PRELOAD_WAIT_MS,
  )
}

export function TimelinePage() {
  const { hideHentai } = useContentFilter()
  const { data, setData, reload, failed, retry } = usePageData<TimelineStateDto>(`timeline:${hideHentai}`, async () => {
    const began = beginRead()
    const state = await getTimelineState({ hideHentai })
    landOnGame(began, 'timeline', hideHentai, { progress: playingProgress(state.game), pictures: state.pictures })
    // The five cards of a game in progress appear with their pictures.
    if (state.game) await preloadCards(state.game)
    return state
  })

  // Seeded from what was last played with in this browser, and from the history
  // entry's snapshot on Back, so the settings survive the board and back.
  const [initialSettings] = useState(() => readStoredSettings(SETTINGS_KEY))
  const [chosen, setSettings] = useRestorableState<GameLobbySettings>('settings', initialSettings)
  // The game checked on this entry, if one has been: the answer and what I added from
  // it, restored with the rest of the entry. A fresh visit starts with none, so a new
  // trip to the page finds the setup screen, and a reload does too.
  const [finished, setFinished] = useRestorableState<FinishedTimelineGame | null>('finished', null)
  // Settings Play again was refused with (a 409: they no longer give a game). The setup
  // screen it returns to says there aren't enough anime for them until they change, as
  // it does for a refused Play of its own. The count alone can't always say so: it
  // counts months, and a deal can also fail on the franchise rule.
  const [refusedKey, setRefusedKey] = useState<string | null>(null)
  const years = data?.years ?? null
  const settings = useMemo(() => withinYears(chosen, years), [chosen, years])

  // Deals a game and waits, up to a moment, for its five pictures before the board
  // swaps in: from the setup screen's Play and from Play again alike.
  async function startGame(forSettings: GameSettings): Promise<TimelineGameDto> {
    const game = await startTimeline(forSettings)
    recordProgress('timeline', playingProgress(game))
    await preloadCards(game)
    return game
  }

  function handleStarted(game: TimelineGameDto, played: GameLobbySettings) {
    writeStoredSettings(SETTINGS_KEY, played)
    // Whatever was arranged before belongs to a game this one has replaced.
    clearArrangement(game.id)
    setRefusedKey(null)
    setFinished(null)
    setData((prev) => (prev === null ? prev : { ...prev, game }))
  }

  // A new game with the settings this one was played with, which are the ones the
  // setup screen last played with. Throws on a refusal, which the board reports.
  async function handlePlayAgain() {
    try {
      handleStarted(await startGame({ ...settings, hideHentai }), settings)
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) setRefusedKey(settingsKey(settings, hideHentai))
      throw err
    }
  }

  // A game has been checked: the server holds none now, and this entry holds this one.
  function handleChecked(result: TimelineCheckDto) {
    const game = data?.game
    if (game === null || game === undefined) return
    setFinished({ id: game.id, result, added: [] })
  }

  function handleAdded(animeId: number) {
    setFinished((prev) => (prev === null || prev.added.includes(animeId) ? prev : { ...prev, added: [...prev.added, animeId] }))
  }

  // Checked and left, or ended: nothing is kept of the game.
  function handleLeave() {
    setFinished(null)
    setData((prev) => (prev === null ? prev : { ...prev, game: null }))
  }

  // A checked game is drawn from what this entry kept, whatever the server says now: it
  // holds no game once one has been checked.
  const shownId = finished !== null ? finished.id : (data?.game?.id ?? null)
  const refused = refusedKey !== null && refusedKey === settingsKey(settings, hideHentai)

  return (
    <div className="timeline-page">
      {data !== null && shownId !== null && (
        <TimelineBoard
          key={shownId}
          game={finished === null ? data.game : null}
          finished={finished}
          onlyMyList={settings.list === 'OnlyMyList'}
          onOver={() => recordProgress('timeline', null)}
          onChecked={handleChecked}
          onAdded={handleAdded}
          onEnded={handleLeave}
          onLeave={handleLeave}
          onPlayAgain={handlePlayAgain}
          onStale={() => void reload()}
        />
      )}
      {data !== null && shownId === null && (
        <GameLobby
          game={TIMELINE}
          art={<SetupPosters game={TIMELINE} />}
          years={data.years}
          settings={settings}
          onSettingsChange={setSettings}
          readPool={getTimelinePool}
          start={startGame}
          onStarted={handleStarted}
          showScoreNote={false}
          // The lobby's own line for settings that can't give a game, for the ones Play
          // again was just refused with.
          notReadyText={refused ? NOT_ENOUGH : undefined}
        />
      )}
      {data === null && failed && <LoadFailedNotice what="Timeline" onRetry={retry} />}
      <LoadingNotice active={data === null && !failed} className="timeline-page__loading" />
    </div>
  )
}
