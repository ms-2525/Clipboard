import { forwardRef, useCallback, useEffect, useImperativeHandle, useLayoutEffect, useMemo, useRef, type CSSProperties, type ReactNode } from 'react'
import { useVirtualizer } from '@tanstack/react-virtual'
import type { ClipBody, ClipItem, ItemPreview } from './host'
import { dateBucket, type TimeFormat } from './format'
import { IconEmptyStack } from './icons'
import { clampLines, loadRow, previewFetchRow, rowFetches, warmNeighbors } from './rich'
import { ClipItemView, type RowContext } from './ClipRow'

interface Props {
  clips: ClipItem[]
  selectedId: number | null
  /** Shift+Up/Down range; the cursor (selectedId) is always one of these when non-empty. */
  selectedIds?: number[]
  timeFormat: TimeFormat
  /** The Pinned tab: every row there is pinned, so the per-row glyph is noise. */
  hidePins: boolean
  /** Inbox + Images only: visual bucket dividers, never in custom/Pinned tabs. */
  showGroups?: boolean
  onSelect: (id: number) => void
  onCopy: (clip: ClipItem) => void
  onContextMenu: (clip: ClipItem, x: number, y: number) => void
  onTag: (id: string) => void
  getThumb: (id: number) => Promise<string | null>
  /** Unused by rows (they show the stored thumbnail); kept so the page can hand one bridge to list and editor. */
  getImage?: (id: number) => Promise<string | null>
  getItem: (id: number) => Promise<ClipBody | null>
  /** Power Query head for large rows: exact totals without the full body. */
  getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null>
  emptyTitle: string
  emptySub: ReactNode
  /** Plain query words (no `tag:` filter): what plain row text highlights. */
  highlight?: string[]
  /** Row preview lines (1..20): every non-image row clamps to this many wrapped lines. */
  maxLines?: number
}

/** PageUp/PageDown must move by what is actually on screen, which only the list knows. */
export interface ClipListHandle {
  pageBy: (direction: 1 | -1) => void
  /** Section jumps put their first row at the top of the viewport, not wherever minimal scroll lands. */
  revealTop: (id: number) => void
  reveal: (id: number) => void
  /** The window just appeared: hand the keyboard to the selected row so arrows work immediately. */
  focusSelected: () => void
}

