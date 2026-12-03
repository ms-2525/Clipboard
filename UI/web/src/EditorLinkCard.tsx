/**
 * The card under a link in the F2 editor: the full address, then Copy / Edit / Open / Remove. It shows
 * on hover, and while the caret sits inside a link, so keyboard users get it too. Edit opens the
 * toolbar's own link box (one editing surface for links); Remove keeps the words and drops the address.
 */
import { useEffect, useRef, useState } from 'react'
import type { Editor } from '@tiptap/core'
import { IconCheck, IconCopy, IconEdit, IconExternal, IconUnlink, IconWarning } from './icons'

interface Props {
  editor: Editor | null
  /** Opens the toolbar's link box; the card has already put the caret in the link. */
  onEdit: () => void
  /** Puts the address on the clipboard; rejects with the user-facing reason. */
  onCopy: (href: string) => Promise<void>
  /** Opens the address in the default browser or mail app; the host toasts a failure. */
  onOpen: (href: string) => void
}

interface Card {
  href: string
  /** Document position inside the link, so Edit / Remove act on this link even after the pointer moves on. */
  pos: number
  left: number
  top: number
}

const CARD_WIDTH = 340
/** Long enough to move the pointer from the link down onto the card. */
const HIDE_DELAY_MS = 250

export function EditorLinkCard({ editor, onEdit, onCopy, onOpen }: Props) {
  const [card, setCard] = useState<Card | null>(null)
  const [copied, setCopied] = useState<'no' | 'yes' | 'failed'>('no')
  const hideTimer = useRef(0)
  const overCard = useRef(false)

  useEffect(() => {
    if (!editor) return
    const dom = editor.view.dom as HTMLElement
    const show = (anchor: HTMLAnchorElement) => {
      window.clearTimeout(hideTimer.current)
      const box = anchor.getBoundingClientRect()
      const href = anchor.getAttribute('href') ?? ''
      if (!href) return
      setCard((current) =>
        current?.href === href && current.top === box.bottom
          ? current
          : { href, pos: editor.view.posAtDOM(anchor, 0), left: box.left, top: box.bottom },
      )
      setCopied('no')
    }
    /** The link holding the caret, if any: the card falls back to it when the pointer leaves. */
    const caretAnchor = () => {
      if (!editor.isFocused || !editor.isActive('link')) return null
      const at = editor.view.domAtPos(editor.state.selection.from)
      const node = at.node instanceof HTMLElement ? at.node : at.node.parentElement
      return node?.closest('a') ?? null
    }
    const hideSoon = () => {
      window.clearTimeout(hideTimer.current)
      hideTimer.current = window.setTimeout(() => {
        if (overCard.current) return
        const anchor = caretAnchor()
        if (anchor) show(anchor)
        else setCard(null)
      }, HIDE_DELAY_MS)
    }
    const onOver = (event: MouseEvent) => {
      const anchor = (event.target as HTMLElement).closest('a')
      if (anchor) show(anchor)
    }
    const onOut = (event: MouseEvent) => {
      if ((event.target as HTMLElement).closest('a')) hideSoon()
    }
    const onCaret = () => {
      const anchor = caretAnchor()
      if (anchor) show(anchor)
      else hideSoon()
    }
    // A fixed card would float away from its link when the sheet scrolls.
    const scroller = dom.closest('.editor-scroll')
    const close = () => setCard(null)
    dom.addEventListener('mouseover', onOver)
    dom.addEventListener('mouseout', onOut)
    scroller?.addEventListener('scroll', close)
    editor.on('selectionUpdate', onCaret)
    return () => {
      dom.removeEventListener('mouseover', onOver)
      dom.removeEventListener('mouseout', onOut)
      scroller?.removeEventListener('scroll', close)
      editor.off('selectionUpdate', onCaret)
      window.clearTimeout(hideTimer.current)
    }
  }, [editor])

  if (!editor || !card) return null

  const inLink = () => editor.chain().focus().setTextSelection(card.pos + 1).extendMarkRange('link')
  const left = Math.max(8, Math.min(card.left, window.innerWidth - CARD_WIDTH - 8))

  return (
    <div
      className="popover link-card"
      role="toolbar"
      aria-label="Link"
      style={{ position: 'fixed', left, top: card.top + 6, width: CARD_WIDTH }}
      onMouseEnter={() => {
        overCard.current = true
        window.clearTimeout(hideTimer.current)
      }}
      onMouseLeave={() => {
        overCard.current = false
        setCard(null)
      }}
      // The caret stays in the editor: pressing a card button must not blur it.
      onMouseDown={(event) => event.preventDefault()}
    >
      <div className="link-card-href" title={card.href}>
        {card.href}
      </div>
      <div className="link-card-actions">
        <button
          type="button"
          className="link-card-btn"
          onClick={() => onCopy(card.href).then(() => setCopied('yes'), () => setCopied('failed'))}
        >
          {copied === 'yes' ? <IconCheck /> : copied === 'failed' ? <IconWarning /> : <IconCopy />}
          {copied === 'yes' ? 'Copied' : copied === 'failed' ? 'Could not copy' : 'Copy'}
        </button>
        {editor.isEditable && (
          <button
            type="button"
            className="link-card-btn"
            onClick={() => {
              inLink().run()
              setCard(null)
              onEdit()
            }}
          >
            <IconEdit />
            Edit
          </button>
        )}
        <button type="button" className="link-card-btn" onClick={() => onOpen(card.href)}>
          <IconExternal />
          Open
        </button>
        {editor.isEditable && (
          <button
            type="button"
            className="link-card-btn danger"
            onClick={() => {
              inLink().unsetLink().run()
              setCard(null)
            }}
          >
            <IconUnlink />
            Remove
          </button>
        )}
      </div>
    </div>
  )
}
