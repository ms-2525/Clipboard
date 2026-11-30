/**
 * Rich clip bodies for the list rows.
 *
 * A clip body is untrusted HTML copied from another application. It is normalised (CF_HTML
 * wrapper, Word/Excel mso-*, <o:p>, comments, <html><body> envelope) and then purified with a
 * strict allow-list. Images may only be inline `data:image/` payloads; every other source is
 * replaced with a drawn placeholder BEFORE the markup reaches the DOM, so the row can never
 * issue a network request. The body is fetched lazily per mounted row (see ClipList).
 */
import { useEffect, useMemo, useState, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react'
import clsx from 'clsx'
import DOMPurify from 'dompurify'
import type { ClipBody, ClipItem, ItemPreview } from './host'
import { clampFontSize, isExcelHtml, mapFontFamily, mapFontWeight, normalizeBorder, normalizeFill, readStyleSheet, resolveDecls, SAFE_VALUE, toCssLength, CELL_PROPS, TEXT_PROPS } from './clipStyles'
import { isTableText, tsvTableHtml } from './tsvTable'

const TAGS = [
  'p', 'br', 'b', 'strong', 'i', 'em', 'u', 's', 'strike', 'sub', 'sup', 'span', 'div',
  'ul', 'ol', 'li', 'blockquote', 'pre', 'code', 'h1', 'h2', 'h3', 'h4',
  'table', 'thead', 'tbody', 'tr', 'td', 'th', 'col', 'colgroup', 'a', 'img', 'hr',
]
const ATTRS = ['href', 'src', 'alt', 'title', 'colspan', 'rowspan', 'align', 'style', 'width', 'height']

/**
 * A row renders FOREGROUND and cell structure only — never a source background.
 * S0-HANDOFF §3: a ChatGPT/Edge dark-mode block pastes white ink on a near-black band, and painting
 * that band into a light row draws a black slab. Excel is different: its fills ARE the information
 * (a red cell means something), so table cells keep their background while body text does not.
 * `background` is filtered per element below, not globally, for exactly that reason.
 */
const PROPS = TEXT_PROPS

/** The two row surfaces a lone source colour must survive; selected rows sit next to both. */
const SURFACES: [number, number, number][] = [
  [255, 255, 255],
  [20, 24, 33],
]

const PLACEHOLDER =
  '<span class="rich-img-ph" role="img" aria-label="image"><svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"><rect x="1.75" y="2.75" width="12.5" height="10.5" rx="2"/><path d="M2.5 11.2 6 7.7l2.4 2.3 2.7-3.4 2.4 4.1"/><circle cx="10.6" cy="5.6" r="1"/></svg>image</span>'

let probe: CanvasRenderingContext2D | null = null

function rgbOf(value: string): [number, number, number] | null {
  if (typeof CSS !== 'undefined' && !CSS.supports('color', value)) return null
  probe ??= document.createElement('canvas').getContext('2d')
  if (!probe) return null
  probe.fillStyle = '#010203'
  probe.fillStyle = value
  const out = probe.fillStyle
  const match = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(out)
  if (!match) return null // rgba() and system colours are not a colour we can prove
  return [parseInt(match[1], 16), parseInt(match[2], 16), parseInt(match[3], 16)]
}

function luminance([r, g, b]: [number, number, number]): number {
  const channel = (value: number) => {
    const v = value / 255
    return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4
  }
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b)
}

function contrast(a: [number, number, number], b: [number, number, number]): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi + 0.05) / (lo + 0.05)
}

/** A table cell keeps the box properties that carry Excel's meaning. */
const CELL_TAGS = new Set(['td', 'th', 'table', 'tr', 'col'])

/** A border declaration that only resets the row's own grid. */
const BORDER_RESET = /^(?:none|hidden|0(?:\.0+)?(?:px|pt)?)$/i

/** One value per property, already clamped/normalised; null means "drop it". */
function mapTextProp(prop: string, value: string): string | null {
  if (prop === 'font-weight') return mapFontWeight(value)
  if (prop === 'font-size') return clampFontSize(value)
  if (prop === 'font-style') return /^(italic|oblique)$/i.test(value) ? 'italic' : /^normal$/i.test(value) ? 'normal' : null
  if (prop === 'text-align') return /^(start|end|left|right|center|justify)$/i.test(value) ? value : null
  if (prop === 'text-decoration') return /^(none|underline|line-through|overline)(\s+(underline|line-through|overline))*$/i.test(value) ? value : null
  if (prop === 'font-family') return mapFontFamily(value)
  // `nowrap` matters: Excel's base td rule is `white-space:nowrap`, and dropping it made a
  // right-aligned number wrap out of its 92px column and overlap the next cell.
  if (prop === 'white-space') return /^(normal|nowrap|pre|pre-wrap|pre-line)$/i.test(value) ? value : null
  return value
}

