import { useContentFilter } from '../../context/ContentFilterContext.tsx'
import type { GameListing } from './games.ts'
import { useSetupPictures } from './gameTiles.ts'
import { PosterPair } from './PosterPair.tsx'

// The poster pair on a game's setup screen: the same two posters as its Games tile
// (games-page "A game's setup screen shows its tile's posters"). The setup screen never
// waits for them. Where the browser holds none, the game's own read brings a pair that
// fills in.
export function SetupPosters({ game }: { game: GameListing }) {
  const { hideHentai } = useContentFilter()
  const pictures = useSetupPictures(game.id, hideHentai)
  return <PosterPair pictures={pictures ?? []} size="lobby" badge={game.badge} />
}
