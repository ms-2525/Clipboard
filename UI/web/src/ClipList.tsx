import { forwardRef, useCallback, useEffect, useImperativeHandle, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from 'react'
import clsx from 'clsx'
import { useVirtualizer } from '@tanstack/react-virtual'
import type { ClipBody, ClipItem, ItemPreview } from './host'
import { formatStamp, dateBucket, type TimeFormat } from './format'
import { IconEmptyStack, IconImage, IconPin } from './icons'
import { isRich, isClipped, loadBody, loadPreview, overflowTitle, clearTitle, RowBody, pathsOf } from './rich'
import { isTableText, tableShape } from './tsvTable'

/**
 * Exact line / grid totals after the character count, in orange — shown ONLY while the row
 * body is cut off, i.e. there is more to see in the editor. Non-truncated rows read their own
 * text (exact); truncated rows read the cached preview head (exact totals, no full body).
 */
function FooterCounts({ clip, getItemPreview }: { clip: ClipItem; getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null> }) {
  const selfRef = useRef<HTMLSpanElement>(null)
  const [clipped, setClipped] = useState(false)
  useLayoutEffect(() => {
    const body = selfRef.current?.closest('.row-content')?.querySelector<HTMLElement>('.row-body')
    if (!body) return
    // The body swaps plain → rich and re-wraps on window resize: re-measure whenever it changes size.
    const check = () => {
      const text = body.querySelector<HTMLElement>('.row-text')
      setClipped(!!text && isClipped(text))
    }
    check()
    const observer = new ResizeObserver(check)
    observer.observe(body)
    return () => observer.disconnect()
  }, [clip.id])
  return <span ref={selfRef}>{clipped && <FooterTotals clip={clip} getItemPreview={getItemPreview} />}</span>
}

function FooterTotals({ clip, getItemPreview }: { clip: ClipItem; getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null> }) {
  const [head, setHead] = useState<ItemPreview | null>(null)
  const truncated = clip.truncated && !clip.hasImage && clip.kind !== 'files' && !!clip.text
  useEffect(() => {
    if (!truncated || !getItemPreview) return
    let alive = true
    loadPreview(clip.id, getItemPreview, 50)
      .then((preview) => {
        if (alive && preview) setHead(preview)
      })
      .catch(() => {})
    return () => {
      alive = false
    }
  }, [clip.id, truncated, getItemPreview])
  if (clip.hasImage || clip.kind === 'files' || !clip.text) return null
  if (!clip.truncated) {
    const text = clip.text ?? ''
    if (!text) return null
    if (isTableText(text)) {
      const { rows, cols } = tableShape(text)
      if (rows <= 1) return null
      return (
        <span className="prov-count-strong">
          {' '}· {rows.toLocaleString()} rows × {cols.toLocaleString()} columns
        </span>
      )
    }
    const { rows } = tableShape(text)
    if (rows <= 1) return null
    return (
      <span className="prov-count-strong">
        {' '}· {rows.toLocaleString()} {rows === 1 ? 'line' : 'lines'}
      </span>
    )
  }
  if (!getItemPreview || !head) return null
  if (head.totalCols > 1 && isTableText(head.text ?? '')) {
    if (head.totalRows <= 1) return null
    return (
      <span className="prov-count-strong">
        {' '}· {head.totalRows.toLocaleString()} rows × {head.totalCols.toLocaleString()} columns
      </span>
    )
  }
  if (head.totalRows <= 1) return null
  return (
    <span className="prov-count-strong">
      {' '}· {head.totalRows.toLocaleString()} {head.totalRows === 1 ? 'line' : 'lines'}
    </span>
  )
}

const imageCache = new Map<number, string | null>()
const IMAGE_MAX = 50

/** Same FIFO cap as the body cache: scrolling history must not pin every full image. */
const cacheImage = (id: number, url: string | null) => {
  if (imageCache.size >= IMAGE_MAX) imageCache.delete(imageCache.keys().next().value!)
  imageCache.set(id, url)
}

const compact = (value: number) =>
  value >= 1000 ? `${(value / 1000).toFixed(value >= 10000 ? 0 : 1).replace(/\.0$/, '')}k` : String(value)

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
  /** Full-resolution image; falls back to the thumbnail when the host predates it. */
  getImage?: (id: number) => Promise<string | null>
  getItem: (id: number) => Promise<ClipBody | null>
  /** Power Query head for large rows: exact totals without the full body. */
  getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null>
  emptyTitle: string
  emptySub: string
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
  /** The window just appeared: hand the keyboard to the selected row so arrows work immediately. */
  focusSelected: () => void
}

/** Image rows show the picture only; the OCR text lives in the F2 editor, not the row. */
/** Natural-size cap: the frame hugs the fitted picture (see onLoad below). */
const IMG_FIT_H = 260

