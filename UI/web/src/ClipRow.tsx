import { memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import clsx from 'clsx'
import type { ClipBody, ClipItem, ItemPreview } from './host'
import { formatStamp, type TimeFormat } from './format'
import { IconImage, IconPin } from './icons'
import { clearTitle, isClipped, loadPreview, overflowTitle, pathsOf, RowBody } from './rich'
import { isTableText, tableShape } from './tsvTable'
import { ByteLru, strBytes } from './lru'
import { LinkChip } from './RowLinks'

type GetPreview = (id: number, maxRows?: number) => Promise<ItemPreview | null>

/**
 * Exact line / grid totals after the character count, in orange — shown ONLY while the row
 * body is cut off, i.e. there is more to see in the editor. Non-truncated rows read their own
 * text (exact); truncated rows read the cached preview head (exact totals, no full body).
 */
function FooterCounts({ clip, getItemPreview }: { clip: ClipItem; getItemPreview?: GetPreview }) {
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

function FooterTotals({ clip, getItemPreview }: { clip: ClipItem; getItemPreview?: GetPreview }) {
  const [head, setHead] = useState<ItemPreview | null>(null)
  const truncated = clip.truncated && !clip.hasImage && clip.kind !== 'files' && !!clip.text
  useEffect(() => {
    if (!truncated || !getItemPreview) return
    let alive = true
    loadPreview(clip.id, getItemPreview, 50)
      .then((preview) => {
        if (alive && preview) setHead(preview)
      })
      .catch(() => {}) // advisory: the row keeps its truncated-body state
    return () => {
      alive = false
    }
  }, [clip.id, truncated, getItemPreview])
  const headIsTable = useMemo(() => !!head && head.totalCols > 1 && isTableText(head.text ?? ''), [head])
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
  if (headIsTable) {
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

/** Stored thumbnails are ~96px PNGs (a few KB): a 1,000-photo history fits; the budget is bytes, not count. */
const thumbCache = new ByteLru<number, string | null>(32 << 20, (url) => strBytes(url) + 64)
/** Fast scrolling remounts a row before its thumbnail reply arrives: share the one bridge request per clip. */
const thumbInflight = new Map<number, Promise<string | null>>()

const compact = (value: number) =>
  value >= 1000 ? `${(value / 1000).toFixed(value >= 10000 ? 0 : 1).replace(/\.0$/, '')}k` : String(value)

/** Natural-size cap: the frame hugs the fitted picture (see onLoad below). */
const IMG_FIT_H = 260

/**
 * Image rows show the stored thumbnail, never the full picture: the full-resolution PNG is
 * megabytes of base64 per row and belongs to the F2 editor. The OCR text lives in the editor too.
 */
function RowImage({ id, title, getThumb, onSizeChange }: { id: number; title: string; getThumb: (id: number) => Promise<string | null>; onSizeChange: () => void }) {
  const [src, setSrc] = useState<string | null>(() => thumbCache.get(id) ?? null)
  /** Explicit fitted size: max-width/max-height alone would clamp one axis and leave
      the border wrapping empty letterbox space instead of the picture. */
  const [fit, setFit] = useState<{ w: number; h: number } | null>(null)

  useEffect(() => {
    const cached = thumbCache.get(id)
    if (cached !== undefined) {
      setSrc(cached)
      return
    }
    let alive = true
    // Debounce: a fast PageDown/scroll through Images must not queue a preview decode for every row
    // it passes; only rows that rest on screen ask for their picture. 160 ms outlasts a PageDown step.
    const timer = window.setTimeout(() => {
      if (!alive) return
      let request = thumbInflight.get(id)
      if (!request) {
        request = getThumb(id)
          .then((url) => {
            // No answer yet (a just-captured image still being written) is not an answer: ask again next mount.
            if (url) thumbCache.set(id, url)
            return url
          })
          .finally(() => thumbInflight.delete(id))
        thumbInflight.set(id, request)
      }
      request
        .then((url) => {
          if (alive) setSrc(url)
        })
        .catch(() => {}) // advisory: the placeholder stays until the next mount
    }, 160)
    return () => {
      alive = false
      window.clearTimeout(timer)
    }
  }, [id, getThumb])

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
      decoding="async"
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
        onSizeChange()
      }}
    />
  )
}

/**
 * Everything a row needs that does not change with the selection. ClipList builds it once per
 * settings change with stable callbacks, so an arrow press re-renders only the two rows whose
 * `selected` / `cursor` flag flipped.
 */
export interface RowContext {
  hidePins: boolean
  timeFormat: TimeFormat
  highlight?: string[]
  maxLines?: number
  rowEls: Map<number, HTMLDivElement | null>
  measure: (el: HTMLElement | null) => void
  onSelect: (id: number) => void
  onCopy: (clip: ClipItem) => void
  onContextMenu: (clip: ClipItem, x: number, y: number) => void
  onTag: (id: string) => void
  getThumb: (id: number) => Promise<string | null>
  getItem: (id: number) => Promise<ClipBody | null>
  getItemPreview?: GetPreview
}

interface RowProps {
  clip: ClipItem
  index: number
  count: number
  selected: boolean
  /** The keyboard cursor: the one row that owns focus. */
  cursor: boolean
  tabbable: boolean
  ctx: RowContext
  onSize: () => void
}

/** Render counter for the memoisation test (e2e/perf.spec.ts): one tick per row body render. */
const renderTick = () => {
  const w = window as unknown as { __clipRowRenders?: number }
  w.__clipRowRenders = (w.__clipRowRenders ?? 0) + 1
}

const ClipRow = memo(function ClipRow({ clip, index, count, selected, cursor, tabbable, ctx, onSize }: RowProps) {
  renderTick()
  const { hidePins, timeFormat, highlight, maxLines, getThumb, getItem, getItemPreview, onSelect, onCopy, onContextMenu, onTag } = ctx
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
  const setRowEl = useCallback((el: HTMLDivElement | null) => {
    ctx.rowEls.set(clip.id, el)
  }, [ctx.rowEls, clip.id])
  return (
    <div
      ref={setRowEl}
      role="option"
      data-index={index}
      data-id={clip.id}
      aria-selected={selected}
      aria-posinset={index + 1}
      aria-setsize={count}
      tabIndex={tabbable ? 0 : -1}
      className={clsx('row vrow', selected && 'selected', index % 2 === 1 && 'alt')}
      onClick={() => onSelect(clip.id)}
      // Focusing the row that is already the cursor is a no-op: without this,
      // the focus-follows-selection effect would collapse a Shift+Up/Down range.
      onFocus={() => { if (!cursor) onSelect(clip.id) }}
      onDoubleClick={() => onCopy(clip)}
      onContextMenu={(event) => {
        event.preventDefault()
        onSelect(clip.id)
        onContextMenu(clip, event.clientX, event.clientY)
      }}
    >
      <div className="row-index">{String(index + 1).padStart(2, '0')}</div>
      <div className="row-content">
        <div className="row-body">
          {clip.hasImage ? (
            <RowImage key={clip.id} id={clip.id} title={clip.title || 'Image'} getThumb={getThumb} onSizeChange={onSize} />
          ) : (
            <RowBody clip={clip} getItem={getItem} getItemPreview={getItemPreview} highlight={highlight} maxLines={maxLines} onSize={onSize} />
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
              title={`Paste always uses the whole clip (${totalChars.toLocaleString()} characters)`}
            >
              {totalChars.toLocaleString()} chars
              <FooterCounts clip={clip} getItemPreview={getItemPreview} />
            </span>
          )}
          {richOnly && (
            <span className="chip" title="Rich text: the list shows it as plain text">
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
          {clip.hasHtml && <LinkChip id={clip.id} />}
          <span className="prov-time">{formatStamp(clip.time, timeFormat)}</span>
        </div>
      </div>
    </div>
  )
})

interface ItemProps extends Omit<RowProps, 'onSize'> {
  /** Virtualizer offset of the item; the only prop that moves when an earlier row is re-measured. */
  start: number
  sepLabel: string | null
  sepCount: number
}

/** One virtualised slot: the positioned wrapper + optional date divider + the memoised row. */
export const ClipItemView = memo(function ClipItemView({ start, sepLabel, sepCount, ...row }: ItemProps) {
  const { ctx, clip, index } = row
  const elRef = useRef<HTMLDivElement | null>(null)
  // Re-runs when the index moves (live capture), so the virtualizer re-reads data-index.
  const setEl = useCallback((el: HTMLDivElement | null) => {
    elRef.current = el
    if (el) ctx.measure(el)
  }, [ctx, clip.id, index]) // eslint-disable-line react-hooks/exhaustive-deps
  const onSize = useCallback(() => {
    if (elRef.current) ctx.measure(elRef.current)
  }, [ctx])
  return (
    <div
      data-index={index}
      data-id={clip.id}
      ref={setEl}
      className="vitem"
      // Isolate one row's table layout/paint from the rest of the list: an arrow press then
      // repaints 2-3 rows, not the viewport. `content`, not `strict` — size containment would
      // collapse the slot the virtualizer measures.
      style={{ transform: `translateY(${Math.round(start)}px)`, contain: 'content' }}
    >
      {sepLabel && (
        <div className="date-sep" aria-hidden="true">
          <span className="date-sep-line" />
          <span className="date-sep-label">{sepLabel}</span>
          <span className="date-sep-count">{sepCount}</span>
          <span className="date-sep-line" />
        </div>
      )}
      <ClipRow {...row} onSize={onSize} />
    </div>
  )
})
