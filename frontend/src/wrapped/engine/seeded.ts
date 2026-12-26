// Numbers from 0 to 1 that look left to chance but come out the same for the same seed (the design's own
// generator), so what is scattered by them lies in the same places every time.
export function seeded(seed: number): () => number {
  let state = seed
  return () => {
    state = (state * 16807) % 2147483647
    return state / 2147483647
  }
}