export const ClipList = forwardRef<ClipListHandle, Props>(function ClipList(
  { clips, selectedId, selectedIds, timeFormat, hidePins, showGroups, onSelect, onCopy, onContextMenu, onTag, getThumb, getItem, getItemPreview, emptyTitle, emptySub, highlight, maxLines },
  ref,
) {
  const scrollRef = useRef<HTMLDivElement>(null)
  const wrapRef = useRef<HTMLDivElement>(null)
  const rowEls = useRef(new Map<number, HTMLDivElement | null>())
  const hadFocus = useRef(false)
  const anchor = useRef<{ id: number; offset: number } | null>(null)
  const previous = useRef<{ first: number | null; length: number }>({ first: null, length: 0 })
  const dataMoved = useRef(false)

  const virt = useVirtualizer({
    count: clips.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => 84,
    // Rich rows are tall (~244 px tables): 4 rows of overscan built ~3x the visible rows on every tab switch; 2 keeps a buffer at half the work.
    overscan: 2,
    // Stable per clips array: a new closure each render made the virtualizer re-measure every row on every arrow press.
    getItemKey: useCallback((i: number) => clips[i].id, [clips]),
  })

  // Live capture: remember which row is at the top of the viewport, so a prepend can be
  // absorbed without moving what the user is reading.
  const rememberAnchor = () => {
    const el = scrollRef.current
    const top = virt.getVirtualItems()[0]
    if (!el || !top) return
    const clip = clips[top.index]
    if (clip) anchor.current = { id: clip.id, offset: top.start - el.scrollTop }
  }

  useLayoutEffect(() => {
    const el = scrollRef.current
    const before = previous.current
    const first = clips[0]?.id ?? null
    previous.current = { first, length: clips.length }
    const singlePrepend = before.first != null && clips.length === before.length + 1 && clips[1]?.id === before.first
    // A re-copied row moves from somewhere in the list to index 0 without changing the count.
    const reordered =
      before.first != null &&
      clips.length === before.length &&
      clips[0]?.id !== before.first &&
      clips[1]?.id === before.first
    dataMoved.current = singlePrepend || reordered
    if (!el || !(singlePrepend || reordered) || el.scrollTop <= 8) return
    const saved = anchor.current
    if (!saved) return
    // The anchor itself is the row that moved to the top; leave the viewport where it is.
    if (saved.id === clips[0]?.id) return
    const index = clips.findIndex((clip) => clip.id === saved.id)
    if (index < 0) return
    const target = virt.getOffsetForIndex(index, 'start')
    // saved.offset is the anchor's top relative to the viewport top (negative when it starts
    // above it); keep that same visual position after the new row pushes it down.
    if (!target) return
    const place = () => {
      el.scrollTop = target[0] - saved.offset
    }
    place()
    // The new row is measured after this commit; re-apply once the sizes have settled.
    const frame = requestAnimationFrame(place)
    return () => cancelAnimationFrame(frame)
  }, [clips, virt])

  useEffect(() => {
    if (selectedId == null) return
    // A capture (prepend or reorder) must not drag the list to the selection; a filter or tab
    // change must. The exception is a selected row that the capture itself moved out of view
    // (a pasted/re-copied row jumps to the top while selected): leave that selection off-screen
    // and the next hotkey opens with nothing highlighted.
    const idx = clips.findIndex((clip) => clip.id === selectedId)
    if (dataMoved.current) {
      dataMoved.current = false
      if (idx >= 0 && virt.getVirtualItems().some((entry) => entry.index === idx)) return
    }
    if (idx < 0) return
    const viewport = scrollRef.current?.clientHeight ?? 0
    const offset = virt.scrollOffset ?? 0
    const item = virt.getVirtualItems().find((entry) => entry.index === idx)
    if (item && viewport > 0) {
      // A row taller than the viewport can never be fully shown; show its beginning, not its end.
      if (item.size > viewport) {
        virt.scrollToIndex(idx, { align: 'start' })
        return
      }
      // Moving inside what is already on screen must not move the list.
      if (item.start >= offset && item.end <= offset + viewport) return
    }
    virt.scrollToIndex(idx, { align: 'auto' })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedId, clips])

  // The selected row is fetched even before the virtualizer measures it, so selection never
  // shows a plain preview that an on-screen row would already have replaced.
  // Neighbors pre-warm in one idle slot so arrows hit cache; holding Down cancels
  // the previous slot and only the resting position warms.
  useEffect(() => {
    const idx = clips.findIndex((entry) => entry.id === selectedId)
    if (idx < 0) return
    const clip = clips[idx]
    // Preview-head rows wait for their mounted RowBody's rest debounce; only rich bodies load eagerly.
    if (clip && rowFetches(clip, !!getItemPreview) && !previewFetchRow(clip, !!getItemPreview))
      void loadRow(clip, clampLines(maxLines), getItem, getItemPreview)
    return warmNeighbors(clips, idx, clampLines(maxLines), getItem, getItemPreview)
  }, [clips, selectedId, getItem, getItemPreview, maxLines])

  // hadFocus = "the focused element is inside the list". Read from focusin rather than
  // focusout: a virtualized row can unmount and drop focus to <body> with a null
  // relatedTarget, and that is exactly when the next selected row must take focus back.
  useEffect(() => {
    const onFocusIn = (event: FocusEvent) => {
      hadFocus.current = !!wrapRef.current?.contains(event.target as Node)
    }
    document.addEventListener('focusin', onFocusIn)
    return () => document.removeEventListener('focusin', onFocusIn)
  }, [])

  // Focus and selection are the same thing: a row that is highlighted but not focused cannot be
  // pasted with the keyboard without guessing. Retry while the virtualizer mounts the row.
  const focusRow = useCallback((id: number) => {
    const existing = rowEls.current.get(id)
    if (existing) {
      existing.focus({ preventScroll: true })
      return () => {}
    }
    let frame = 0
    let tries = 0
    const step = () => {
      const el = rowEls.current.get(id)
      if (el) {
        el.focus({ preventScroll: true })
        return
      }
      if (tries++ < 8) frame = requestAnimationFrame(step)
    }
    frame = requestAnimationFrame(step)
    return () => cancelAnimationFrame(frame)
  }, [])

  // Focus and selection are the same thing: the row that is highlighted is the row
  // that owns focus, so a keyboard user can never hit Enter on a clip they cannot see.
  useEffect(() => {
    if (!hadFocus.current || selectedId == null) return
    return focusRow(selectedId)
  }, [selectedId, clips, focusRow])

  useImperativeHandle(
    ref,
    () => ({
      pageBy: (direction) => {
        if (clips.length === 0) return
        // The span is the measured rows actually on screen (overscan excluded), not a fixed count.
        const viewport = scrollRef.current?.clientHeight ?? 0
        const top = virt.scrollOffset ?? 0
        const shown = virt.getVirtualItems().filter((entry) => entry.end > top && entry.start < top + viewport)
        const span = shown.length > 1 ? Math.max(1, shown[shown.length - 1].index - shown[0].index) : 1
        const index = clips.findIndex((clip) => clip.id === selectedId)
        const from = index < 0 ? 0 : index
        const next = Math.max(0, Math.min(clips.length - 1, from + direction * span))
        onSelect(clips[next].id)
      },
      revealTop: (id) => {
        const index = clips.findIndex((clip) => clip.id === id)
        if (index >= 0) virt.scrollToIndex(index, { align: 'start' })
      },
      reveal: (id) => {
        const index = clips.findIndex((clip) => clip.id === id)
        if (index >= 0) virt.scrollToIndex(index, { align: 'auto' })
      },
      focusSelected: () => {
        if (selectedId == null) return
        focusRow(selectedId)
      },
    }),
    [clips, selectedId, onSelect, virt, focusRow],
  )

  const selectedIndex = clips.findIndex((clip) => clip.id === selectedId)
  const tabbableId = selectedIndex >= 0 ? selectedId : clips[0]?.id ?? null

  // Visual bucket dividers only (Inbox + Images): same order, arrows never land on them.
  const buckets = useMemo(() => clips.map((clip) => dateBucket(clip.time)), [clips])
  const bucketCounts = useMemo(() => {
    const counts = new Map<string, number>()
    for (const bucket of buckets) counts.set(bucket, (counts.get(bucket) ?? 0) + 1)
    return counts
  }, [buckets])

  // Rows read everything that is not selection from one stable context: an arrow press re-renders
  // only the rows whose `selected` / `cursor` flag flipped (the callbacks below never change identity).
  const latest = useRef({ onSelect, onCopy, onContextMenu, onTag, getThumb, getItem, getItemPreview })
  latest.current = { onSelect, onCopy, onContextMenu, onTag, getThumb, getItem, getItemPreview }
  const hasPreview = !!getItemPreview
  const stable = useMemo(
    () => ({
      rowEls: rowEls.current,
      measure: virt.measureElement,
      onSelect: (id: number) => latest.current.onSelect(id),
      onCopy: (clip: ClipItem) => latest.current.onCopy(clip),
      onContextMenu: (clip: ClipItem, x: number, y: number) => latest.current.onContextMenu(clip, x, y),
      onTag: (id: string) => latest.current.onTag(id),
      getThumb: (id: number) => latest.current.getThumb(id),
      getItem: (id: number): Promise<ClipBody | null> => latest.current.getItem(id),
      getItemPreview: hasPreview ? (id: number, rows?: number) => latest.current.getItemPreview!(id, rows) : undefined,
    }),
    [virt, hasPreview],
  )
  // The page may hand a fresh array every render; the row only cares about the words.
  const wordsKey = highlight?.join('') ?? ''
  const words = useMemo(() => (wordsKey ? wordsKey.split('') : undefined), [wordsKey])
  const ctx = useMemo<RowContext>(
    () => ({ ...stable, hidePins, timeFormat, highlight: words, maxLines }),
    [stable, hidePins, timeFormat, words, maxLines],
  )
  const picked = useMemo(() => new Set(selectedIds ?? []), [selectedIds])

  return (
    <div className="list-wrap" ref={wrapRef}>
      <div
        className="list"
        ref={scrollRef}
        onScroll={rememberAnchor}
        role="listbox"
        aria-label="Clipboard history"
        // Numbers are zero-padded to 2 and grow with the list; the column follows, so a 1-clip list
        // does not spend 31 px on an empty index gutter.
        style={{ '--idx-digits': Math.max(2, String(clips.length).length) } as CSSProperties}
      >
        {clips.length === 0 ? (
          <div className="empty">
            <div className="empty-inner">
              <span className="empty-art" aria-hidden="true">
                <IconEmptyStack />
              </span>
              <div className="empty-title">{emptyTitle}</div>
              <div className="empty-sub">{emptySub}</div>
            </div>
          </div>
        ) : (
          <div style={{ height: virt.getTotalSize(), position: 'relative' }}>
            {virt.getVirtualItems().map((v) => {
              const clip = clips[v.index]
              const bucket = buckets[v.index]
              const showSep = !!showGroups && !!bucket && (v.index === 0 || buckets[v.index - 1] !== bucket)
              return (
                <ClipItemView
                  key={v.key}
                  clip={clip}
                  index={v.index}
                  start={v.start}
                  count={clips.length}
                  selected={clip.id === selectedId || picked.has(clip.id)}
                  cursor={clip.id === selectedId}
                  tabbable={clip.id === tabbableId}
                  sepLabel={showSep ? bucket : null}
                  sepCount={showSep ? bucketCounts.get(bucket) ?? 0 : 0}
                  ctx={ctx}
                />
              )
            })}
          </div>
        )}
      </div>
    </div>
  )
})
