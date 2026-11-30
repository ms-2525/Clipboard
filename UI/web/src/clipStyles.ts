/**
 * Excel (and Word) style-class resolution for clipboard HTML.
 *
 * Every producer we meet puts its real formatting in CSS classes inside a <style> block:
 *
 *   .xl67 {font-size:10.0pt; background:#D9D9D9; border:.5pt solid windowtext; text-align:center}
 *   <td class=xl67 align=center width=64 style='width:48pt'>########</td>
 *
 * The list renderer purifies with a strict allow-list that drops <style> (correctly: a style block
 * is not content), and TipTap's TableCell keeps only colspan/rowspan/colwidth/align. Either way the
 * class rules were being thrown away, so every Excel grid rendered as unstyled text — no fills, no
 * borders, no cell sizes. That was the whole "Excel formatting is lost" family of bugs.
 *
 * This module reads the style block ONCE, resolves the class chain (`class`, `mso-*` inheritance and
 * the element's own inline style) and inlines the properties we can honour, so both the list and the
 * editor receive plain inline CSS they already know how to keep.
 *
 * Deliberate omissions:
 *  - `mso-*` properties are Word/Excel internals with no browser meaning.
 *  - `mso-number-format` cannot be rendered by a browser, and Excel has already formatted the text.
 *  - Nothing here fetches anything, and no value can escape its declaration (see SAFE_VALUE).
 */

/** A resolved declaration map for one element. */
export type Decls = Map<string, string>

export interface StyleSheet {
  /** `element` rules (td, tr, col, table...) — the base layer Excel always writes. */
  element: Record<string, Decls>
  /** `.xl67`-style class rules, keyed without the dot. */
  classes: Record<string, Decls>
}

const STYLE_BLOCK = /<style\b[^>]*>([\s\S]*?)<\/style>/i

/**
 * Is this payload an Excel sheet?
 *
 * Excel stamps every copy with its own generator (`<meta name=ProgId content=Excel.Sheet>`) and its
 * spreadsheet namespace/`mso-number-format` properties. A grid copied from a web page carries none of
 * these, and must keep its own look, so the markers decide whether a cell grid may be drawn.
 */
export function isExcelHtml(html: string): boolean {
  return /ProgId[^>]*Excel\.Sheet|urn:schemas-microsoft-com:office:excel|mso-number-format/i.test(html)
}

