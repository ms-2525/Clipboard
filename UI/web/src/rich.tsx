/**
 * Rich clip bodies for the list rows.
 *
 * A row shows a few lines, so it renders only what is visible: the top rows / first columns of a
 * table (richHtml.ts cuts BEFORE parsing). The result is built once per clip and kept in a small
 * byte-bounded cache, so scrolling back never re-parses or re-sanitises anything and the full body
 * is never held. The body is fetched lazily per mounted row (see ClipList); the full table belongs
 * to the editor and info views only.
 */
import { useCallback, useEffect, useMemo, useState, useSyncExternalStore, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react'
import clsx from 'clsx'
import type { ClipBody, ClipItem, ClipLink, ItemPreview } from './host'
import { PREVIEW_COLS, previewRows, toRichHtml } from './richHtml'
import { ByteLru, strBytes } from './lru'
import { tsvPreviewHtml } from './tsvTable'

export { cfHtmlFragment } from './richHtml'

export function pathsOf(text: string): string[] {
  return text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean)
}

type GetItem = (id: number) => Promise<ClipBody | null>
type GetPreview = (id: number, maxRows?: number) => Promise<ItemPreview | null>

/** What a row paints: sanitised table / rich markup (empty = plain text), the text, whether more exists, and its links. */
export interface RowView {
  lines: number
  html: string
  /** Rendered plain head (capped for paint). */
  plain: string
  /** Tooltip text (capped to keep the LRU and DOM bounded); the row itself clamps to `lines`. */
  full: string
  cut: boolean
  /** The host's addresses behind the words (getItem); empty for plain, large and older-host rows. */
  links: ClipLink[]
}

/** Plain text kept for display / tooltip: a row clamps to <= 20 lines, so the head is all it can show. */
const PLAIN_MAX = 4000

// Preview bodies (large-table heads, image thumbs) wait out a search typing burst: every keystroke
// re-renders the hit list, and reading multi-MB rows for rows the user is about to replace competes
// with the search reply itself.
let typingUntil = 0
export function noteSearchTyping(): void {
  typingUntil = performance.now() + 250
}
export function waitForTypingPause(): Promise<void> {
  return new Promise((resolve) => {
    const check = () => {
      const left = typingUntil - performance.now()
      if (left <= 0) {
        resolve()
        return
      }
      window.setTimeout(check, left + 10)
    }
    check()
  })
}

// ---- exact-totals head cache (truncated rows) ----------------------------------------------
// One bridge head per clip, shared by the list footer and large-row bodies. Bounded by bytes.
const previewCache = new ByteLru<number, ItemPreview | null>(8 << 20, (head) => strBytes(head?.text) + 64)
const previewInflight = new Map<number, Promise<ItemPreview | null>>()

/** Exact totals for a truncated row without the full multi-MB body. Cached per page session. */
export function loadPreview(id: number, getPreview: GetPreview, maxRows = 50): Promise<ItemPreview | null> {
  const hit = previewCache.get(id)
  if (hit !== undefined) return Promise.resolve(hit)
  const running = previewInflight.get(id)
  if (running) return running
  const request = waitForTypingPause()
    .then(() => getPreview(id, maxRows))
    .then((head) => {
      previewCache.set(id, head ?? null)
      return head ?? null
    })
    .catch(() => null) // a transient bridge failure is not cached; the next mount retries
    .finally(() => previewInflight.delete(id))
  previewInflight.set(id, request)
  return request
}

// ---- row view cache -------------------------------------------------------------------------
const rowViews = new ByteLru<number, RowView>(16 << 20, (view) => strBytes(view.html, view.full) + view.links.length * 160 + 64)
const rowInflight = new Map<string, Promise<RowView>>()
/** Mounted rows of a clip that was just edited, so the row rebuilds instead of keeping the old view. */
const forgotten = new Set<(id: number) => void>()
/** Per-clip "its cached view changed" listeners: the link chip rides these, so a body arriving never re-renders ClipRow. */
const viewWatchers = new Map<number, Set<() => void>>()
const notifyView = (id: number): void => viewWatchers.get(id)?.forEach((callback) => callback())
const NO_LINKS: ClipLink[] = []
let epoch = 0

/** A saved edit changes the totals; drop the cached head so the footer refetches. */
export function forgetPreview(id: number): void {
  previewCache.delete(id)
  previewInflight.delete(id)
}

/** A saved edit replaces the stored body; drop the cached view and tell the row to build it again. */
export function forgetBody(id: number): void {
  epoch++
  rowViews.delete(id)
  for (const key of rowInflight.keys()) if (key.startsWith(`${id}:`)) rowInflight.delete(key)
  forgetPreview(id)
  for (const listener of forgotten) listener(id)
  notifyView(id)
}

