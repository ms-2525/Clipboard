/**
 * Clip HTML -> safe row markup.
 *
 * A clip body is untrusted HTML copied from another application. It is normalised (CF_HTML
 * wrapper, Word/Excel mso-*, <o:p>, comments, <html><body> envelope) and then purified with a
 * strict allow-list. Images may only be inline `data:image/` payloads; every other source is
 * replaced with a drawn placeholder BEFORE the markup reaches the DOM, so the row can never
 * issue a network request.
 *
 * A list row shows a handful of lines, so `toRichHtml` cuts a table to its first rows and columns
 * BEFORE parsing: a 25,000-row sheet costs the same as a 10-row one. The full table is the
 * editor's business, never a row's.
 */
import DOMPurify from 'dompurify'
import { isExcelHtml, mapTextProp, readStyleSheet, resolveCellStyle, resolveDecls, SAFE_VALUE, CELL_PROPS, TEXT_PROPS } from './clipStyles'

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

/** Fallbacks for the two row surfaces (`--surface` per theme) when no live theme is available. */
const FALLBACK_SURFACES: [number, number, number][] = [
  [255, 255, 255],
  [20, 24, 33],
]

const PLACEHOLDER =
  '<span class="rich-img-ph" role="img" aria-label="image"><svg width="14" height="14" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><rect width="18" height="18" x="3" y="3" rx="2" ry="2"/><circle cx="9" cy="9" r="2"/><path d="m21 15-3.086-3.086a2 2 0 0 0-2.828 0L6 21"/></svg>image</span>'

let probe: CanvasRenderingContext2D | null = null

/** Ink/fill colours repeat across every cell of a sheet; probe the canvas once per value. */
const rgbCache = new Map<string, [number, number, number] | null>()

function rgbOf(value: string): [number, number, number] | null {
  const cached = rgbCache.get(value)
  if (cached !== undefined) return cached
  const resolved = rgbOfRaw(value)
  if (rgbCache.size > 1024) rgbCache.clear()
  rgbCache.set(value, resolved)
  return resolved
}

