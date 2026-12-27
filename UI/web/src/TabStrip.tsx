import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react'
import clsx from 'clsx'
import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent, type DraggableAttributes } from '@dnd-kit/core'
import { SortableContext, arrayMove, horizontalListSortingStrategy, sortableKeyboardCoordinates, useSortable } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import * as Dialog from '@radix-ui/react-dialog'
import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import * as Tabs from '@radix-ui/react-tabs'
import { IconPlus, IconWarning } from './icons'
import { messageOf } from './host'
import { focusOnDialogClose, stopDialogEscape } from './useDialogBehaviour'
import { Keycaps, SHORTCUTS } from './shortcuts'

export interface StripTab {
  id: number | null
  label: string
  count: number
  kind: 'all' | 'pinned' | 'custom' | 'images'
}

interface Props {
  tabs: StripTab[]
  activeId: number | null
  onSelect: (id: number | null) => void
  onCreate: (name: string) => Promise<void>
  onRename: (id: number, name: string) => Promise<void>
  /** Resolves the host's deletedClips; the page reports that number, never the pre-delete count. */
  onDelete: (tab: StripTab) => Promise<number>
  /** Persists the custom-tab strip order after a drag; Pinned and the virtual tabs never move. */
  onReorder: (order: number[]) => Promise<void>
  /** True while the field, tab menu or delete confirm owns the keyboard; the window key matrix stands down. */
  onOverlayChange: (open: boolean) => void
}

type EditState = { mode: 'create' } | { mode: 'rename'; id: number }

/** Space picks a custom tab up. Enter still activates; Left/Right still change tabs until a drag exists. */
const reorderKeyboardCodes = { start: ['Space'], cancel: ['Escape'], end: ['Space', 'Enter', 'Tab'] }

function dragAria(a: DraggableAttributes) {
  return { 'aria-disabled': a['aria-disabled'], 'aria-pressed': a['aria-pressed'], 'aria-roledescription': a['aria-roledescription'], 'aria-describedby': a['aria-describedby'] }
}

interface TabButtonProps {
  tab: StripTab
  activeId: number | null
  focusId: number | null | undefined
  setFocusId: (id: number | null | undefined) => void
  activeRef: React.RefObject<HTMLButtonElement | null>
  reordering: React.RefObject<boolean>
  onRename: (tab: StripTab) => void
  onMenu: (tab: StripTab, event: React.MouseEvent) => void
  sortable?: ReturnType<typeof useSortable>
}

function TabButton({ tab, activeId, focusId, setFocusId, activeRef, reordering, onRename, onMenu, sortable }: TabButtonProps) {
  const setNodeRef = sortable?.setNodeRef
  const setRef = useCallback((node: HTMLButtonElement | null) => {
    setNodeRef?.(node)
    if (tab.id === activeId) activeRef.current = node
  }, [setNodeRef, tab.id, activeId, activeRef])
  return (
    <Tabs.Trigger
      ref={setRef}
      value={tab.id === null ? 'all' : String(tab.id)}
      className={clsx('tab', sortable?.isDragging && 'dragging', sortable?.isOver && !sortable.isDragging && 'drop-before')}
      style={sortable ? { transform: CSS.Translate.toString(sortable.transform), transition: sortable.transition } : undefined}
      {...(sortable ? dragAria(sortable.attributes) : {})}
      {...sortable?.listeners}
      // Radix leaves the tab stop on the list until something is focused; these keep one tab tabbable.
      tabIndex={(focusId === undefined ? tab.id === activeId : focusId === tab.id) ? 0 : -1}
      onFocus={() => setFocusId(tab.id)}
      onBlur={(event) => {
        if (!(event.relatedTarget as HTMLElement | null)?.closest?.('.tab')) setFocusId(undefined)
      }}
      onKeyDown={(event) => {
        sortable?.listeners?.onKeyDown?.(event)
        // While Space has a tab picked up, arrows belong to the reorder, not the roving tab stop.
        if (reordering.current && event.key.startsWith('Arrow')) event.preventDefault()
      }}
      onDoubleClick={() => onRename(tab)}
      onContextMenu={(event) => onMenu(tab, event)}
    >
      <span className="tab-label" title={tab.label}>{tab.label}</span>
      <span className="tab-count">{tab.count.toLocaleString()}</span>
    </Tabs.Trigger>
  )
}