/**
 * Word/Excel: resolve the class chain onto the element, keep the properties we honour, drop mso-*,
 * clamp the type scale, and keep a source ink only when it reads on BOTH row surfaces (a clip copied
 * with black ink must not paint black on the dark row).
 *
 * Table cells additionally keep their fill, rules and dimensions: Excel's formatting lives entirely in
 * `.xlNN` classes (verified against the owner's real captures — 21 class rules, zero inline fills), so
 * without resolving them every grid rendered as plain text.
 */
function cleanStyle(el: Element, sheet: ReturnType<typeof readStyleSheet>, excel: boolean): void {
  const resolved = resolveDecls(el, sheet)
  if (resolved.size === 0) {
    el.removeAttribute('style')
    return
  }

  const isCell = CELL_TAGS.has(el.tagName.toLowerCase())
  const kept = new Map<string, string>()
  for (const [prop, value] of resolved) {
    if (!value || !SAFE_VALUE.test(value)) continue
    // Excel puts `border:none` on every cell (its base td rule, or an inline reset from the newer
    // generator). That says "no custom border", not "draw no border", so a reset value is dropped —
    // but only that declaration: a cell that also declares a real side keeps it. A blanket noBorder
    // check used to throw away the bottom rule of every bordered cell.
    if (isCell && (prop === 'border' || prop.startsWith('border-')) && BORDER_RESET.test(value.trim())) continue
    // Excel's fill is information; any other table's background is a source band (the S0 rule).
    if ((prop === 'background' || prop === 'background-color') && (!isCell || !excel)) continue
    if (isCell && CELL_PROPS.has(prop) && !PROPS.has(prop)) {
      const boxed =
        prop === 'border' || prop.startsWith('border-') ? normalizeBorder(value)
          : prop === 'background' || prop === 'background-color' ? normalizeFill(value)
            : prop === 'width' || prop === 'height' || prop === 'min-width' ? toCssLength(value)
              : prop === 'white-space' ? mapTextProp(prop, value)
                : value
      // `background` is a shorthand; set the longhand so a later rule cannot reset the colour.
      // Excel's `width` is a floor, not a ceiling: the editor already carries it as `min-width`
      // (a fixed width cut long values off), so the row does the same and the two views agree.
      if (boxed) kept.set(prop === 'background' ? 'background-color' : prop === 'width' ? 'min-width' : prop, boxed)
      continue
    }
    if (!PROPS.has(prop)) continue
    const mapped = mapTextProp(prop, value)
    if (mapped) kept.set(prop, mapped)
  }

  // Ink: a source colour survives only where it reads. A filled cell's surface is its fill; an
  // unfilled element must read on BOTH row surfaces (the ChatGPT case). A filled cell with no usable
  // ink gets black or white chosen for its fill, so a light Excel fill never draws near-white text
  // in dark mode.
  const fill = kept.get('background-color')
  const fillRgb = excel && isCell && fill ? rgbOf(fill) : null
  const ink = kept.has('color') ? rgbOf(kept.get('color')!) : null
  kept.delete('color')
  if (ink) {
    const readable = fillRgb
      ? contrast(ink, fillRgb) >= 4.5
      : SURFACES.every((surface) => contrast(ink, surface) >= 4.5)
    if (readable) kept.set('color', `rgb(${ink.join(', ')})`)
  }
  if (!kept.has('color') && fillRgb) {
    const black: [number, number, number] = [0, 0, 0]
    const white: [number, number, number] = [255, 255, 255]
    const best = contrast(white, fillRgb) >= contrast(black, fillRgb) ? white : black
    kept.set('color', `rgb(${best.join(', ')})`)
  }
  if (kept.size === 0) el.removeAttribute('style')
  else el.setAttribute('style', [...kept].map(([prop, value]) => `${prop}: ${value}`).join('; '))
}

