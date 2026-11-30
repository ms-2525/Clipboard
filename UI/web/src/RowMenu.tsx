import { useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import * as ContextMenu from '@radix-ui/react-context-menu'
import type { ClipItem } from './host'
import type { MoveTarget } from './MoveToTab'
import {
  IconCheck,
  IconChevron,
  IconChevronRight,
  IconCopy,
  IconDownload,
  IconEdit,
  IconFolder,
  IconInfo,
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
  onEdit: () => void
  onCopy: () => void
  onSaveAs: () => void
  onDelete: () => void
  onOpenDefault: () => void
  onInfo: () => void
  onMove: (tabId: number | null) => void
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
  onEdit,
  onCopy,
  onSaveAs,
  onDelete,
  onOpenDefault,
  onInfo,
  onMove,
  onClose,
}: Props) {
  const triggerRef = useRef<HTMLSpanElement>(null)
  const contentRef = useRef<HTMLDivElement>(null)
  const moveRef = useRef<HTMLDivElement>(null)
  const firstDestRef = useRef<HTMLDivElement>(null)
  const [openDests, setOpenDests] = useState(false)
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
  }, [x, y, openDests, offset.dx, offset.dy, settled])

  const openSection = (moveFocus: boolean) => {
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
      {hint ? <span className="keycap">{hint}</span> : null}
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
          {item('edit', 'Edit', <IconEdit />, onEdit, 'F2')}
          {item('copy', 'Copy', <IconCopy />, onCopy)}
          {canSave && item('save', 'Export', <IconDownload />, onSaveAs)}
          {item('delete', 'Delete', <IconTrash />, onDelete, 'Del', true)}
          {canOpen && <ContextMenu.Separator className="ctx-sep" />}
          {canOpen && item('open', 'Open in default app', <IconOpen />, onOpenDefault, 'Ctrl O')}
          {item('info', 'Clip info', <IconInfo />, onInfo, 'Ctrl I')}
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
              setOpenDests((open) => !open)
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
