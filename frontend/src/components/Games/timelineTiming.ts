// How long each step of Timeline's reveal and dragging takes (add-timeline-game
// design.md D10, D13). The server has judged the check before any of the reveal
// runs, so these only pace what's shown: leaving part-way loses nothing. With
// reduced motion every step happens at once. TimelineBoard.css repeats the dates'
// fade and the drop's settle as transitions; keep the two in step.

// 1. Each card takes its mark, in my order.
export const MARKS_MS = 650
// 2. The cards slide into the real order.
export const SLIDE_MS = 700
// 3. The dates fade in, with the verdict.
export const DATES_FADE_MS = 350

// While dragging: the other cards glide to make room, and a dropped card's copy
// glides into its place.
export const REORDER_MS = 200
export const SETTLE_MS = 180