export function isRich(clip: ClipItem): boolean {
  return clip.hasHtml || clip.hasRtf
}

/** Above ~50k chars a row never touches the full body: even one multi-MB HTML read would hitch scrolling. */
const isLargeRow = (clip: ClipItem, hasPreview: boolean): boolean =>
  hasPreview && clip.truncated && !clip.hasImage && clip.kind !== 'files' && (clip.text?.length ?? 0) + clip.remainingChars > 50_000

/** Large rows load their head through getItemPreview; the read scans the whole body, so never prefetch them. */
export const previewFetchRow = (clip: ClipItem, hasPreview: boolean): boolean => isLargeRow(clip, hasPreview)

/** The row-preview line setting (1..20), clamped once so the row and the selection prefetch agree. */
export const clampLines = (maxLines?: number): number => Math.min(20, Math.max(1, Math.round(maxLines ?? 10)))

/** Whether a row needs the host for its body (rich HTML, or a large table's head); files / images / plain text do not. */
export const rowFetches = (clip: ClipItem, hasPreview: boolean): boolean =>
  clip.kind !== 'files' && !clip.hasImage && (isRich(clip) || isLargeRow(clip, hasPreview))

const normalizeLines = (text: string) => text.replace(/\r\n/g, '\n').replace(/\r/g, '\n')
const tidy = (text: string) => normalizeLines(text.slice(0, PLAIN_MAX))
// Tooltip cap: far past any 20-line row, small enough that one row never blows the 16 MB view LRU.
const TOOLTIP_MAX = 100_000
const fullText = (text: string) => normalizeLines(text.slice(0, TOOLTIP_MAX))

/** A tab-separated grid with no HTML table beside it still renders as a real table; anything else is text. */
function textView(text: string, lines: number): RowView {
  const grid = tsvPreviewHtml(text, previewRows(lines), PREVIEW_COLS)
  return { lines, html: grid?.html ?? '', plain: tidy(text), full: fullText(text), cut: grid?.cut ?? false, links: [] }
}

function bodyView(body: ClipBody | null, clip: ClipItem, lines: number): RowView {
  const text = body?.text || clip.text || clip.title || ''
  const rich = body?.html ? toRichHtml(body.html, previewRows(lines)) : null
  const links = body?.links ?? []
  return rich?.html ? { lines, html: rich.html, plain: tidy(text), full: fullText(text), cut: rich.cut, links } : { ...textView(text, lines), links }
}

/** The links of a row that has loaded its body (any line setting); empty until then. The row menu reads this. */
export function peekLinks(id: number): ClipLink[] {
  return rowViews.get(id)?.links ?? NO_LINKS // stable identities: useSyncExternalStore compares snapshots by reference
}

/** The links of one clip's cached view, re-read only when that clip's view changes (loaded or forgotten). */
export function useRowLinks(id: number): ClipLink[] {
  const subscribe = useCallback((callback: () => void) => {
    const set = viewWatchers.get(id) ?? new Set<() => void>()
    set.add(callback)
    viewWatchers.set(id, set)
    return () => {
      set.delete(callback)
      if (set.size === 0 && viewWatchers.get(id) === set) viewWatchers.delete(id)
    }
  }, [id])
  return useSyncExternalStore(subscribe, () => peekLinks(id))
}

/** The cached view for this clip at this line setting, if one was built. */
export function peekRow(id: number, lines: number): RowView | undefined {
  const view = rowViews.get(id)
  return view && view.lines === lines ? view : undefined
}

/** Build (or take from cache) the one row view a clip needs. Shared by mounted rows and the selection prefetch. */
export function loadRow(clip: ClipItem, lines: number, getItem: GetItem, getPreview?: GetPreview): Promise<RowView> {
  const hit = peekRow(clip.id, lines)
  if (hit) return Promise.resolve(hit)
  const key = `${clip.id}:${lines}`
  const running = rowInflight.get(key)
  if (running) return running
  const started = epoch
  const work: Promise<{ view: RowView; keep: boolean }> = isLargeRow(clip, !!getPreview)
    ? loadPreview(clip.id, getPreview!, 50).then((head) => ({ view: textView(head?.text ?? clip.text, lines), keep: !!head }))
    : getItem(clip.id).then((body) => ({ view: bodyView(body, clip, lines), keep: !!body }))
  const request = work
    .catch(() => ({ view: textView(clip.text || clip.title || '', lines), keep: false })) // not pinned: the next mount retries
    .then(({ view, keep }) => {
      if (keep && started === epoch) {
        rowViews.set(clip.id, view)
        notifyView(clip.id)
      }
      return view
    })
    .finally(() => rowInflight.delete(key))
  rowInflight.set(key, request)
  return request
}

