import { useMemo, useState } from 'react'
import { getHigherOrLowerPool, getHigherOrLowerState, startHigherOrLower } from '../api/client.ts'
import type { GameSettings, HigherOrLowerGameDto, HigherOrLowerStateDto } from '../api/types.ts'
import { GameLobby } from '../components/Games/GameLobby.tsx'
import { HIGHER_OR_LOWER } from '../components/Games/games.ts'
import { beginRead, landOnGame, recordProgress, streakProgress } from '../components/Games/gameTiles.ts'
import { HigherLowerTable } from '../components/Games/HigherLowerTable.tsx'
import { SetupPosters } from '../components/Games/SetupPosters.tsx'
import {
  readStoredSettings,
  withinYears,
  writeStoredSettings,
  type GameLobbySettings,
} from '../components/Games/gameSettings.ts'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { usePageData } from '../hooks/usePageData.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import { preloadPictures } from '../utils/preloadPictures.ts'
import './HigherLowerPage.css'

// Higher or Lower (add-games-higher-or-lower design.md D10). One read of the
// game's state, then the table while a game is in progress and the setup screen
// otherwise. The game itself lives on the server, so the page only carries what
// it needs to draw: the read (kept current as rounds advance, so Back restores
// the round the game is on) and the setup screen's settings. A game that has
// ended stays on the table until I leave it, and nothing about it is kept.
// How far the game has got is recorded for its Games tile as the server says it
// (gameTiles.ts).
// The longest the page waits for a round's pictures; a slow one is drawn when it
// comes. The setup screen waits for none.
const PRELOAD_WAIT_MS = 1200

// The settings this game last played with in this browser; each game keeps its own.
const SETTINGS_KEY = 'bettermal.higherOrLower.settings'

// Starts a game, and holds the setup screen until the first two pictures have
// downloaded, so the table opens with them drawn rather than filling them in a
// beat later.
async function startWithPictures(settings: GameSettings): Promise<HigherOrLowerGameDto> {
  const game = await startHigherOrLower(settings)
  recordProgress('higherOrLower', streakProgress(game))
  await preloadPictures([game.left.pictureUrl, game.right.pictureUrl], 'card', PRELOAD_WAIT_MS)
  return game
}

export function HigherLowerPage() {
  const { hideHentai } = useContentFilter()
  const { data, setData, reload, failed, retry } = usePageData<HigherOrLowerStateDto>(
    `higher-or-lower:${hideHentai}`,
    async () => {
      const began = beginRead()
      const state = await getHigherOrLowerState({ hideHentai })
      landOnGame(began, 'higherOrLower', hideHentai, { progress: streakProgress(state.game), pictures: state.pictures })
      if (state.game) await preloadPictures([state.game.left.pictureUrl, state.game.right.pictureUrl], 'card', PRELOAD_WAIT_MS)
      return state
    },
  )

  // Seeded from what was last played with in this browser, and from the history
  // entry's snapshot on Back, so the settings survive the table and back.
  const [initialSettings] = useState(() => readStoredSettings(SETTINGS_KEY))
  const [chosen, setSettings] = useRestorableState<GameLobbySettings>('settings', initialSettings)
  const years = data?.years ?? null
  const settings = useMemo(() => withinYears(chosen, years), [chosen, years])

  function handleStarted(game: HigherOrLowerGameDto, played: GameLobbySettings) {
    writeStoredSettings(SETTINGS_KEY, played)
    setData((prev) => (prev === null ? prev : { ...prev, game }))
  }

  function handleAdvanced(game: HigherOrLowerGameDto) {
    setData((prev) => (prev === null ? prev : { ...prev, game }))
  }

  // A new game with the settings this one was played with, which are the ones the
  // setup screen last played with. Throws on a refusal, which the table reports.
  async function handlePlayAgain() {
    handleStarted(await startWithPictures({ ...settings, hideHentai }), settings)
  }

  // Over, or ended with End game: the server holds no game any more.
  function handleLeave() {
    setData((prev) => (prev === null ? prev : { ...prev, game: null }))
  }

  return (
    <div className="higher-lower-page">
      {data !== null && data.game !== null && (
        <HigherLowerTable
          key={data.game.id}
          game={data.game}
          onlyMyList={settings.list === 'OnlyMyList'}
          onProgress={(progress) => recordProgress('higherOrLower', progress)}
          onAdvanced={handleAdvanced}
          onLeave={handleLeave}
          onPlayAgain={handlePlayAgain}
          onStale={() => void reload()}
        />
      )}
      {data !== null && data.game === null && (
        <GameLobby
          game={HIGHER_OR_LOWER}
          art={<SetupPosters game={HIGHER_OR_LOWER} />}
          years={data.years}
          settings={settings}
          onSettingsChange={setSettings}
          readPool={getHigherOrLowerPool}
          start={startWithPictures}
          onStarted={handleStarted}
        />
      )}
      {data === null && failed && <LoadFailedNotice what="Higher or Lower" onRetry={retry} />}
      <LoadingNotice active={data === null && !failed} className="higher-lower-page__loading" />
    </div>
  )
}