/** A declaration value that cannot escape its property or reach the network. */
export const SAFE_VALUE = /^(?!.*(?:expression|javascript:|url\s*\(|@import|behavior\s*:|[<>\\]))[\w#%.,()\s'"/+-]+$/i

/** Excel wraps its style block in an HTML comment (`<!--table {...}`); unwrap it before parsing. */
function unwrapComment(css: string): string {
  const open = css.indexOf('<!--')
  const close = css.lastIndexOf('-->')
  if (open >= 0 && close > open) return css.slice(open + 4, close)
  return css
}

/** Plain declaration text -> map, dropping mso-* and anything that cannot be trusted. */
function parseDeclarations(text: string): Decls {
  const out: Decls = new Map()
  for (const part of text.split(';')) {
    const at = part.indexOf(':')
    if (at < 0) continue
    const prop = part.slice(0, at).trim().toLowerCase()
    const value = part.slice(at + 1).trim()
    if (!prop || !value) continue
    if (prop.startsWith('mso-')) continue // Word/Excel internals: no browser meaning
    if (!SAFE_VALUE.test(value)) continue
    out.set(prop, value)
  }
  return out
}

/**
 * Parses a clipboard HTML payload's <style> blocks into element rules and class rules.
 * Returns empty layers when there is no style block, so callers can run unconditionally.
 */
export function readStyleSheet(html: string): StyleSheet {
  const result: StyleSheet = { element: {}, classes: {} }
  if (!html) return result
  const match = STYLE_BLOCK.exec(html)
  if (!match) return result

  // Strip CSS comments (Excel puts prose in them: `/* Table Definition */`).
  const css = unwrapComment(match[1]).replace(/\/\*[\s\S]*?\*\//g, '')

  const rule = /([^{}]+)\{([^{}]*)\}/g
  let found: RegExpExecArray | null
  while ((found = rule.exec(css))) {
    const selectors = found[1].split(',')
    const decls = parseDeclarations(found[2])
    for (const raw of selectors) {
      const selector = raw.trim()
      if (!selector) continue
      // A descendant rule (`.x td`, `table td`) would apply to the wrong nodes here; only the simple
      // forms Excel actually emits are resolved (bare element, single class, `td.xl67`).
      if (/\s/.test(selector)) continue
      if (selector.startsWith('.')) {
        const name = selector.slice(1).trim()
        if (!name || /[.:#[]/.test(name)) continue
        result.classes[name] = merge(result.classes[name], decls)
        continue
      }
      const dotted = /^([a-zA-Z][\w-]*)\.([\w-]+)$/.exec(selector)
      if (dotted) {
        const name = dotted[2]
        const merged = merge(result.classes[name], decls)
        result.classes[name] = merged
        continue
      }
      if (!/^[a-zA-Z][\w-]*$/.test(selector)) continue
      const tag = selector.toLowerCase()
      result.element[tag] = merge(result.element[tag], decls)
    }
  }
  return result
}

function merge(base: Decls | undefined, extra: Decls): Decls {
  const out: Decls = new Map(base ?? [])
  for (const [prop, value] of extra) out.set(prop, value)
  return out
}

/**
 * The declarations that apply to one element: element base, then each of its classes in order,
 * then its own inline style (last wins, exactly like CSS).
 */
export function resolveDecls(el: Element, sheet: StyleSheet): Decls {
  const tag = el.tagName.toLowerCase()
  let out: Decls = new Map(sheet.element[tag] ?? [])
  const classes = el.getAttribute('class')
  if (classes) {
    for (const name of classes.trim().split(/\s+/)) {
      const rule = sheet.classes[name]
      if (rule) for (const [prop, value] of rule) out.set(prop, value)
    }
  }
  const inline = el.getAttribute('style')
  if (inline) for (const [prop, value] of parseDeclarations(inline)) out.set(prop, value)
  return out
}

// ---- property groups -------------------------------------------------------------------

/** Text properties a row and the editor both honour. */
export const TEXT_PROPS = new Set([
  'color', 'font-weight', 'font-style', 'text-decoration', 'text-align',
  'font-family', 'font-size', 'white-space',
])

/** Cell box properties: Excel's fill, rules and vertical alignment. */
export const CELL_PROPS = new Set([
  'background', 'background-color', 'border', 'border-top', 'border-right', 'border-bottom',
  'border-left', 'vertical-align', 'padding', 'padding-top', 'padding-right', 'padding-bottom',
  'padding-left', 'width', 'height', 'min-width', 'overflow', 'text-overflow', 'white-space',
])

/** A border declaration that only resets the row's own grid (Excel writes `border:none` on every cell). */
export const BORDER_RESET = /^(?:none|hidden|0(?:\.0+)?(?:px|pt)?)$/i

/** One text value, already clamped/normalised; null means "drop it". Shared by the list row and the editor. */
export function mapTextProp(prop: string, value: string): string | null {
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

const PADDING_PROPS = ['padding', 'padding-top', 'padding-right', 'padding-bottom', 'padding-left']

/**
 * Excel's four padding sides as one declaration. Shared by the editor, which expands Excel's
 * 3-side rule so the editor stylesheet default does not leak in (see excelTable.ts).
 */
export function buildPadding(decls: Decls): string | null {
  if (!PADDING_PROPS.some((prop) => decls.has(prop))) return null
  const parts = decls.get('padding')?.trim().split(/\s+/)
  const side = (name: string, fromShorthand: (p: string[]) => string | undefined) =>
    decls.get(name) ?? (parts ? fromShorthand(parts) : undefined) ?? '0'
  const top = side('padding-top', (p) => p[0])
  const right = side('padding-right', (p) => p[1] ?? p[0])
  const bottom = side('padding-bottom', (p) => p[2] ?? p[0])
  const left = side('padding-left', (p) => p[3] ?? p[1] ?? p[0])
  return `padding: ${top} ${right} ${bottom} ${left}`
}

/** The properties an Excel cell needs, in the order the editor emits them. */
export const CELL_KEEP = [
  'background',
  'background-color',
  'border',
  'border-top',
  'border-right',
  'border-bottom',
  'border-left',
  'vertical-align',
  'font-weight',
  'font-style',
  'font-family',
  'font-size',
  'color',
  'text-align',
  'white-space',
]

/** Per-caller policy for the shared cell resolver. The list row and the editor differ only here. */
export interface CellResolveOptions {
  /** Excel's fill is information; any other table's background is a source band (list-only gate). */
  keepFill: boolean
  /** The list clamps to its 10-15px band; the editor keeps Excel's exact point size. */
  fontSize: 'clamp' | 'exact'
  /** Borders pass through raw (editor) or normalised (list row). */
  borders: 'raw' | 'normalize'
  /** The editor expands Excel's 3-side padding rule to all four sides; the row keeps what Excel wrote. */
  expandPadding: boolean
  /** Row height belongs to the `tr`: a `td`/`th`-level height is dropped so it cannot fight the row. */
  dropDataCellHeight: boolean
  /** Element tag, for the data-cell height rule. */
  tag: string
  /** Iteration order: source order (list) or CELL_KEEP (editor). */
  props: readonly string[]
}

/**
 * One shared cell resolver for the list row and the editor. The validation rules live here once
 * (reset filtering, fill/font/border normalisation); each caller keeps only its own policy flags
 * plus the list's ink-contrast post-pass, which stays in rich.tsx because it needs a canvas probe.
 * Returns ordered pairs; callers join them into their own style string.
 */
export function resolveCellStyle(decls: Decls, opts: CellResolveOptions): Array<[string, string]> {
  const out: Array<[string, string]> = []
  const push = (prop: string, value: string | null) => {
    if (value) out.push([prop, value])
  }
  for (const prop of opts.props) {
    const raw = decls.get(prop)
    if (!raw || !SAFE_VALUE.test(raw)) continue
    const val = raw.trim()
    // A reset says "no custom border", not "draw no border": dropped on every border property,
    // but only that declaration — a cell that also declares a real side keeps it.
    if ((prop === 'border' || prop.startsWith('border-')) && BORDER_RESET.test(val)) continue
    if (prop === 'background' || prop === 'background-color') {
      if (!opts.keepFill) continue
      push('background-color', normalizeFill(raw))
      continue
    }
    if (prop === 'font-size') {
      if (opts.fontSize === 'clamp') {
        push(prop, clampFontSize(raw))
      } else {
        const match = /^(\d+(?:\.\d+)?)\s*pt$/i.exec(val)
        push(prop, match ? `${Math.round(parseFloat(match[1]) * (4 / 3) * 100) / 100}px` : raw)
      }
      continue
    }
    if (prop === 'font-weight') {
      push(prop, mapFontWeight(raw))
      continue
    }
    if (prop === 'font-family') {
      const family = mapFontFamily(raw)
      if (family) push(prop, family)
      continue
    }
    if (prop === 'font-style' || prop === 'text-align' || prop === 'text-decoration' || prop === 'white-space' || prop === 'color') {
      push(prop, mapTextProp(prop, raw))
      continue
    }
    if (prop === 'width') {
      // Excel's width is a floor, not a ceiling: both views carry it as `min-width`.
      push('min-width', toCssLength(raw))
      continue
    }
    if (prop === 'height') {
      if (opts.dropDataCellHeight && (opts.tag === 'td' || opts.tag === 'th')) continue
      push(prop, toCssLength(raw))
      continue
    }
    if (prop === 'min-width') {
      push(prop, toCssLength(raw))
      continue
    }
    if (prop === 'border' || prop.startsWith('border-')) {
      push(prop, opts.borders === 'normalize' ? normalizeBorder(raw) : raw)
      continue
    }
    push(prop, raw)
  }
  if (opts.expandPadding) {
    const padding = buildPadding(decls)
    if (padding) {
      const at = padding.indexOf(':')
      out.push([padding.slice(0, at).trim(), padding.slice(at + 1).trim()])
    }
  }
  return out
}

/** Excel's declared column width in whole pixels, or null. The editor carries it as a `min-width` attribute. */
export function resolveCellMinWidth(decls: Decls): number | null {
  const raw = decls.get('width')
  if (!raw) return null
  const css = toCssLength(raw)
  if (!css) return null
  const px = /^(\d+(?:\.\d+)?)px$/.exec(css)
  return px ? Math.round(parseFloat(px[1])) : null
}

/** Word font sizes arrive in pt; the list row has a functional 10-15 px floor/ceiling. */
export function clampFontSize(value: string): string | null {
  const match = /^(\d+(?:\.\d+)?)\s*(pt|px|em|rem|%)?$/i.exec(value.trim())
  if (!match) return null
  const number = parseFloat(match[1])
  const unit = (match[2] ?? 'px').toLowerCase()
  const px = unit === 'pt' ? number * (4 / 3) : unit === 'em' || unit === 'rem' ? number * 13 : unit === '%' ? (number * 13) / 100 : number
  return `${Math.round(Math.min(15, Math.max(10, px)))}px`
}

export function mapFontWeight(value: string): string | null {
  if (/^(bold|bolder|[6-9]00)$/i.test(value)) return '600'
  if (/^(normal|lighter|[1-4]00)$/i.test(value)) return '400'
  if (value === '500') return '500'
  return null
}

/**
 * Excel writes `border:.5pt solid windowtext`; a browser understands `0.5pt solid windowtext` but
 * the shorthand's colour keyword matters (windowtext = the system text colour, i.e. the ink).
 * Rewrite it to an explicit colour so a dark-mode row does not draw an invisible rule.
 */
export function normalizeBorder(value: string): string | null {
  const trimmed = value.trim()
  if (/^none$/i.test(trimmed)) return 'none'
  // Normalise the space that Excel sometimes omits: ".5pt solid windowtext" -> ".5pt solid windowtext"
  const parts = trimmed.split(/\s+/)
  if (parts.length < 2) return null
  const width = parts[0].replace(/^\./, '0.')
  const style = parts[1].toLowerCase()
  if (!/^(none|hidden|dotted|dashed|solid|double|groove|ridge|inset|outset)$/.test(style)) return null
  if (style === 'none' || style === 'hidden') return 'none'
  const color = parts.length >= 3 ? parts.slice(2).join(' ') : 'var(--divider)'
  return `${width} ${style} ${color}`
}

/** Excel widths/heights arrive in pt; a cell needs a CSS length it can use. */
export function toCssLength(value: string): string | null {
  const match = /^(\d+(?:\.\d+)?)\s*(pt|px|in|cm|mm|em|rem|%)?$/i.exec(value.trim())
  if (!match) return null
  const number = parseFloat(match[1])
  const unit = (match[2] ?? 'px').toLowerCase()
  if (unit === 'pt') return `${Math.round(number * (4 / 3) * 100) / 100}px`
  if (unit === 'px') return `${number}px`
  return `${number}${unit}`
}

/**
 * Excel's standard palette, written as a bare colour name: `.xl67 {background:red}`.
 * Picking a swatch in Excel writes the NAME, not a hex literal, so a name-only allow-list is what
 * makes a red-filled cell survive — measured on clip 59, whose fill was silently dropped.
 * `windowtext`/`window` are CSS system colours (the ink/paper of the current theme), so they pass
 * through and stay correct in dark mode instead of being frozen to a light-mode hex.
 */
const NAMED_FILLS = new Set([
  'black', 'white', 'red', 'green', 'blue', 'yellow', 'magenta', 'cyan',
  'gray', 'grey', 'silver', 'maroon', 'navy', 'teal', 'lime', 'aqua', 'fuchsia',
  'olive', 'purple', 'orange', 'windowtext', 'window',
])

/**
 * A fill colour in a form a browser will paint.
 *
 * Excel writes `background:#D9D9D9`, `background:#FFF` and `background:red` — all valid CSS. They
 * must NOT be routed through a canvas probe: that normalises `#FFF` and cannot resolve a keyword,
 * so every keyword fill was being dropped. Only the forms Excel actually emits are accepted.
 */
export function normalizeFill(value: string): string | null {
  const trimmed = value.trim()
  if (/^#[0-9a-f]{3}$/i.test(trimmed)) return trimmed
  if (/^#[0-9a-f]{6}$/i.test(trimmed)) return trimmed
  if (/^#[0-9a-f]{8}$/i.test(trimmed)) return trimmed
  if (/^rgba?\([\d\s.,%]+\)$/i.test(trimmed)) return trimmed
  if (/^hsla?\([\d\s.,%]+\)$/i.test(trimmed)) return trimmed
  if (NAMED_FILLS.has(trimmed.toLowerCase())) return trimmed
  return null
}

/**
 * Excel's default workbook font in a face this machine can actually render.
 *
 * Excel 365 writes "Aptos Narrow" on every cell and computes column widths from ITS metrics. Aptos is
 * not installed on every machine (it was missing on the owner's), so the browser fell back to a wider
 * sans face: the same number measured 94px instead of 83px, and a 90px cell clipped the last digit.
 * That is the "column width / ####" bug — not a width bug at all.
 *
 * Calibri is the metric-compatible predecessor shipped with Windows/Office and measures within 2% of
 * Aptos Narrow, so substituting it keeps Excel's layout instead of overflowing it.
 */
const EXCEL_FONT_SUBSTITUTES: Record<string, string> = {
  'aptos narrow': 'Calibri',
  aptos: 'Calibri',
  'aptos display': 'Calibri',
}

export function mapFontFamily(value: string): string | null {
  const first = value.split(',')[0].trim().replace(/^["']|["']$/g, '')
  const substitute = EXCEL_FONT_SUBSTITUTES[first.toLowerCase()]
  if (!substitute) return value
  // Keep the original after the substitute: another machine that has Aptos uses it there.
  return `${substitute}, ${value}`
}
