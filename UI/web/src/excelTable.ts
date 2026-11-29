/**
 * Excel grid fidelity for the editor.
 *
 * Excel writes every cell's look as a class in a <style> block (`.xl67 {background:#D9D9D9;
 * border:.5pt solid windowtext; font-size:10pt}`) and gives the cell only `class=xl67`. TipTap's
 * TableCell keeps colspan/rowspan/colwidth/align and nothing else, so opening an Excel clip in the
 * editor silently dropped every fill, rule and font the user copied — the grid came back as bare
 * text, and Save then persisted that loss.
 *
 * These subclasses resolve the class chain once (clipStyles.ts) and carry the result on a `cellStyle`
 * attribute, which round-trips through parseHTML/renderHTML. `cellWidth` carries Excel's per-column
 * `width` so a narrow column stays narrow (this is also what makes `########` read correctly: Excel
 * emits the hashes as the cell text, and they only mean "too narrow" when the width is honoured).
 */
import { TableCell, TableHeader, TableRow } from '@tiptap/extension-table'
import { mapFontFamily, normalizeFill, readStyleSheet, resolveDecls, SAFE_VALUE, toCssLength } from './clipStyles'

/** The properties an Excel cell needs, in the order a browser should receive them. */
const CELL_KEEP = [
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

const PADDING_PROPS = ['padding', 'padding-top', 'padding-right', 'padding-bottom', 'padding-left']

/** A `<style>` block shared by one parse: Excel puts the same classes on every cell. */
let activeSheet = readStyleSheet('')

/**
 * Reads the style block out of the surrounding document once, so each cell's class resolves.
 * Called from the editor before a body is parsed.
 */
export function primeSheetFrom(html: string): void {
  activeSheet = readStyleSheet(html)
}

/**
 * Excel's four padding sides as one declaration.
 *
 * Excel writes `padding-top/right/left:1px` and never a bottom value. Passing only those three through
 * left the editor stylesheet's `padding: 6px 8px` bottom half in place, so every cell grew to 39px
 * where the sheet is ~19px — the "cell heights do not match Excel" symptom, measured. Emitting all
 * four sides from Excel's own rule removes the stylesheet default instead of inheriting half of it.
 */
function paddingDecl(decls: Map<string, string>): string | null {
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

/** The inline CSS for one td/th, from its class chain and its own style attribute. */
function cellCss(el: HTMLElement): string | null {
  const decls = resolveDecls(el, activeSheet)
  if (decls.size === 0) return null
  const out: string[] = []
  for (const prop of CELL_KEEP) {
    const raw = decls.get(prop)
    if (!raw || !SAFE_VALUE.test(raw)) continue
    // Excel's base `td` rule says `border:none` on EVERY cell, and the newer generator repeats the
    // reset inline (`border-style:none`). That is not a cell's look, it is the absence of one: emitted
    // as inline CSS it overrode the editor's own cell rule and the whole grid lost its boundaries.
    if (prop === 'border' && /^(none|hidden|0)$/i.test(raw.trim())) continue
    // A fill must be a real colour, and `background` is a shorthand that could reset it later.
    if (prop === 'background' || prop === 'background-color') {
      const fill = normalizeFill(raw)
      if (fill) out.push(`background-color: ${fill}`)
      continue
    }
    if (prop === 'font-size') {
      const match = /^(\d+(?:\.\d+)?)\s*pt$/i.exec(raw.trim())
      // Keep Excel's own point size in the editor (it is a document view, not a 14 px row).
      if (match) {
        out.push(`font-size: ${Math.round(parseFloat(match[1]) * (4 / 3) * 100) / 100}px`)
        continue
      }
    }
    if (prop === 'font-family') {
      // Excel sized this column for Aptos; a machine without it needs a metric-compatible face or
      // the number clips by a character. See EXCEL_FONT_SUBSTITUTES in clipStyles.
      const family = mapFontFamily(raw)
      if (family) out.push(`font-family: ${family}`)
      continue
    }
    out.push(`${prop}: ${raw}`)
  }
  const padding = paddingDecl(decls)
  if (padding) out.push(padding)
  return out.length > 0 ? out.join('; ') : null
}

/** Excel's declared column width in whole pixels, or null when the cell carries none. */
function cellWidth(el: HTMLElement): number | null {
  const raw = resolveDecls(el, activeSheet).get('width')
  if (!raw) return null
  const css = toCssLength(raw)
  if (!css) return null
  const px = /^(\d+(?:\.\d+)?)px$/.exec(css)
  return px ? Math.round(parseFloat(px[1])) : null
}

const cellStyleAttr = {
  default: null as string | null,
  parseHTML: (element: HTMLElement) => cellCss(element),
  renderHTML: (attributes: Record<string, unknown>) => {
    const style = attributes.cellStyle
    return typeof style === 'string' && style ? { style } : {}
  },
}

const cellWidthAttr = {
  default: null as number | null,
  parseHTML: (element: HTMLElement) => cellWidth(element),
  renderHTML: (attributes: Record<string, unknown>) => {
    const width = attributes.cellWidth
    // A MINIMUM, not a fixed width. Excel's column width is how wide the column is when its content
    // fits; when the content is wider (a copied-only "Remarks" column is 48pt holding long sentences)
    // Excel spills the text over the empty neighbours. A fixed `width` capped the column at 64px and
    // every value was cut off — the reported "column too small and not expandable".
    return typeof width === 'number' ? { style: `min-width: ${width}px` } : {}
  },
}

/**
 * A table cell that keeps Excel's formatting. Both attributes are additive: a clip without them
 * behaves exactly like the stock cell (the defaults are null).
 */
export const ExcelTableCell = TableCell.extend({
  addAttributes() {
    return {
      ...this.parent?.(),
      cellStyle: cellStyleAttr,
      cellWidth: cellWidthAttr,
    }
  },
})

export const ExcelTableHeader = TableHeader.extend({
  addAttributes() {
    return {
      ...this.parent?.(),
      cellStyle: cellStyleAttr,
      cellWidth: cellWidthAttr,
    }
  },
})

/**
 * Excel states the height on every row (`<tr height=19 style='height:14.5pt'>`). TipTap's table row
 * keeps none of it, so the editor sized rows by content instead of the sheet. Carrying it makes the
 * grid keep Excel's vertical proportions (a deliberately tall row stays tall).
 */
export const ExcelTableRow = TableRow.extend({
  addAttributes() {
    return {
      ...this.parent?.(),
      rowHeight: {
        default: null as number | null,
        parseHTML: (element: HTMLElement) => {
          const raw = element.getAttribute('style') ?? ''
          const fromStyle = /height\s*:\s*([\d.]+)\s*pt/i.exec(raw)
          if (fromStyle) return Math.round(parseFloat(fromStyle[1]) * (4 / 3))
          const attr = element.getAttribute('height')
          return attr && /^\d+$/.test(attr) ? Number(attr) : null
        },
        renderHTML: (attributes: Record<string, unknown>) => {
          const height = attributes.rowHeight
          return typeof height === 'number' ? { style: `height: ${height}px` } : {}
        },
      },
    }
  },
})