/** Windows puts a CF_HTML header in front of copied HTML; its offsets are UTF-8 byte offsets. */
export function cfHtmlFragment(raw: string): string {
  if (!/^Version:\d+(\.\d+)?\r?\n/.test(raw)) return raw
  const offset = (name: string) => {
    const match = new RegExp(`^${name}:(\\d+)\\s*$`, 'm').exec(raw)
    return match ? Number(match[1]) : -1
  }
  const start = offset('StartHTML')
  const end = offset('EndHTML')
  const fallback = raw.slice(Math.max(0, raw.indexOf('<')))
  if (start < 0) return fallback
  try {
    const bytes = new TextEncoder().encode(raw)
    let body = new TextDecoder('utf-8').decode(bytes.subarray(start, end > start ? end : bytes.length))
    // A StartHTML offset that lands inside <!--StartFragment--> leaves a visible "ent-->".
    const tag = body.indexOf('<')
    if (tag > 0) body = body.slice(tag)
    return body.includes('<') ? body : fallback
  } catch {
    return fallback
  }
}

const BLOCKED = 'script,style,link,meta,iframe,object,embed,form,input,svg,math,template,noscript,base,audio,video,source,select,textarea,button,o\\:p,xml'

let hooked = false

/**
 * Excel's column widths are floors, not ceilings: the editor carries them as `min-width` so a
 * narrow column grows for its content instead of wrapping it, and the row does the same so both
 * views agree. `table-layout: auto` lets the columns size to their content (capped at the row
 * width, scrolling past it); `fixed` froze them at the declared width, so a narrow header column
 * wrapped to three lines in the list while the editor showed it whole. `overflow: hidden` stays:
 * it only clips unbreakable overflow, never wrapped text.
 *
 * Only tables that actually declare a width are touched, so a hand-written HTML table keeps its
 * normal auto layout.
 */
function fixTableLayout(doc: Document, grid: boolean): void {
  for (const table of doc.querySelectorAll('table')) {
    if (table.querySelector('col')) {
      const existing = table.getAttribute('style') ?? ''
      const merged = existing ? `${existing}; ` : ''
      table.setAttribute('style', `${merged}table-layout: auto; width: max-content; max-width: 100%`)
    }
    // An Excel sheet with no borders of its own (the owner's Book2 captures) still IS a grid: without
    // a rule between cells the values read as loose text, which is the reported "cells are not showing".
    // The rule is a stylesheet rule, so a cell that DOES declare its own Excel border keeps it (an
    // inline style always beats a selector).
    if (grid) table.classList.add('rich-grid')
  }
  for (const cell of doc.querySelectorAll('td, th')) {
    const existing = cell.getAttribute('style') ?? ''
    if (/overflow\s*:/.test(existing)) continue
    cell.setAttribute('style', `${existing}${existing ? '; ' : ''}overflow: hidden`)
  }
}

/** Sanitise one clip body into row HTML. Safe to call on every render; callers memoise it. */
function toRichHtml(raw: string): string {
  if (!raw || raw.length < 2) return ''
  const fragment = cfHtmlFragment(raw)
  // Read the class rules BEFORE the sanitizer drops <style>: Excel's whole grid formatting lives there.
  const sheet = readStyleSheet(fragment)
  const doc = new DOMParser().parseFromString(fragment, 'text/html')

  doc.body.querySelectorAll(BLOCKED).forEach((el) => el.remove())
  const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_COMMENT)
  const comments: ChildNode[] = []
  while (walker.nextNode()) comments.push(walker.currentNode as ChildNode)
  comments.forEach((node) => node.remove())

  const excel = isExcelHtml(fragment)
  for (const el of doc.body.querySelectorAll('*')) cleanStyle(el, sheet, excel)
  // Word separates words with <span style='mso-spacerun:yes'> </span>; a span with no content
  // at all is the only one safe to drop (a space is still a word).
  for (const span of doc.body.querySelectorAll('span')) {
    if (span.children.length === 0 && span.textContent === '') span.remove()
  }

  if (!hooked) {
    hooked = true
    DOMPurify.addHook('uponSanitizeAttribute', (_node, data) => {
      if (data.attrName === 'href' && !/^https?:\/\//i.test(data.attrValue)) data.keepAttr = false
      if (data.attrName === 'src' && !/^data:image\/(?:png|jpe?g|gif|webp);base64,/i.test(data.attrValue)) data.keepAttr = false
    })
  }

  const clean = DOMPurify.sanitize(doc.body.innerHTML, {
    ALLOWED_TAGS: TAGS,
    ALLOWED_ATTR: ATTRS,
    ALLOW_DATA_ATTR: false,
    ALLOW_ARIA_ATTR: false,
    FORBID_TAGS: ['script', 'style', 'link', 'meta', 'iframe', 'object', 'embed', 'form', 'input', 'svg', 'math', 'template', 'base', 'audio', 'video', 'source', 'select', 'textarea', 'button'],
    KEEP_CONTENT: true,
  })

  // Links are text in a row: keep the readable anchor, never the navigation.
  const out = new DOMParser().parseFromString(clean, 'text/html')
  fixTableLayout(out, excel)
  for (const anchor of out.body.querySelectorAll('a')) {
    anchor.removeAttribute('href')
    anchor.setAttribute('tabindex', '-1')
  }
  for (const img of out.body.querySelectorAll('img')) {
    const src = img.getAttribute('src') ?? ''
    if (/^data:image\/(?:png|jpe?g|gif|webp);base64,/i.test(src)) {
      img.setAttribute('loading', 'eager')
      img.setAttribute('draggable', 'false')
    } else {
      // Not even an empty <img> may remain: the browser would draw a broken-image glyph.
      const holder = out.createElement('span')
      holder.innerHTML = PLACEHOLDER
      img.replaceWith(holder.firstElementChild!)
    }
  }
  return out.body.innerHTML.trim()
}

