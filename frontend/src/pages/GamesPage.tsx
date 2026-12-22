import { useEffect, useRef } from 'react'
import { getGuessTheAnimeState, getGuessTheThemeState, getHigherOrLowerState, getTimelineState } from '../api/client.ts'
import { GAMES, type GameId } from '../components/Games/games.ts'
import { GameTile } from '../components/Games/GameTile.tsx'
import {
  beginRead,
  guessProgress,
  isCurrent,
  landOnGamesPage,
  pairsForVisit,
  playingProgress,
  showPair,
  songOf,
  streakProgress,
  useTiles,
  type TilePair,
  type TilePairs,
} from '../components/Games/gameTiles.ts'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { usePageData } from '../hooks/usePageData.ts'
import { useRestorableState } from '../hooks/useRestorableState.ts'
import './GamesPage.css'

// The games available, one tile each (games-page). Only games that exist are drawn, with
// no placeholder for one still to come. The tiles come from the code, so they are there in
// the page's first frame, and what this browser holds from before fills them in: how far
// each game has got, and the posters the last visit downloaded for this one (gameTiles.ts).
// Nothing here waits for the server or for a picture, so there is no loading line.
//
// Each game's own state holds its progress and two posters, so the page reads the four at
// once inside its one `usePageData` and needs no route of its own (add-guess-the-anime
// design.md D3: a read takes about 12ms, so the four in a `Promise.all` cost nothing over
// one). It is keyed on Hide NSFW, which shapes the posters. The read corrects the progress
// where it stands, and its posters are downloaded for the next visit: the ones on screen
// don't change while the page is open.
export function GamesPage() {
  const { hideHentai } = useContentFilter()
  const tiles = useTiles()

  // This visit's posters, kept with the history entry so Back finds the ones I left.
  // Pressing Games while on Games is a new entry for a page that never closed, so it
  // carries on with the same ones.
  const open = useRef<TilePairs | null>(null)
  const [pairs, setPairs] = useRestorableState<TilePairs>(`pairs:${hideHentai}`, open.current ?? pairsForVisit(hideHentai))
  open.current = pairs
  useEffect(() => setPairs((current) => current), [setPairs])

  // A song drawn on another device is heard of when this page's read lands. The posters
  // the visit opened with stay through that, though every later visit has new ones.
  const heardOf = useRef<{ from: number; to: number } | null>(null)

  const { data, failed, retry, reload } = usePageData<TilePairs>(`games:${hideHentai}`, async () => {
    const began = beginRead()
    const [higherOrLower, guessTheAnime, guessTheTheme, timeline] = await Promise.all([
      getHigherOrLowerState({ hideHentai }),
      getGuessTheAnimeState({ hideHentai }),
      getGuessTheThemeState({ hideHentai }),
      getTimelineState({ hideHentai }),
    ])
    const themePair = landOnGamesPage(began, 'guessTheTheme', hideHentai, {
      progress: playingProgress(guessTheTheme.game),
      pictures: guessTheTheme.pictures,
      song: songOf(guessTheTheme.game),
    })
    if (themePair !== null && themePair.drops !== began.drops) heardOf.current = { from: began.drops, to: themePair.drops }
    return {
      higherOrLower: landOnGamesPage(began, 'higherOrLower', hideHentai, {
        progress: streakProgress(higherOrLower.game),
        pictures: higherOrLower.pictures,
      }),
      guessTheAnime: landOnGamesPage(began, 'guessTheAnime', hideHentai, {
        progress: guessProgress(guessTheAnime.game),
        pictures: guessTheAnime.pictures,
      }),
      guessTheTheme: themePair,
      timeline: landOnGamesPage(began, 'timeline', hideHentai, {
        progress: playingProgress(timeline.game),
        pictures: timeline.pictures,
      }),
    }
  })

  function pairOnScreen(game: GameId, from: TilePairs): TilePair | null {
    const pair = from[game]
    if (pair === null || isCurrent(game, pair)) return pair
    return heardOf.current?.to === tiles.drops && heardOf.current.from === pair.drops ? pair : null
  }

  // Where the browser held no posters, as on its first visit, the read's own are drawn and
  // fill in as they arrive.
  useEffect(() => {
    if (data === null) return
    setPairs((current) => {
      const missing = GAMES.filter(({ id }) => {
        const picked = data[id]
        return pairOnScreen(id, current) === null && picked !== null && isCurrent(id, picked)
      })
      return missing.length === 0 ? current : { ...current, ...Object.fromEntries(missing.map(({ id }) => [id, data[id]])) }
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [data, tiles.drops, setPairs])

  // The setup screens show the pair their tile shows.
  useEffect(() => {
    for (const { id } of GAMES) {
      const pair = pairs[id]
      if (pair !== null) showPair(id, hideHentai, pair)
    }
  }, [pairs, hideHentai])

  // A song drawn in this browser while the page is open (Play pressed just before coming
  // here, or in another tab) takes Guess the Opening/Ending's posters off it, and new ones
  // are read.
  const drops = useRef(tiles.drops)
  useEffect(() => {
    if (drops.current === tiles.drops) return
    drops.current = tiles.drops
    if (heardOf.current?.to !== tiles.drops) void reload()
  }, [tiles.drops, reload])

  const nothingToShow = GAMES.every(({ id }) => pairOnScreen(id, pairs) === null && tiles.progress[id] === undefined)

  return (
    <div className="games-page">
      <div className="games-page__header">
        <h1 className="games-page__title">Games</h1>
      </div>

      <div className="games-page__grid">
        {GAMES.map((game) => (
          <GameTile
            key={game.id}
            game={game}
            pictures={pairOnScreen(game.id, pairs)?.pictures ?? []}
            progress={tiles.progress[game.id] ?? null}
          />
        ))}
      </div>
      {failed && nothingToShow && <LoadFailedNotice what="your games in progress" onRetry={retry} />}
    </div>
  )
}
