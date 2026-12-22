// Which games exist is a fact about the code, so the games are constants here
// rather than something the server sends (add-games-higher-or-lower design.md
// D10). Each entry has a name, a line of text, a route and the medallion its
// posters wear. The Games page draws a tile for each, with that game's own
// progress and posters, and a game's own setup screen reads its name and text
// from the same entry so the two can't disagree.
export type GameId = 'higherOrLower' | 'guessTheAnime' | 'guessTheTheme' | 'timeline'

export type GameListing = {
  /** Names the game in what the browser holds for its tile (gameTiles.ts). */
  id: GameId
  name: string
  text: string
  to: string
  /** The medallion on the game's poster pair: `vs`, `question` over blurred posters, or `note` or `clock` over posters drawn clearly. */
  badge: 'vs' | 'question' | 'note' | 'clock'
}

export const HIGHER_OR_LOWER: GameListing = {
  id: 'higherOrLower',
  name: 'Higher or Lower',
  text: 'Which anime has the higher MAL score? See how many you can get in a row.',
  to: '/games/higher-or-lower',
  badge: 'vs',
}

export const GUESS_THE_ANIME: GameListing = {
  id: 'guessTheAnime',
  name: 'Guess the Anime',
  text: 'Find the hidden anime in 10 guesses. Every guess shows how close you were.',
  to: '/games/guess-the-anime',
  badge: 'question',
}

export const GUESS_THE_THEME: GameListing = {
  id: 'guessTheTheme',
  name: 'Guess the Opening/Ending',
  text: 'Name the anime from a split second of its opening or ending. Every miss gives you a longer listen.',
  to: '/games/guess-the-theme',
  badge: 'note',
}

export const TIMELINE: GameListing = {
  id: 'timeline',
  name: 'Timeline',
  text: 'Drag five anime into the order they first aired.',
  to: '/games/timeline',
  badge: 'clock',
}

// Every game, in the Games page's order.
export const GAMES: GameListing[] = [HIGHER_OR_LOWER, GUESS_THE_ANIME, GUESS_THE_THEME, TIMELINE]
