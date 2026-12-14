import { useCallback, useRef, useState } from 'react'
import { useActionFailure } from '../../context/ActionFailureContext.tsx'
import type { Scene } from './layout.ts'
import { renderSceneToCanvas } from './paintScene.ts'

// Saving a slide as an image (add-year-wrapped design.md D13): the slide's scene painted at
// 1080 x 1920 by the canvas renderer, as a PNG, handed to the browser as a download. It reads
// the scene and nothing on the page, so the image is the same from any window and shows none
// of the player.

// How long the download's address stays alive: Safari starts the download after the click.
const OBJECT_URL_LIFETIME_MS = 10_000

function canvasToBlob(canvas: HTMLCanvasElement): Promise<Blob> {
  return new Promise((resolve, reject) => {
    canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('The browser could not make the image.'))), 'image/png')
  })
}

function download(blob: Blob, fileName: string) {
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  link.style.display = 'none'
  document.body.appendChild(link)
  link.click()
  link.remove()
  setTimeout(() => URL.revokeObjectURL(url), OBJECT_URL_LIFETIME_MS)
}

// Paints the scene and downloads it as `fileName`. It throws when the browser cannot make
// the image; a picture it cannot read is drawn as the placeholder instead.
export async function saveSlideImage(scene: Scene, fileName: string): Promise<void> {
  const canvas = await renderSceneToCanvas(scene)
  download(await canvasToBlob(canvas), fileName)
}

// The Save image control's state: `saving` while an image is being made (the control shows it
// busy and disabled), a press while one is being made does nothing, and a save that fails
// raises the app's failure notice naming the slide. `onStart` runs as a save begins, which is
// when the player pauses.
export function useSaveSlide(onStart?: () => void): {
  saving: boolean
  save: (scene: Scene, slideName: string, fileName: string) => Promise<void>
} {
  const reportFailure = useActionFailure()
  const [saving, setSaving] = useState(false)
  const busy = useRef(false)
  const onStartRef = useRef(onStart)
  onStartRef.current = onStart

  const save = useCallback(
    async (scene: Scene, slideName: string, fileName: string) => {
      if (busy.current) return
      busy.current = true
      setSaving(true)
      onStartRef.current?.()
      try {
        await saveSlideImage(scene, fileName)
      } catch (error) {
        reportFailure({ title: `The ${slideName} image was not saved`, reason: error instanceof Error ? error.message : null })
      } finally {
        busy.current = false
        setSaving(false)
      }
    },
    [reportFailure],
  )

  return { saving, save }
}
