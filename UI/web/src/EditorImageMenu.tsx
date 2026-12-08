import { useEffect, useState } from 'react'
import type { Editor } from '@tiptap/core'
import { NodeSelection } from '@tiptap/pm/state'
import { IconCopy } from './icons'

interface Props {
  editor: Editor | null
  /** PNG bytes, base64. Capture stores them as a new image clip. */
  onCopy: (pngBase64: string) => Promise<void>
}

interface Menu {
  x: number
  y: number
  src: string
}

const isPicture = (target: EventTarget | null): HTMLImageElement | null => {
  if (!(target instanceof Element)) return null
  const img = target.closest('img')
  if (!img || img.classList.contains('ProseMirror-separator')) return null
  const src = img.getAttribute('src') ?? ''
  return src.startsWith('data:image/') ? img : null
}

/** Position of the image node under this element, so a click can select the picture itself. */
const imagePos = (editor: Editor, img: HTMLImageElement): number | null => {
  const pos = editor.view.posAtDOM(img, 0)
  if (editor.state.doc.nodeAt(pos)?.type.name === 'image') return pos
  const before = pos - 1
  if (before >= 0 && editor.state.doc.nodeAt(before)?.type.name === 'image') return before
  return null
}

const selectPicture = (editor: Editor, img: HTMLImageElement) => {
  const pos = imagePos(editor, img)
  if (pos == null) return
  const selection = NodeSelection.create(editor.state.doc, pos)
  if (!editor.state.selection.eq(selection)) editor.view.dispatch(editor.state.tr.setSelection(selection))
}

/** One frame of a gif or webp is enough: the clip stores a PNG. */
const toPngBase64 = async (src: string): Promise<string> => {
  if (/^data:image\/png;base64,/i.test(src)) return src.slice(src.indexOf(',') + 1).replace(/\s+/g, '')
  const image = new Image()
  image.src = src
  await image.decode()
  const canvas = document.createElement('canvas')
  canvas.width = image.naturalWidth
  canvas.height = image.naturalHeight
  const ctx = canvas.getContext('2d')
  if (!ctx || canvas.width < 1 || canvas.height < 1) throw new Error('This picture could not be copied.')
  ctx.drawImage(image, 0, 0)
  const url = canvas.toDataURL('image/png')
  const comma = url.indexOf(',')
  if (comma < 0) throw new Error('This picture could not be copied.')
  return url.slice(comma + 1)
}

/**
 * Click selects the picture (the blue-style outline). Right-click offers Copy image,
 * which puts that picture on the clipboard as its own image clip.
 */
export function EditorImageMenu({ editor, onCopy }: Props) {
  const [menu, setMenu] = useState<Menu | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!editor) return
    const dom = editor.view.dom
    const onClick = (event: MouseEvent) => {
      const img = isPicture(event.target)
      if (!img) return
      selectPicture(editor, img)
    }
    const onMenu = (event: MouseEvent) => {
      const img = isPicture(event.target)
      if (!img) return
      event.preventDefault()
      selectPicture(editor, img)
      setError('')
      setMenu({ x: event.clientX, y: event.clientY, src: img.getAttribute('src') ?? '' })
    }
    dom.addEventListener('click', onClick)
    dom.addEventListener('contextmenu', onMenu)
    return () => {
      dom.removeEventListener('click', onClick)
      dom.removeEventListener('contextmenu', onMenu)
    }
  }, [editor])

  useEffect(() => {
    if (!menu) return
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return
      event.preventDefault()
      event.stopPropagation()
      setMenu(null)
    }
    const onDown = (event: MouseEvent) => {
      if (!(event.target instanceof Element) || !event.target.closest('[data-image-menu]')) setMenu(null)
    }
    window.addEventListener('keydown', onKey, true)
    window.addEventListener('mousedown', onDown)
    return () => {
      window.removeEventListener('keydown', onKey, true)
      window.removeEventListener('mousedown', onDown)
    }
  }, [menu])

  if (!menu) return null
  return (
    <div
      className="popover image-menu"
      role="menu"
      data-image-menu=""
      style={{ position: 'fixed', left: menu.x, top: menu.y }}
    >
      <button
        type="button"
        className="pop-item"
        role="menuitem"
        autoFocus
        disabled={busy}
        onClick={() => {
          setBusy(true)
          setError('')
          void toPngBase64(menu.src)
            .then((png) => onCopy(png))
            .then(() => setMenu(null))
            .catch((reason: unknown) => {
              setError(reason instanceof Error && reason.message ? reason.message : 'This picture could not be copied.')
              setBusy(false)
            })
        }}
      >
        <span className="ctx-icon"><IconCopy /></span>
        Copy image
      </button>
      {error && <div className="image-menu-error">{error}</div>}
    </div>
  )
}
