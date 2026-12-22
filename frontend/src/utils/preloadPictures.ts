import { displayPictureUrl, type PictureTier } from './anime.ts'

// Loads still in flight are held here, so nothing can collect an image while its
// download runs.
const inFlight = new Set<HTMLImageElement>()

// Downloads and decodes one picture, and gives it back if it arrived. decode() settles for
// a failed picture too, by rejecting, and a failed picture has no width.
function loadPicture(url: string, tier: PictureTier): Promise<HTMLImageElement | null> {
  const image = new Image()
  inFlight.add(image)
  const settle = () => {
    inFlight.delete(image)
    return image.naturalWidth > 0 ? image : null
  }
  image.src = displayPictureUrl(url, tier)
  return image.decode().then(settle, settle)
}

const after = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms))

// Starts downloading and decoding these pictures at the size a surface of this
// tier will ask for, so the <img> that draws them later finds them in the cache
// and shows at once instead of fading in (artwork-presentation "A picture fades
// in as it arrives"). The URL goes through the same displayPictureUrl the
// surface uses, so both ask for the very same file. Resolves when every picture
// is ready, a failed one counting as ready, or after `maxWaitMs`, whichever
// comes first: a slow picture must never hold a screen back for long. Callers
// that only want the head start leave the promise alone.
export function preloadPictures(
  urls: (string | null | undefined)[],
  tier: PictureTier,
  maxWaitMs: number,
): Promise<void> {
  const loads = urls.filter((url): url is string => !!url).map((url) => loadPicture(url, tier))
  return Promise.race([Promise.all(loads).then(() => undefined), after(maxWaitMs)])
}

// The same downloads, for a caller that has to know how they went: the pictures, only
// when every one is ready within `maxWaitMs`, and null when one has failed or is still
// on its way by then. A browser may forget a picture nothing refers to, so a caller that
// needs them to be there later keeps what it is given.
export function picturesArrived(urls: string[], tier: PictureTier, maxWaitMs: number): Promise<HTMLImageElement[] | null> {
  const loads = Promise.all(urls.map((url) => loadPicture(url, tier))).then((images) => {
    const here = images.filter((image) => image !== null)
    return here.length === images.length ? here : null
  })
  return Promise.race([loads, after(maxWaitMs).then(() => null)])
}
