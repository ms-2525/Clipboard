import { useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import * as ContextMenu from '@radix-ui/react-context-menu'
import type { ClipItem, ClipLink } from './host'
import type { MoveTarget } from './MoveToTab'
import { allLinksText, MENU_LINKS, shortHref } from './RowLinks'
import { Keycaps, SHORTCUTS } from './shortcuts'
import {
  IconCheck,
  IconChevron,
  IconChevronRight,
  IconCopy,
  IconDownload,
  IconEdit,
  IconFolder,
  IconInfo,
  IconLinkSmall,
  IconOpen,
  IconTrash,
} from './icons'

interface Props {
  clip: ClipItem
  targets: MoveTarget[]
  x: number
  y: number
  /** False for file lists: the host refuses to save or open them as a document. */
  canSave: boolean
  canOpen: boolean
  /** The clip's link addresses (empty = no "Copy link address" item). */
  links: ClipLink[]
  onEdit: () => void
  onCopy: () => void
  onSaveAs: () => void
  onDelete: () => void
  onOpenDefault: () => void
  onInfo: () => void
  onMove: (tabId: number | null) => void
  /** Put `text` on the clipboard; `what` is the toast's second line. */
  onCopyLink: (text: string, what: string) => void
  onClose: () => void
}

/** Tab ids travel as strings; "all" is the Inbox (null) destination. */
const tabKey = (id: number | null) => (id == null ? 'all' : String(id))

/**
 * One flat menu: Edit, Copy, Export, Delete, Open in default app, Clip info, then an
 * inline Move-to-tab section with a tick on the current tab. Everything lives
 * in the same box, so there is no flyout to clip, flip or portal.
 */
export function RowMenu({
  clip,
  targets,
  x,
  y,
  canSave,
  canOpen,
  links,
  onEdit,
  onCopy,
  onSaveAs,
  onDelete,
  onOpenDefault,
  onInfo,
  onMove,
  onCopyLink,
  onClose,
}: Props) {
  const triggerRef = useRef<HTMLSpanElement>(null)
  const contentRef = useRef<HTMLDivElement>(null)
  const moveRef = useRef<HTMLDivElement>(null)
  const firstDestRef = useRef<HTMLDivElement>(null)
  const [openDests, setOpenDests] = useState(false)
  const linksRef = useRef<HTMLDivElement>(null)
  const firstLinkRef = useRef<HTMLDivElement>(null)
  const [openLinks, setOpenLinks] = useState(false)
  /** Keyboard opens carry focus into the destinations after commit; clicks keep it. */
  const focusDests = useRef(false)
  const currentKey = tabKey(clip.tabId)

  // The parent already ate the row's contextmenu, and this menu anchors to the
  // event point rather than the trigger box. Replay the point so floating-ui
  // collides against the cursor instead of the viewport origin.
  useLayoutEffect(() => {
    triggerRef.current?.dispatchEvent(
      new MouseEvent('contextmenu', {
        bubbles: true,
        cancelable: true,
        clientX: x,
        clientY: y,
        view: window,
      }),
    )
  }, [x, y])

  useLayoutEffect(() => {
    if (!openDests || !focusDests.current) return
    focusDests.current = false
    firstDestRef.current?.focus()
  }, [openDests])

  // Radix positions the 0×0 trigger but does not shift a 236 px menu back inside a narrow
  // window. Pin it to the cursor, clamped to the viewport, and re-clamp when it grows.
  const [offset, setOffset] = useState({ dx: 0, dy: 0 })
  // The portal's ref is attached after the first layout pass, so one frame later re-measures.
  const [settled, setSettled] = useState(0)
  useLayoutEffect(() => {
    const frame = requestAnimationFrame(() => setSettled((value) => value + 1))
    return () => cancelAnimationFrame(frame)
  }, [])
  useLayoutEffect(() => {
    const element = contentRef.current
    const wrapper = element?.parentElement
    if (!element || !wrapper) return
    const origin = wrapper.getBoundingClientRect()
    const width = element.offsetWidth
    const height = element.offsetHeight
    const left = Math.max(8, Math.min(x, window.innerWidth - width - 8))
    const top = Math.max(8, Math.min(y, window.innerHeight - height - 8))
    const dx = Math.round(left - origin.left - offset.dx)
    const dy = Math.round(top - origin.top - offset.dy)
    if (dx !== 0 || dy !== 0) setOffset({ dx: offset.dx + dx, dy: offset.dy + dy })
  }, [x, y, openDests, openLinks, offset.dx, offset.dy, settled])

  const openSection = (moveFocus: boolean) => {
    setOpenLinks(false)
    if (openDests) {
      if (moveFocus) firstDestRef.current?.focus()
      return
    }
    if (moveFocus) focusDests.current = true
    setOpenDests(true)
  }

  const closeSection = () => {
    setOpenDests(false)
    moveRef.current?.focus()
  }

  const onMenuKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const target = event.target as HTMLElement
    if (event.key !== 'ArrowLeft') return
    if (target.closest('.ctx-links') != null || target.dataset.links === 'toggle') {
      event.preventDefault()
      event.stopPropagation()
      setOpenLinks(false)
      linksRef.current?.focus()
      return
    }
    if (target.closest('.ctx-dests') == null && target.dataset.move !== 'toggle') return
    event.preventDefault()
    event.stopPropagation()
    if (openDests) closeSection()
  }

  const item = (key: string, label: string, icon: ReactNode, action: () => void, hint?: string, danger?: boolean) => (
    <ContextMenu.Item
      key={key}
      className={danger ? 'ctx-item danger' : 'ctx-item'}
      onSelect={action}
    >
      <span className="ctx-icon">{icon}</span>
      <span className="ctx-label">{label}</span>
      {hint ? <Keycaps combo={hint} /> : null}
    </ContextMenu.Item>
  )

  return (
    <ContextMenu.Root onOpenChange={(next) => { if (!next) onClose() }}>
      <ContextMenu.Trigger
        ref={triggerRef}
        aria-hidden
        style={{ position: 'fixed', left: x, top: y, width: 0, height: 0, padding: 0, border: 0 }}
      />
      <ContextMenu.Portal>
        <ContextMenu.Content
          ref={contentRef}
          className="popover ctx-menu"
          style={{ transform: `translate(${offset.dx}px, ${offset.dy}px)` }}
          aria-label="Clip actions"
          side="right"
          align="start"
          sideOffset={0}
          collisionPadding={8}
          // The popper owns position/transform; forcing a position here would escape its
          // collision shift and clip the menu at narrow widths.
          onCloseAutoFocus={(event) => event.preventDefault()}
          onEscapeKeyDown={(event) => {
            // preventDefault cancels Radix's own dismiss, so close explicitly.
            // The window key matrix re-subscribes on close; without stopPropagation
            // the same keystroke hides the app.
            event.preventDefault()
            event.stopPropagation()
            onClose()
          }}
          onKeyDown={onMenuKeyDown}
        >
          <div className="ctx-title" title={`${clip.app} · ${clip.title}`}>
            {clip.app} · {clip.title || 'Untitled clip'}
          </div>
          {item('edit', 'Edit', <IconEdit />, onEdit, SHORTCUTS.edit)}
          {item('copy', 'Copy', <IconCopy />, onCopy, SHORTCUTS.copy)}
          {links.length === 1 &&
            item('link', 'Copy link address', <IconLinkSmall />, () => onCopyLink(links[0].href, shortHref(links[0].href)))}
          {links.length > 1 && (
            <ContextMenu.Item
              ref={linksRef}
              className="ctx-item"
              data-links="toggle"
              aria-haspopup="true"
              aria-expanded={openLinks}
              onSelect={(event) => event.preventDefault()}
              onClick={(event) => {
                event.preventDefault()
                const next = !openLinks
                setOpenLinks(next)
                if (next) setOpenDests(false)
              }}
              onKeyDown={(event) => {
                if (event.key !== 'ArrowRight' && event.key !== 'Enter') return
                event.preventDefault()
                if (openLinks) firstLinkRef.current?.focus()
                else {
                  setOpenDests(false)
                  setOpenLinks(true)
                }
              }}
            >
              <span className="ctx-icon">
                <IconLinkSmall />
              </span>
              <span className="ctx-label">Copy link address</span>
              <span className="ctx-count">{links.length}</span>
              <span className="ctx-chevron">{openLinks ? <IconChevron /> : <IconChevronRight />}</span>
            </ContextMenu.Item>
          )}
          {links.length > 1 && openLinks && (
            <ContextMenu.Group className="ctx-dests ctx-links" aria-label="Links in this clip">
              {links.slice(0, MENU_LINKS).map((link, index) => (
                <ContextMenu.Item
                  key={link.href}
                  ref={index === 0 ? firstLinkRef : undefined}
                  className="ctx-item ctx-link"
                  title={link.href}
                  onSelect={() => onCopyLink(link.href, shortHref(link.href))}
                >
                  <span className="ctx-link-name">{link.text}</span>
                  <span className="ctx-link-href">{shortHref(link.href)}</span>
                </ContextMenu.Item>
              ))}
              <ContextMenu.Separator className="ctx-sep" />
              <ContextMenu.Item className="ctx-item" onSelect={() => onCopyLink(allLinksText(links), `${links.length} links, one per line`)}>
                <span className="ctx-label">{links.length > MENU_LINKS ? `Copy all links (${links.length})` : 'Copy all links'}</span>
              </ContextMenu.Item>
            </ContextMenu.Group>
          )}
          {canSave && item('save', 'Export', <IconDownload />, onSaveAs)}
          {item('delete', 'Delete', <IconTrash />, onDelete, SHORTCUTS.delete, true)}
          {canOpen && <ContextMenu.Separator className="ctx-sep" />}
          {canOpen && item('open', 'Open in default app', <IconOpen />, onOpenDefault, SHORTCUTS.openDefault)}
          {item('info', 'Clip info', <IconInfo />, onInfo, SHORTCUTS.info)}
          <ContextMenu.Separator className="ctx-sep" />
          <ContextMenu.Item
            ref={moveRef}
            className="ctx-item"
            data-move="toggle"
            aria-haspopup="true"
            aria-expanded={openDests}
            onSelect={(event) => event.preventDefault()}
            onClick={(event) => {
              event.preventDefault()
              const next = !openDests
              setOpenDests(next)
              if (next) setOpenLinks(false)
            }}
            onKeyDown={(event) => {
              if (event.key !== 'ArrowRight' && event.key !== 'Enter') return
              event.preventDefault()
              openSection(true)
            }}
          >
            <span className="ctx-icon">
              <IconFolder />
            </span>
            <span className="ctx-label">Move to tab</span>
            <Keycaps combo={SHORTCUTS.moveTab} />
            <span className="ctx-chevron">{openDests ? <IconChevron /> : <IconChevronRight />}</span>
          </ContextMenu.Item>
          {openDests && (
            <ContextMenu.RadioGroup
              className="ctx-dests"
              aria-label="Move clip to tab"
              value={currentKey}
              onValueChange={(key) => {
                const target = targets.find((row) => tabKey(row.id) === key)
                if (target) onMove(target.id)
              }}
            >
              {targets.map((target, index) => {
                const key = tabKey(target.id)
                const current = key === currentKey
                return (
                  <ContextMenu.RadioItem
                    key={key}
                    ref={index === 0 ? firstDestRef : undefined}
                    value={key}
                    className="ctx-item"
                  >
                    <span className="ctx-icon">{current ? <IconCheck /> : null}</span>
                    <span className="ctx-label">{target.label}</span>
                  </ContextMenu.RadioItem>
                )
              })}
            </ContextMenu.RadioGroup>
          )}
        </ContextMenu.Content>
      </ContextMenu.Portal>
    </ContextMenu.Root>
  )
}