function FullImage({
  id,
  title,
  getImage,
  getThumb,
  onSizeChange,
}: {
  id: number
  title: string
  getImage?: (id: number) => Promise<string | null>
  getThumb: (id: number) => Promise<string | null>
  /** The picture arrived after measure: the row must be re-measured or it overflows. */
  onSizeChange?: () => void
}) {
  const [src, setSrc] = useState<string | null>(() => imageCache.get(id) ?? null)
  /** Explicit fitted size: max-width/max-height alone would clamp one axis and leave
      the border wrapping empty letterbox space instead of the picture. */
  const [fit, setFit] = useState<{ w: number; h: number } | null>(null)

  useEffect(() => {
    if (imageCache.has(id)) {
      setSrc(imageCache.get(id) ?? null)
      return
    }
    let alive = true
    const load = getImage ?? getThumb
    load(id)
      .then((url) => {
        // A host without full images answers null: fall back to the thumbnail once.
        if (!url && getImage) return getThumb(id)
        return url
      })
      .then((url) => {
        cacheImage(id, url)
        if (alive) setSrc(url)
      })
      .catch(() => {
        cacheImage(id, null)
      })
    return () => {
      alive = false
    }
  }, [id, getImage, getThumb])

  if (!src) {
    return (
      <div className="img-empty" aria-hidden="true">
        <IconImage size={22} />
      </div>
    )
  }
  return (
    <img
      className="img-full"
      src={src}
      alt=""
      data-full={title}
      onMouseEnter={overflowTitle}
      onMouseLeave={clearTitle}
      draggable={false}
      style={fit ? { width: fit.w, height: fit.h } : undefined}
      onLoad={(event) => {
        const el = event.currentTarget
        if (el.naturalWidth > 0 && el.naturalHeight > 0) {
          const maxW = el.parentElement?.clientWidth || el.naturalWidth
          const scale = Math.min(1, maxW / el.naturalWidth, IMG_FIT_H / el.naturalHeight)
          setFit({ w: Math.max(1, Math.round(el.naturalWidth * scale)), h: Math.max(1, Math.round(el.naturalHeight * scale)) })
        }
        onSizeChange?.()
      }}
    />
  )
}