function rgbOfRaw(value: string): [number, number, number] | null {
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

/**
 * The two row surfaces a lone source colour must survive; selected rows sit next to both.
 * Read the active theme's `--surface` once per theme change so this never styles per cell.
 */
let surfaceTheme: string | null = null
let surfaces: [number, number, number][] = FALLBACK_SURFACES

function rowSurfaces(): [number, number, number][] {
  if (typeof document === 'undefined' || typeof getComputedStyle !== 'function' || !document.documentElement) return FALLBACK_SURFACES
  const root = document.documentElement
  const theme = root.dataset.theme === 'dark' ? 'dark' : 'light'
  if (surfaceTheme === theme) return surfaces
  surfaceTheme = theme
  const raw = getComputedStyle(root).getPropertyValue('--surface').trim()
  const live = raw ? rgbOf(raw) : null
  surfaces =
    theme === 'dark'
      ? [surfaces[0], live ?? FALLBACK_SURFACES[1]]
      : [live ?? FALLBACK_SURFACES[0], surfaces[1]]
  return surfaces
}

/** A table cell keeps the box properties that carry Excel's meaning. */
const CELL_TAGS = new Set(['td', 'th', 'table', 'tr', 'col'])

/**
 * Word/Excel: resolve the class chain onto the element, keep the properties we honour, drop mso-*,
 * clamp the type scale, and keep a source ink only when it reads on BOTH row surfaces (a clip copied
 * with black ink must not paint black on the dark row).
 *
 * Table cells additionally keep their fill, rules and dimensions: Excel's formatting lives entirely in
 * `.xlNN` classes (verified against the owner's real captures — 21 class rules, zero inline fills), so
 * without resolving them every grid rendered as plain text. Cell validation itself lives in
 * `resolveCellStyle` (clipStyles.ts), shared with the editor; only the ink-contrast post-pass stays
 * here because it needs a canvas probe.
 */
function cleanStyle(el: Element, sheet: ReturnType<typeof readStyleSheet>, excel: boolean): void {
  const resolved = resolveDecls(el, sheet)
  if (resolved.size === 0) {
    el.removeAttribute('style')
    return
  }

  const isCell = CELL_TAGS.has(el.tagName.toLowerCase())
  const kept = new Map<string, string>()
  if (isCell) {
    // Source order, admitted sets unchanged: the shared resolver validates, this loop only stores.
    const props = [...resolved.keys()].filter((prop) => CELL_PROPS.has(prop) || PROPS.has(prop))
    for (const [prop, value] of resolveCellStyle(resolved, {
      keepFill: excel,
      fontSize: 'clamp',
      borders: 'normalize',
      expandPadding: false,
      dropDataCellHeight: true,
      tag: el.tagName.toLowerCase(),
      props,
    })) kept.set(prop, value)
  } else for (const [prop, value] of resolved) {
    if (!value || !SAFE_VALUE.test(value)) continue
    // Excel's fill is information; any other table's background is a source band (the S0 rule).
    if (prop === 'background' || prop === 'background-color') continue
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
      : rowSurfaces().every((surface) => contrast(ink, surface) >= 4.5)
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

/** Row cap for a list row, in table rows: a row is 20px tall, so `lines + 2` always overfills its clamp. */
export const previewRows = (lines: number) => lines + 2
/**
 * Column cap: 8 columns already overfill an ~850px row, and each cell is browser table
 * layout + paint — a 20-column preview laid out 2.5x the cells (282 ms arrow p50 at 4x CPU
 * throttle). The exact N x M totals ride in the row footer, so nothing is lost.
 */
export const PREVIEW_COLS = 8
/** A non-table body is cut here (chars of HTML) before parsing; a row clamps to <= 20 lines anyway. */
const MAX_FLOW_HTML = 400_000

/** Cut the fragment at the start of table row `maxRows + 1`; the parser closes what is still open at EOF. */
function cutRows(fragment: string, maxRows: number): { html: string; cut: boolean } {
  let seen = 0
  for (const match of fragment.matchAll(/<tr[\s>/]/gi)) {
    if (++seen > maxRows) return { html: fragment.slice(0, match.index), cut: true }
  }
  return fragment.length > MAX_FLOW_HTML ? { html: fragment.slice(0, MAX_FLOW_HTML), cut: true } : { html: fragment, cut: false }
}

/** Drop every cell and <col> past `maxCols`; true when anything was dropped. */
function cutCols(doc: Document, maxCols: number): boolean {
  let cut = false
  for (const row of doc.body.querySelectorAll('tr')) {
    const cells = row.children
    for (let i = cells.length - 1; i >= maxCols; i--) {
      cells[i].remove()
      cut = true
    }
  }
  for (const table of doc.body.querySelectorAll('table')) {
    const cols = table.querySelectorAll('col')
    for (let i = cols.length - 1; i >= maxCols; i--) cols[i].remove()
  }
  return cut
}

/**
 * Sanitise the top of one clip body into row HTML (at most `maxRows` table rows, `PREVIEW_COLS`
 * columns). `cut` says there is more than the markup shows. Callers cache the result per clip.
 */
export function toRichHtml(raw: string, maxRows: number): { html: string; cut: boolean } {
  if (!raw || raw.length < 2) return { html: '', cut: false }
  const top = cutRows(cfHtmlFragment(raw), maxRows)
  const fragment = top.html
  // Read the class rules BEFORE the sanitizer drops <style>: Excel's whole grid formatting lives there.
  const sheet = readStyleSheet(fragment)
  const doc = new DOMParser().parseFromString(fragment, 'text/html')

  doc.body.querySelectorAll(BLOCKED).forEach((el) => el.remove())
  const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_COMMENT)
  const comments: ChildNode[] = []
  while (walker.nextNode()) comments.push(walker.currentNode as ChildNode)
  comments.forEach((node) => node.remove())
  const colsCut = cutCols(doc, PREVIEW_COLS)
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
  return { html: out.body.innerHTML.trim(), cut: top.cut || colsCut }
}