export function pathsOf(text: string): string[] {
  return text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean)
}

// ---- lazy body cache --------------------------------------------------------------------
// Only mounted rows call this. The cache is per page session; entries are dropped oldest-first
// so scrolling a 1,000-row history cannot pin every body in memory.
const bodyCache = new Map<number, ClipBody | null>()
const inflight = new Map<number, Promise<ClipBody | null>>()
const CACHE_MAX = 200
type GetItem = (id: number) => Promise<ClipBody | null>

/** Mounted rows of a clip that was just edited, so the row refetches instead of keeping the old body. */
const forgotten = new Set<(id: number) => void>()

/** A saved edit replaces the stored body; drop the cached copy and tell the row to fetch it again. */
export function forgetBody(id: number): void {
  bodyCache.delete(id)
  inflight.delete(id)
  for (const listener of forgotten) listener(id)
}

export function loadBody(id: number, getItem: GetItem): Promise<ClipBody | null> {
  if (bodyCache.has(id)) return Promise.resolve(bodyCache.get(id) ?? null)
  const running = inflight.get(id)
  if (running) return running
  const request = getItem(id)
    .then((body) => {
      if (bodyCache.size >= CACHE_MAX) {
        const oldest = bodyCache.keys().next().value
        if (oldest != null) bodyCache.delete(oldest)
      }
      bodyCache.set(id, body ?? null)
      return body ?? null
    })
    .catch(() => {
      // Do not pin a transient bridge failure: the next mount may retry.
      bodyCache.delete(id)
      return null
    })
    .finally(() => inflight.delete(id))
  inflight.set(id, request)
  return request
}

export function isRich(clip: ClipItem): boolean {
  return clip.hasHtml || clip.hasRtf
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
  // A wrapped-but-complete body is taller than one line yet not clipped:
  // only a real overflow on either axis earns the tooltip.
  const clipped = el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1
  if (clipped) el.title = full
  else el.removeAttribute('title')
}

/** A stale hover title must never survive the pointer leaving the row. */
export function clearTitle(e: ReactMouseEvent<HTMLElement>): void {
  e.currentTarget.removeAttribute('title')
}