/**
 * Pre-warm the rows around the cursor so arrows hit cache. Fires in one idle
 * slot after the current paint, never blocking it; holding Down cancels the
 * previous slot and only the resting position warms. Skips plain/files/image
 * rows (synchronous text, no fetch) and already-cached rows. Returns cancel.
 */
export function warmNeighbors(
  clips: ClipItem[],
  index: number,
  lines: number,
  getItem: GetItem,
  getPreview?: GetPreview,
  ahead = 5,
  behind = 2,
): () => void {
  const targets: ClipItem[] = []
  for (let offset = 1; offset <= ahead; offset++) {
    const clip = clips[index + offset]
    if (clip && rowFetches(clip, !!getPreview) && !previewFetchRow(clip, !!getPreview) && !peekRow(clip.id, lines)) targets.push(clip)
  }
  for (let offset = 1; offset <= behind; offset++) {
    const clip = clips[index - offset]
    if (clip && rowFetches(clip, !!getPreview) && !previewFetchRow(clip, !!getPreview) && !peekRow(clip.id, lines)) targets.push(clip)
  }
  if (targets.length === 0) return () => {}
  let cancelled = false
  let handle = 0
  let idle = 0
  const run = () => {
    if (cancelled) return
    for (const clip of targets) void loadRow(clip, lines, getItem, getPreview)
  };
  if (typeof requestIdleCallback !== 'undefined') {
    idle = requestIdleCallback(run, { timeout: 150 })
  } else {
    handle = window.setTimeout(run, 60)
  }
  return () => {
    cancelled = true
    if (idle && typeof cancelIdleCallback !== 'undefined') cancelIdleCallback(idle)
    if (handle) window.clearTimeout(handle)
  };
}

/** Case-insensitive highlight of every query word; the `tag:` prefix itself never highlights. */
function highlightParts(text: string, terms: string[] | undefined): ReactNode {
  const words = (terms ?? []).map((word) => word.trim()).filter((word) => word.length > 0)
  if (!text || words.length === 0) return text
  const escaped = words
    .slice()
    .sort((a, b) => b.length - a.length)
    .map((word) => word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))
  const pattern = new RegExp(`(${escaped.join('|')})`, 'gi')
  const out: ReactNode[] = []
  let last = 0
  let key = 0
  text.replace(pattern, (match, _group, offset: number) => {
    if (offset > last) out.push(text.slice(last, offset))
    out.push(
      <mark key={key++} className="hit">
        {match}
      </mark>,
    )
    last = offset + match.length
    return match
  })
  if (last < text.length) out.push(text.slice(last))
  return out.length > 0 ? out : text
}

/**
 * Native tooltip only when the row actually clips: hovering a fully-visible
 * row must not pop a redundant tooltip. The full text rides in `data-full`;
 * the `title` attribute is added on hover only when the content overflows.
 */
export function overflowTitle(e: ReactMouseEvent<HTMLElement>): void {
  const el = e.currentTarget
  const full = el.dataset.full
  if (!full) {
    el.removeAttribute('title')
    return
  }
  if (isClipped(el)) el.title = full
  else el.removeAttribute('title')
}

/**
 * A wrapped-but-complete body is taller than one line yet not clipped: only a real overflow on either
 * axis counts. A cut table preview (`data-cut`) always has more behind it than the markup shows.
 */
export const isClipped = (el: HTMLElement): boolean =>
  el.hasAttribute('data-cut') || el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1

/** A stale hover title must never survive the pointer leaving the row. */
export function clearTitle(e: ReactMouseEvent<HTMLElement>): void {
  e.currentTarget.removeAttribute('title')
}

/**
 * The loaded view of one fetching row (undefined until it arrives, and for rows that never fetch).
 * RowBody holds this one subscription; the link chip listens to the per-clip notifier instead.
 */