function SortableTab(props: TabButtonProps) {
  const sortable = useSortable({ id: props.tab.id ?? 'custom', attributes: { role: 'tab', tabIndex: -1 } })
  return <TabButton {...props} sortable={sortable} />
}

/** Horizontal strip: Radix Tabs is manual, so arrows move focus and Enter activates. */
export function TabStrip({ tabs, activeId, onSelect, onCreate, onRename, onDelete, onReorder, onOverlayChange }: Props) {
  const [edit, setEdit] = useState<EditState | null>(null)
  const [value, setValue] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [menu, setMenu] = useState<{ tab: StripTab; x: number; y: number } | null>(null)
  const [confirm, setConfirm] = useState<StripTab | null>(null)
  const [confirmError, setConfirmError] = useState('')
  const [deleting, setDeleting] = useState(false)
  /** `undefined` = no tab has focus, so the active tab owns the single tab stop. */
  const [focusId, setFocusId] = useState<number | null | undefined>(undefined)
  const inputRef = useRef<HTMLInputElement>(null)
  /** The active tab, kept inside the strip when the window narrows or a tab is added. */
  const activeRef = useRef<HTMLButtonElement>(null)
  /** The scroll viewport: its overflow fade is only painted while more tabs sit to the right. */
  const scrollRef = useRef<HTMLDivElement>(null)
  /** The tab the menu was opened on; focus returns there when the confirm closes. */
  const confirmReturn = useRef<HTMLElement | null>(null)
  /** True from drag start until end/cancel, so arrows and Escape do not also reach the window key matrix. */
  const reordering = useRef(false)

  const customIds = useMemo(() => tabs.flatMap((tab) => (tab.kind === 'custom' && tab.id != null ? [tab.id] : [])), [tabs])
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 8 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates, keyboardCodes: reorderKeyboardCodes }),
  )
  useEffect(() => {
    activeRef.current?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [activeId, tabs.length])

  useEffect(() => {
    const el = scrollRef.current
    if (!el) return
    // The fade must not eat the last tab when everything already fits.
    const update = () => {
      el.dataset.overflow = el.scrollWidth - (el.scrollLeft + el.clientWidth) > 1 ? 'true' : 'false'
    }
    update()
    el.addEventListener('scroll', update, { passive: true })
    const ro = new ResizeObserver(update)
    ro.observe(el)
    return () => {
      el.removeEventListener('scroll', update)
      ro.disconnect()
    }
  }, [tabs.length])

  useEffect(
    () => onOverlayChange(edit != null || menu != null || confirm != null),
    [edit, menu, confirm, onOverlayChange],
  )

  useEffect(() => {
    if (!edit) return
    const input = inputRef.current
    if (!input) return
    input.focus()
    if (edit.mode === 'rename') input.select()
    // The field sits at the end of the scroller; bring field + error into view without moving the page.
    input.parentElement?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [edit])

  useEffect(() => {
    // While a reorder is active these keys belong to dnd-kit; the window key matrix must not see them too.
    const stop = (event: KeyboardEvent) => {
      if (!reordering.current) return
      if (event.key === 'Escape' || event.key === ' ' || event.key === 'Enter' || event.key === 'Tab' || event.key.startsWith('Arrow')) event.stopPropagation()
    }
    document.addEventListener('keydown', stop)
    return () => document.removeEventListener('keydown', stop)
  }, [])

  const beginCreate = () => {
    setError('')
    setValue('')
    setEdit({ mode: 'create' })
    setMenu(null)
  }
  const beginRename = (tab: StripTab) => {
    if (tab.kind !== 'custom' || tab.id == null) return
    setError('')
    setValue(tab.label)
    setEdit({ mode: 'rename', id: tab.id })
    setMenu(null)
  }
  const cancelEdit = () => {
    if (busy) return
    setEdit(null)
    setError('')
  }

  // Switching tabs leaves the new/rename field the same way Esc does.
  const lastActive = useRef(activeId)
  useEffect(() => {
    if (lastActive.current === activeId) return
    lastActive.current = activeId
    setEdit(null)
    setError('')
  }, [activeId])

  const submit = async () => {
    if (!edit || busy) return
    setBusy(true)
    setError('')
    try {
      if (edit.mode === 'create') await onCreate(value)
      else await onRename(edit.id, value)
      setEdit(null)
    } catch (failure) {
      // The host wrote these words for the owner; show them unchanged and keep the field open.
      setError(messageOf(failure))
      window.setTimeout(() => inputRef.current?.focus(), 0)
    } finally {
      setBusy(false)
    }
  }

  const onEditKey = (event: ReactKeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Enter') {
      event.preventDefault()
      void submit()
    } else if (event.key === 'Escape') {
      // The window key matrix would otherwise clear the search or hide the app.
      event.preventDefault()
      stopDialogEscape(event)
      cancelEdit()
    }
  }

  const openMenu = (tab: StripTab, event: React.MouseEvent) => {
    if (tab.kind !== 'custom') return
    event.preventDefault()
    event.stopPropagation()
    confirmReturn.current = event.currentTarget as HTMLElement
    setMenu({ tab, x: event.clientX, y: event.clientY })
  }

  const deleteTab = async () => {
    if (!confirm || deleting) return
    setDeleting(true)
    setConfirmError('')
    try {
      await onDelete(confirm)
      setConfirm(null)
    } catch (failure) {
      setConfirmError(messageOf(failure))
    } finally {
      setDeleting(false)
    }
  }

  const finishReorder = (event: DragEndEvent) => {
    reordering.current = false
    const overId = event.over?.id
    if (overId == null || overId === event.active.id) return
    const from = customIds.findIndex((id) => id === event.active.id)
    const to = customIds.findIndex((id) => id === overId)
    if (from < 0 || to < 0) return
    void onReorder(arrayMove(customIds, from, to))
  }

  const confirmText = confirm
    ? `Its ${confirm.count.toLocaleString()} ${confirm.count === 1 ? 'clip' : 'clips'} will be deleted, and this cannot be undone. Pinned clips are not affected.`
    : ''
  const tabButton = (tab: StripTab) => ({
    tab, activeId, focusId, setFocusId, activeRef, reordering, onRename: beginRename, onMenu: openMenu,
  })

  return (
    <>
      <Tabs.Root
        className="tabs-root"
        value={activeId === null ? 'all' : String(activeId)}
        onValueChange={(next) => onSelect(next === 'all' ? null : Number(next))}
        activationMode="manual"
      >
        <div className="tabs">
          <DndContext
            sensors={sensors}
            collisionDetection={closestCenter}
            onDragStart={() => { reordering.current = true }}
            onDragCancel={() => { reordering.current = false }}
            onDragEnd={finishReorder}
          >
            <div className="tabs-scroll" ref={scrollRef}>
              <Tabs.List className="tabs-list" aria-label="Clip tabs">
                <SortableContext items={customIds} strategy={horizontalListSortingStrategy}>
                  {tabs.map((tab) => {
                    const editing = edit?.mode === 'rename' && edit.id === tab.id
                    if (editing) {
                      return (
                        <span className="tab-edit" key={tab.id ?? 'all'}>
                          <input
                            ref={inputRef}
                            className="tab-edit-input"
                            value={value}
                            onChange={(event) => setValue(event.target.value)}
                            onKeyDown={onEditKey}
                            aria-label="Tab name"
                            aria-invalid={error ? true : undefined}
                            spellCheck={false}
                            disabled={busy}
                          />
                          {error && <span className="tab-edit-error">{error}</span>}
                        </span>
                      )
                    }
                    if (tab.kind === 'custom' && tab.id != null) {
                      return <SortableTab key={tab.id} {...tabButton(tab)} />
                    }
                    return <TabButton key={tab.id ?? 'all'} {...tabButton(tab)} />
                  })}
                  {edit?.mode === 'create' && (
                    <span className="tab-edit">
                      <input
                        ref={inputRef}
                        className="tab-edit-input"
                        value={value}
                        onChange={(event) => setValue(event.target.value)}
                        onKeyDown={onEditKey}
                        placeholder="Tab name"
                        aria-label="New tab name"
                        aria-invalid={error ? true : undefined}
                        spellCheck={false}
                        disabled={busy}
                      />
                      {error && <span className="tab-edit-error">{error}</span>}
                    </span>
                  )}
                </SortableContext>
              </Tabs.List>
            </div>
          </DndContext>
          <button type="button" className="tab-add" aria-label="New tab" title="New tab" onClick={beginCreate}>
            <IconPlus />
          </button>
        </div>
      </Tabs.Root>

      {menu && (
        <DropdownMenu.Root open onOpenChange={(open) => { if (!open) setMenu(null) }}>
          <DropdownMenu.Trigger
            aria-hidden
            tabIndex={-1}
            style={{ position: 'fixed', left: menu.x, top: menu.y, width: 0, height: 0, padding: 0, border: 0 }}
          />
          <DropdownMenu.Portal>
            <DropdownMenu.Content
              className="popover tab-menu"
              aria-label={`${menu.tab.label} tab`}
              side="bottom"
              align="start"
              loop
              onEscapeKeyDown={(event) => {
                // The window key matrix re-subscribes on close; without this the same keystroke hides the app.
                event.preventDefault()
                stopDialogEscape(event)
                setMenu(null)
              }}
              onCloseAutoFocus={(event) => {
                event.preventDefault()
                const target = confirmReturn.current
                if (target?.isConnected) target.focus()
              }}
            >
              <DropdownMenu.Item className="pop-item" onSelect={() => beginRename(menu.tab)}>
                Rename…
              </DropdownMenu.Item>
              <DropdownMenu.Item
                className="pop-item danger"
                onSelect={() => {
                  setConfirmError('')
                  setConfirm(menu.tab)
                }}
              >
                Delete tab…
              </DropdownMenu.Item>
            </DropdownMenu.Content>
          </DropdownMenu.Portal>
        </DropdownMenu.Root>
      )}

      {confirm && (
        <Dialog.Root open onOpenChange={(open) => { if (!open && !deleting) setConfirm(null) }}>
          <Dialog.Portal>
            <Dialog.Overlay className="overlay" />
            <Dialog.Content
              className="dialog confirm"
              aria-describedby="tab-delete-desc"
              aria-modal="true"
              onEscapeKeyDown={stopDialogEscape}
              onCloseAutoFocus={(event) => {
                // The context menu is gone; put focus back on the tab that opened it.
                focusOnDialogClose(event, confirmReturn, '.tab[data-state="active"]')
              }}
            >
              <div className="dialog-head">
                <span className="confirm-icon" aria-hidden="true">
                  <IconWarning />
                </span>
                <div className="grow">
                  <Dialog.Title className="t-title">
                    Delete “{confirm.label}”?
                  </Dialog.Title>
                  <Dialog.Description id="tab-delete-desc" className="t-sec">
                    {confirmText}
                  </Dialog.Description>
                  {confirmError && <div className="set-error">{confirmError}</div>}
                </div>
              </div>
              <div className="dialog-foot">
                <Dialog.Close asChild>
                  <button className="btn ghost" autoFocus disabled={deleting}>
                    Cancel <Keycaps combo={SHORTCUTS.close} />
                  </button>
                </Dialog.Close>
                <button className="btn danger" disabled={deleting} onClick={() => void deleteTab()}>
                  Delete tab
                </button>
              </div>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>
      )}
    </>
  )
}