/** The row body: rich HTML when the clip has a safe body, plain preview until it arrives. */
export function RowBody({ clip, getItem, getItemPreview, highlight, maxLines }: { clip: ClipItem; getItem: GetItem; getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null>; highlight?: string[]; maxLines?: number }) {
  // 10 lines = 10 wrapped visual lines of this clip's body in its row (not 10 rows in the window).
  const lines = Math.min(20, Math.max(1, Math.round(maxLines ?? 10)))
  const rich = isRich(clip)
  const [body, setBody] = useState<ClipBody | null | undefined>(() => (rich ? bodyCache.get(clip.id) : undefined))
  const [recall, setRecall] = useState(0)

  // The 1200-char list preview cannot name the rows, and the "+N lines" footer chip counts
  // preview lines, not stored rows (your 43-row grid showing "5+ lines"). Fetch the exact head
  // stats once per truncated row so the main window names truthful totals for anything pasted:
  // tables, notes, code — if rows hide below the clamp, the banner names the true count.
  // Rich bodies still load for small clips (cheap); only large skips them.
  const totalEstimate = (clip.text?.length ?? 0) + (clip.truncated ? clip.remainingChars : 0)
  const isLargeRow = clip.truncated && !clip.hasImage && clip.kind !== 'files' && totalEstimate > 50_000 && !!getItemPreview
  const needHead = !isLargeRow && !!getItemPreview && clip.truncated && !clip.hasImage && clip.kind !== 'files'
  const [stats, setStats] = useState<ItemPreview | null>(null)
  useEffect(() => {
    if (!isLargeRow && !needHead) return
    let alive = true
    getItemPreview!(clip.id, 50)
      .then((head) => {
        if (alive && head) setStats(head)
      })
      .catch(() => {})
    return () => {
      alive = false
    }
  }, [clip.id, isLargeRow, needHead, getItemPreview])
  // The row shows the top 50 data rows; the CSS clamp keeps the visible ~10, the banner names the rest.
  const headText = isLargeRow ? (stats?.text ?? clip.text ?? '') : null
  // "Rows × columns" only for a real grid: Shape counts first-line tabs, so tab-indented prose
  // would fake a table — the grid detector (two rows, a cell that is actually full) says no.
  // The banner names rows only; the footer now carries the exact character count on every row.
  const looksTable = (stats?.totalCols ?? 1) > 1 && isTableText(stats?.text ?? '')
  const statsLine =
    stats && stats.totalRows > lines
      ? looksTable
        ? `${stats.totalRows.toLocaleString()} rows × ${stats.totalCols} columns · top ${lines} shown`
        : `${stats.totalRows.toLocaleString()} lines · top ${lines} shown`
      : isLargeRow
        ? `Large table · loading row count…`
        : null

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
    // Large rows never touch the full body: even one multi-MB HTML read would hitch scrolling.
    if (isLargeRow) {
      setBody(undefined)
      return
    }
    if (!rich) {
      setBody(undefined)
      return
    }
    if (bodyCache.has(clip.id)) {
      setBody(bodyCache.get(clip.id) ?? null)
      return
    }
    let alive = true
    loadBody(clip.id, getItem).then((value) => {
      if (alive) setBody(value)
    })
    return () => {
      alive = false
    }
  }, [clip.id, rich, getItem, recall, isLargeRow])

  const safe = useMemo(() => (isLargeRow ? '' : (body?.html ? toRichHtml(body.html) : '')), [body, isLargeRow])
  // Large rows render from the head (row-aligned top 50); everything else keeps the old source.
  const plain = ((isLargeRow ? headText : null) ?? (body?.text || clip.text || clip.title || '')).replace(/\r\n/g, '\n').replace(/\r/g, '\n')
  // Cells with no HTML table beside them (the payload is TSV only) still render as a real table.
  const gridHtml = useMemo(() => (!safe && isTableText(plain) ? tsvTableHtml(plain) : ''), [safe, plain])
  const title = plain

  if (clip.kind === 'files') {
    const paths = pathsOf(clip.text)
    // The footer carries the overflow count; the body shows a full `lines` paths.
    const shown = paths.slice(0, lines)
    return (
      <div className="row-text row-files" style={{ maxHeight: lines * 18 }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>
        {shown.map((path, index) => {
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

  if (rich && safe) {
    // Same stacked wrapper as the grid path: the banner sits above the table, never beside it.
    if (statsLine) {
      return (
        <div className="large-row">
          <div className="large-stats">{statsLine}</div>
          <div className="row-text clip-rich" style={{ maxHeight: lines * 20 }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle} dangerouslySetInnerHTML={{ __html: safe }} />
        </div>
      )
    }
    return <div className="row-text clip-rich" style={{ maxHeight: lines * 20 }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle} dangerouslySetInnerHTML={{ __html: safe }} />
  }
  // A tab-separated grid with no HTML table beside it: the row renders it as a real table so the
  // cells stay in their columns, exactly as the editor does for the same payload.
  // The wrapper is load-bearing: .row-body is a flex ROW, so a bare fragment would lay the banner
  // beside the body (the screenshot bug). One column flex child keeps them stacked.
  if (gridHtml) {
    return (
      <div className="large-row">
        {statsLine && <div className="large-stats">{statsLine}</div>}
        <div className="row-text clip-rich" style={{ maxHeight: lines * 20 }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle} dangerouslySetInnerHTML={{ __html: gridHtml }} />
      </div>
    )
  }
  // Large single-column pastes (one voucher number per line) are plain text, not a grid: same
  // stacked wrapper so the banner never squeezes beside the values.
  if (statsLine) {
    return (
      <div className="large-row">
        <div className="large-stats">{statsLine}</div>
        <div className="row-text" style={{ WebkitLineClamp: lines }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>{highlightParts(plain, highlight)}</div>
      </div>
    )
  }
  return (
    <div className="row-text" style={{ WebkitLineClamp: lines }} data-full={title} onMouseEnter={overflowTitle} onMouseLeave={clearTitle}>{highlightParts(plain, highlight)}</div>
  )
}