function useRowView(clip: ClipItem, lines: number, getItem: GetItem, getItemPreview?: GetPreview): RowView | undefined {
  const fetches = rowFetches(clip, !!getItemPreview)
  const [view, setView] = useState<RowView | undefined>(() => (fetches ? peekRow(clip.id, lines) : undefined))
  const [recall, setRecall] = useState(0)

  useEffect(() => {
    const listener = (id: number) => {
      if (id === clip.id) setRecall((count) => count + 1)
    }
    forgotten.add(listener)
    return () => {
      forgotten.delete(listener)
    }
  }, [clip.id])

  useEffect(() => {
    if (!fetches) {
      setView(undefined)
      return
    }
    const hit = peekRow(clip.id, lines)
    if (hit) {
      setView(hit)
      return
    }
    let alive = true
    let timer = 0
    const start = () => {
      void loadRow(clip, lines, getItem, getItemPreview).then((value) => {
        if (alive) setView(value)
      })
    }
    // A fast PageDown/scroll mounts rows it leaves at once: wait until the row rests on screen before
    // asking the host to scan a multi-MB body for its preview head.
    if (previewFetchRow(clip, !!getItemPreview)) timer = window.setTimeout(start, 140)
    else start()
    return () => {
      alive = false
      if (timer) window.clearTimeout(timer)
    }
  }, [clip, lines, fetches, getItem, getItemPreview, recall])
  return view
}

/** The row body: rich HTML when the clip has a safe body, plain preview until it arrives. */
const SKELETON_WIDTHS = ['92%', '78%', '54%']

export function RowBody({ clip, getItem, getItemPreview, highlight, maxLines, onSize }: { clip: ClipItem; getItem: GetItem; getItemPreview?: GetPreview; highlight?: string[]; maxLines?: number; onSize?: () => void }) {
  // 10 lines = 10 wrapped visual lines of this clip's body in its row (not 10 rows in the window).
  const lines = clampLines(maxLines)
  const view = useRowView(clip, lines, getItem, getItemPreview)
  const fetches = rowFetches(clip, !!getItemPreview)
  // A fetching row paints ONE table: the cached view when warm, else a fixed-height skeleton
  // until the loaded view arrives. Painting the list-text table first and swapping it for the
  // loaded one laid the row out twice on every mount — the arrow-key hitch.
  const quick = useMemo(() => (fetches ? null : textView(clip.text || clip.title || '', lines)), [clip.text, clip.title, lines, fetches])

  const shown = view ?? quick
  // The skeleton reserved a fixed height; the loaded table is whatever it is — re-measure so the
  // virtualizer does not keep the skeleton's height.
  useEffect(() => {
    if (view) onSize?.()
  }, [view, onSize])
  const title = shown?.full ?? ''

  if (clip.kind === 'files') {
    const paths = pathsOf(clip.text)
    // The footer carries the overflow count; the body shows a full `lines` paths.
    const first = paths.slice(0, lines)
    return (
      <div className="row-text row-files" style={{ maxHeight: lines * 18 }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>
        {first.map((path, index) => {
          const cut = Math.max(path.lastIndexOf('\\'), path.lastIndexOf('/'))
          return (
            <span className="file-path" key={`${index}:${path}`} data-full={path} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>
              <span className="file-dir">{path.slice(0, cut + 1)}</span>
              <span className="file-name">{path.slice(cut + 1)}</span>
            </span>
          )
        })}
      </div>
    )
  }

  // OCR text is stored as the clip's text (step plan 3), so the words are the row body while the
  // picture stays the payload. No OCR text (older clip, or no language pack) still shows a line.
  if (clip.hasImage) {
    const words = clip.text.trim()
    return (
      <div className="row-ocr">
        {words && <div className="ocr-mark">Text read from image</div>}
        <div className={clsx('row-text', !words && 'ocr-none')} style={{ WebkitLineClamp: lines }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>
          {words ? highlightParts(words, highlight) : 'No text found in this image'}
        </div>
      </div>
    )
  }

  if (!shown) {
    // Static placeholder lines inside the already-reserved height: no shimmer or loop, reduced motion safe.
    return (
      <div className="row-text row-skeleton" style={{ minHeight: Math.min(lines, 3) * 20 }} aria-hidden="true">
        {SKELETON_WIDTHS.slice(0, Math.min(3, lines)).map((width, index) => (
          <span key={index} className="sk-line" style={{ width }} />
        ))}
      </div>
    )
  }
  if (shown.html) {
    return (
      <div
        className="row-text clip-rich"
        style={{ maxHeight: lines * 20 }}
        data-full={title}
        data-cut={shown.cut ? '' : undefined}
        onMouseEnter={overflowTitle}
        onMouseLeave={clearTitle}
        dangerouslySetInnerHTML={{ __html: shown.html }}
      />
    )
  }
  return (
    <div className="row-text" style={{ WebkitLineClamp: lines }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>{highlightParts(shown.plain, highlight)}</div>
  )
}
