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
import { CELL_KEEP, readStyleSheet, resolveCellMinWidth, resolveCellStyle, resolveDecls } from './clipStyles'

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
 * The inline CSS for one td/th, from its class chain and its own style attribute.
 * Validation lives in `resolveCellStyle` (clipStyles.ts), shared with the list row; the policy
 * here is the editor's (exact point sizes, raw borders, expanded padding, row-owned height).
 */
function cellCss(el: HTMLElement): string | null {
  const decls = resolveDecls(el, activeSheet)
  if (decls.size === 0) return null
  const pairs = resolveCellStyle(decls, {
    keepFill: true,
    fontSize: 'exact',
    borders: 'raw',
    expandPadding: true,
    dropDataCellHeight: true,
    tag: el.tagName.toLowerCase(),
    props: CELL_KEEP,
  })
  return pairs.length > 0 ? pairs.map(([prop, value]) => `${prop}: ${value}`).join('; ') : null
}

/** Excel's declared column width in whole pixels, or null when the cell carries none. */
function cellWidth(el: HTMLElement): number | null {
  return resolveCellMinWidth(resolveDecls(el, activeSheet))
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