export const ClipList = forwardRef<ClipListHandle, Props>(function ClipList(
  { clips, selectedId, selectedIds, timeFormat, hidePins, showGroups, onSelect, onCopy, onContextMenu, onTag, getThumb, getImage, getItem, getItemPreview, emptyTitle, emptySub, highlight, maxLines },
  ref,
) {
  const scrollRef = useRef<HTMLDivElement>(null)
  const wrapRef = useRef<HTMLDivElement>(null)
  const rowEls = useRef(new Map<number, HTMLDivElement | null>())
  const vitemEls = useRef(new Map<number, HTMLDivElement | null>())
  const hadFocus = useRef(false)
  const anchor = useRef<{ id: number; offset: number } | null>(null)
  const previous = useRef<{ first: number | null; length: number }>({ first: null, length: 0 })
  const dataMoved = useRef(false)

  const virt = useVirtualizer({
    count: clips.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => 84,
    overscan: 4,
    getItemKey: (i) => clips[i].id,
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
    // change must.
    if (dataMoved.current) {
      dataMoved.current = false
      return
    }
    const idx = clips.findIndex((clip) => clip.id === selectedId)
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
  useEffect(() => {
    const clip = clips.find((entry) => entry.id === selectedId)
    if (clip && isRich(clip)) void loadBody(clip.id, getItem)
  }, [clips, selectedId, getItem])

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
              const selected = clip.id === selectedId || (selectedIds?.includes(clip.id) ?? false)
              const tags = clip.tags
              const richOnly = clip.hasRtf && !clip.hasHtml
              // The row's tag slot keeps the 2-chip ceiling; the RTF marker takes one slot.
              const shownTags = tags.slice(0, richOnly ? 1 : 2)
              const hiddenTags = tags.length - shownTags.length
              const extra = clip.truncated ? Math.max(0, clip.remainingChars) : 0
              // Exact stored characters, sync and free: the list preview plus what it cut.
              // Line / grid totals ride beside it in orange (FooterCounts); no top banner.
              const totalChars = (clip.text?.length ?? 0) + extra
              const showChars = clip.kind !== 'files' && !clip.hasImage && clip.text != null
              // File rows show a full `linesCap` paths; the overflow count lives in the footer.
              const linesCap = Math.min(20, Math.max(1, Math.round(maxLines ?? 10)))
              const filePaths = clip.kind === 'files' && clip.text ? pathsOf(clip.text) : []
              const hiddenFiles = Math.max(0, filePaths.length - linesCap)
              const bucket = buckets[v.index]
              const showSep = !!showGroups && !!bucket && (v.index === 0 || buckets[v.index - 1] !== bucket)
              return (
                <div
                  key={v.key}
                  data-index={v.index}
                  data-id={clip.id}
                  ref={(el) => {
                    vitemEls.current.set(clip.id, el)
                    if (el) virt.measureElement(el)
                  }}
                  className="vitem"
                  style={{ transform: `translateY(${Math.round(v.start)}px)` }}
                >
                  {showSep && (
                    <div className="date-sep" aria-hidden="true">
                      <span className="date-sep-line" />
                      <span className="date-sep-label">{bucket}</span>
                      <span className="date-sep-count">{bucketCounts.get(bucket) ?? 0}</span>
                      <span className="date-sep-line" />
                    </div>
                  )}
                  <div
                    ref={(el) => {
                      rowEls.current.set(clip.id, el)
                    }}
                    role="option"
                    data-index={v.index}
                    data-id={clip.id}
                    aria-selected={selected}
                    aria-posinset={v.index + 1}
                    aria-setsize={clips.length}
                    tabIndex={clip.id === tabbableId ? 0 : -1}
                    className={clsx('row vrow', selected && 'selected', v.index % 2 === 1 && 'alt')}
                    onClick={() => onSelect(clip.id)}
                    // Focusing the row that is already the cursor is a no-op: without this,
                    // the focus-follows-selection effect would collapse a Shift+Up/Down range.
                    onFocus={() => { if (clip.id !== selectedId) onSelect(clip.id) }}
                    onDoubleClick={() => onCopy(clip)}
                    onContextMenu={(event) => {
                      event.preventDefault()
                      onSelect(clip.id)
                      onContextMenu(clip, event.clientX, event.clientY)
                    }}
                  >
                  <div className="row-index">{String(v.index + 1).padStart(2, '0')}</div>
                  <div className="row-content">
                    <div className="row-body">
                      {clip.hasImage ? (
                        <FullImage
                          key={clip.id}
                          id={clip.id}
                          title={clip.title || 'Image'}
                          getImage={getImage}
                          getThumb={getThumb}
                          onSizeChange={() => {
                            const v = vitemEls.current.get(clip.id)
                            if (v) virt.measureElement(v)
                          }}
                        />
                      ) : (
                        <RowBody clip={clip} getItem={getItem} getItemPreview={getItemPreview} highlight={highlight} maxLines={maxLines} />
                      )}
                    </div>
                    <div className="row-prov">
                      <span className="prov-what">
                        {clip.pinned && !hidePins && (
                          <span className="pin" title="Pinned">
                            <IconPin />
                          </span>
                        )}
                        <span className="prov-app">{clip.app}</span> · {clip.title}
                      </span>
                      {showChars && (
                        <span
                          className="prov-count"
                          title={`${totalChars.toLocaleString()} characters stored — paste pastes everything`}
                        >
                          {totalChars.toLocaleString()} chars
                          <FooterCounts clip={clip} getItemPreview={getItemPreview} />
                        </span>
                      )}
                      {richOnly && (
                        <span className="chip" title="Rich text (RTF) — the list shows its plain text">
                          Rich text
                        </span>
                      )}
                      {shownTags.map((id) => (
                        <button
                          key={id}
                          type="button"
                          className="chip tag"
                          tabIndex={-1}
                          title={`Filter the list by ${id}`}
                          onMouseDown={(event) => event.preventDefault()}
                          onClick={(event) => {
                            event.stopPropagation()
                            onTag(id)
                          }}
                        >
                          {id}
                        </button>
                      ))}
                      {hiddenTags > 0 && (
                        <span className="chip" title={`${hiddenTags} more ${hiddenTags === 1 ? 'tag' : 'tags'}: ${tags.slice(shownTags.length).join(', ')}`}>
                          +{hiddenTags}
                          <span className="chip-unit"> {hiddenTags === 1 ? 'tag' : 'tags'}</span>
                        </span>
                      )}
                      {hiddenFiles > 0 && (
                        <span className="chip" title={`${hiddenFiles} more ${hiddenFiles === 1 ? 'file' : 'files'}: ${filePaths.slice(linesCap).join('\n')}`}>
                          +{hiddenFiles}
                          <span className="chip-unit"> {hiddenFiles === 1 ? 'file' : 'files'}</span>
                        </span>
                      )}
                      {extra > 0 &&
                        // Truncated with exact footer totals above: no chip. No bridge (old host):
                        // fall back to the old estimate chip, lies and all.
                        !getItemPreview && (
                          <span
                            className="chip facts-chip"
                            title={`${clip.remainingChars.toLocaleString()} more characters`}
                          >
                            +{compact(extra)}
                            <span className="chip-unit"> chars</span>
                          </span>
                        )}
                      <span className="prov-time">{formatStamp(clip.time, timeFormat)}</span>
                    </div>
                  </div>
                  </div>
                </div>
              )
            })}
          </div>
        )}
      </div>
    </div>
  )
})
