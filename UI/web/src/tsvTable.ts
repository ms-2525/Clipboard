/**
 * Tab-separated clipboard text -> a real `<table>`.
 *
 * Excel, Word, Google Sheets and web pages all put a real table in the clipboard's HTML, and the
 * browser's own table layout aligns those cells — that path already exists (rich.tsx -> .clip-rich
 * table). This is only for the remaining case: cell text with NO HTML table beside it (a TSV copy
 * out of an editor, a terminal, or a spreadsheet whose HTML blob was over the clip budget).
 *
 * Rendering those as paragraphs is what lost the columns: a tab in flow text lands on the browser's
 * default 8-character tab stops, so values never sit under their own headers. Handing the cells to a
 * real table lets the browser do the measuring — no padded-width arithmetic of our own.
 *
 * Quoting: Excel quotes a cell that holds a tab or a line break (Alt+Enter headers such as
 * "Additions 1st Half\n(upto 03/10)"), so a naive split on newlines counts one header as two rows
 * and reads the column count from the first fragment only. The parser below follows the same
 * quoting rule as Core\ClipExport.ParseRows, so the list row, the editor and the toast agree.
 * Cells and rows are built through the DOM, so text can never be read as markup.
 */

/** Excel only quotes a field that holds a tab or a line break; the first unescaped quote must close it. A span with both a tab and a CR crosses a row end, so the opener was literal data (ditto marks). */
function hasClosingQuote(s: string, open: number): boolean {
  let quotedContent = false
  let tab = false
  let cr = false
  for (let i = open + 1; i < s.length; i++) {
    const c = s[i]
    if (c === '\t') tab = true
    if (c === '\r') cr = true
    if (tab && cr) return false
    if (c === '\t' || c === '\r' || c === '\n') quotedContent = true
    if (c !== '"') continue
    if (i + 1 < s.length && s[i + 1] === '"') { i++; continue }
    const next = i + 1 === s.length ? '' : s[i + 1]
    return quotedContent && (next === '' || next === '\t' || next === '\r' || next === '\n')
  }
  return false
}

/** Clipboard TSV -> rows of cells, quote-aware. Mirrors Core\ClipExport.ParseRows. */
export function parseTableRows(s: string): string[][] {
  const rows: string[][] = []
  let row: string[] = []
  let field = ''
  let i = 0
  let rowHasContent = false
  while (i < s.length) {
    const c = s[i]
    if (c === '"' && field.length === 0 && hasClosingQuote(s, i)) {
      i++
      while (i < s.length) {
        if (s[i] === '"') {
          if (i + 1 < s.length && s[i + 1] === '"') { field += '"'; i += 2; continue }
          i++
          break
        }
        field += s[i]
        i++
      }
      rowHasContent = true
      continue
    }
    if (c === '\t') {
      row.push(field)
      field = ''
      rowHasContent = true
      i++
      continue
    }
    if (c === '\r' || c === '\n') {
      row.push(field)
      field = ''
      rows.push(row)
      row = []
      rowHasContent = false
      i += (c === '\r' && i + 1 < s.length && s[i + 1] === '\n') ? 2 : 1
      continue
    }
    field += c
    rowHasContent = true
    i++
  }
  // A single trailing line break ends the last row; it does not add an empty one.
  if (rowHasContent || field.length > 0 || row.length > 0) {
    row.push(field)
    rows.push(row)
  }
  return rows
}

/** Logical shape: rows are Excel rows (a quoted line break stays one cell), cols is the widest row. */
export function tableShape(text: string): { rows: number; cols: number } {
  if (!text) return { rows: 0, cols: 0 }
  if (!text.includes('"')) {
    const lines = text.split(/\r\n|\r|\n/)
    if (lines.length > 0 && lines[lines.length - 1] === '') lines.pop()
    if (lines.length === 0) return { rows: 0, cols: 0 }
    // The widest line, not the first: Excel trims trailing empty cells per row, so the first
    // line is often shorter than the sheet and reading only it undercounted the columns.
    let maxTabs = 0
    for (const line of lines) {
      const tabs = line.split('\t').length - 1
      if (tabs > maxTabs) maxTabs = tabs
    }
    return { rows: lines.length, cols: maxTabs > 0 ? maxTabs + 1 : 1 }
  }
  // Quoted text always takes the parser: a cell holding a line break stays one cell even
  // when the payload has no tabs, matching Core\LargeClipPolicy.Shape exactly.
  const rows = parseTableRows(text)
  if (rows.length === 0) return { rows: 0, cols: 0 }
  let widest = 0
  for (const row of rows) if (row.length > widest) widest = row.length
  return { rows: rows.length, cols: widest === 0 ? 1 : widest }
}

/** First maxRows LOGICAL rows, ending on a row boundary — never mid-cell. Preserves original bytes. */
export function takeTopTableRows(text: string, maxRows: number): string {
  if (!text || maxRows <= 0) return ''
  if (!text.includes('"')) {
    const lines = text.split(/\r\n|\r|\n/)
    const hadTrailing = lines.length > 0 && lines[lines.length - 1] === ''
    if (hadTrailing) lines.pop()
    if (lines.length <= maxRows) return text
    return lines.slice(0, maxRows).join('\n') + '\n'
  }
  let found = 0
  let i = 0
  let atFieldStart = true
  while (i < text.length) {
    const c = text[i]
    if (c === '"' && atFieldStart && hasClosingQuote(text, i)) {
      i++
      while (i < text.length) {
        if (text[i] === '"') {
          if (i + 1 < text.length && text[i + 1] === '"') { i += 2; continue }
          i++
          break
        }
        i++
      }
      atFieldStart = false
      continue
    }
    if (c === '\t') { atFieldStart = true; i++; continue }
    if (c === '\r' || c === '\n') {
      i += (c === '\r' && i + 1 < text.length && text[i + 1] === '\n') ? 2 : 1
      if (++found >= maxRows) return text.slice(0, i)
      atFieldStart = true
      continue
    }
    atFieldStart = false
    i++
  }
  return text
}

/** The payload's rows of cells, or null when it carries no cell separator (so it is prose). */
function rowsOf(text: string): string[][] | null {
  if (!text || !text.includes('\t')) return null
  const rows = parseTableRows(text)
  if (rows.length === 0) return null
  return rows
}

/**
 * True when the payload is a grid of cells rather than prose or code that happens to contain a tab.
 *
 * Two tests, both on the payload's own shape:
 *  - two or more rows, so a single tabbed sentence is not mistaken for a table;
 *  - at least one row holds two or more NON-EMPTY cells. A sheet always has such a row; pure tab
 *    indentation (a tab, then one word, on every line) never does, which is what keeps an indented
 *    code snippet as text.
 *
 * Raggedness is deliberately NOT a test: a short row is still a grid and the table pads it.
 * This mirrors Core\TextGrid.cs IsTabular, so the list row, the editor and the toast agree.
 */
export function isTableText(text: string): boolean {
  const rows = rowsOf(text)
  if (!rows || rows.length < 2) return false
  return rows.some((row) => row.filter((cell) => cell.length > 0).length >= 2)
}

/**
 * The same payload as `<table>` markup, or null when it is not tabular. Every cell keeps its own
 * text, including the empty ones: `a\t\tb` is three cells, and a blank row stays a blank row.
 */
export function tsvTableHtml(text: string): string | null {
  const rows = rowsOf(text)
  if (!rows) return null
  const table = document.createElement('table')
  // The row stylesheet already draws a ruled grid for this class; a generated table is a grid by
  // definition, so it reuses that rule instead of carrying a second one.
  table.className = 'rich-grid'
  const body = document.createElement('tbody')
  for (const row of rows) {
    const tr = document.createElement('tr')
    for (const cell of row) {
      const td = document.createElement('td')
      td.textContent = cell
      tr.append(td)
    }
    body.append(tr)
  }
  table.append(body)
  return table.outerHTML
}

/**
 * A list row's grid: only the top `maxRows` rows and first `maxCols` columns are parsed and built, so
 * a 25,000 x 100 head costs the same as a 10 x 10 one. `cut` says the payload has more than the markup.
 * Null when the text is not a grid (see `isTableText`, applied to the cut text).
 */
export function tsvPreviewHtml(text: string, maxRows: number, maxCols: number): { html: string; cut: boolean } | null {
  const top = takeTopTableRows(text, maxRows)
  // One parse shared by the grid test and the build: `isTableText` + `rowsOf` parsed the same
  // head twice, doubling the per-mount cost of every wide table row. Same rule as `isTableText`
  // (two rows, one holding two non-empty cells); tabless text parses to single-cell rows and fails it.
  const rows = parseTableRows(top)
  if (rows.length < 2 || !rows.some((row) => row.filter((cell) => cell.length > 0).length >= 2)) return null
  const table = document.createElement('table')
  table.className = 'rich-grid'
  const body = document.createElement('tbody')
  let cut = top.length < text.length
  for (const row of rows) {
    const tr = document.createElement('tr')
    if (row.length > maxCols) cut = true
    for (const cell of row.slice(0, maxCols)) {
      const td = document.createElement('td')
      td.textContent = cell
      tr.append(td)
    }
    body.append(tr)
  }
  table.append(body)
  return { html: table.outerHTML, cut }
}

// ---- document JSON -> the stored text plane ------------------------------------------------
// The editor's save writes two planes: HTML for the look, text for paste/search/.txt/CSV/.md.
// TipTap's getText drops a hard break (it only appends text nodes), and a <br> is exactly how Excel
// stores Alt+Enter inside a cell. These helpers walk the SAME document and keep every break.

/** The slice of a TipTap/ProseMirror JSON document these serializers read. */
export interface DocNodeJson {
  type?: string
  text?: string
  attrs?: Record<string, unknown>
  content?: DocNodeJson[]
}

/** The slice of a ProseMirror schema they need: which node types are blocks. */
export interface TextSchema {
  nodes: Record<string, { isBlock: boolean }>
}

/**
 * One node's words. A hard break is a line break; sibling blocks meet with exactly one '\n' (a
 * paragraph boundary, a list item boundary), never the stacked separators getText emits for
 * nested blocks.
 */
export function nodeTextOf(node: DocNodeJson | null | undefined, schema: TextSchema): string {
  if (!node) return ''
  if (typeof node.text === 'string') return node.text
  if (node.type === 'hardBreak') return '\n'
  const kids = Array.isArray(node.content) ? node.content : []
  return kids
    .map((child, index) => {
      const block = index > 0 && schema.nodes[child?.type ?? '']?.isBlock === true
      return (block ? '\n' : '') + nodeTextOf(child, schema)
    })
    .join('')
}

/**
 * The parser's quoting rule, reversed: quote exactly the cells holding a tab or a line break, and
 * double any inner quote. A cell that merely starts with a quote and holds neither is literal data,
 * so it stays unquoted — `parseTableRows` above reads both forms back to the same cell.
 */
export function tsvFieldOf(cell: string): string {
  return /[\t\r\n]/.test(cell) ? `"${cell.replace(/"/g, '""')}"` : cell
}

/**
 * One table as TSV lines. Merged cells are expanded into a full occupancy grid: the value sits in
 * the top-left slot, every slot it covers is an empty field, and a rowspan occupies the same column
 * in the following rows. Without this a colspan=2 cell made every later column shift left.
 */
export function tableTsvOf(table: DocNodeJson, schema: TextSchema): string {
  const grid: string[][] = []
  ;(table.content ?? []).forEach((row, at) => {
    const line = (grid[at] ??= [])
    let col = 0
    for (const cell of row.content ?? []) {
      if (cell?.type !== 'tableCell' && cell?.type !== 'tableHeader') continue
      while (line[col] !== undefined) col += 1
      const colspan = Math.max(1, Number(cell.attrs?.colspan) || 1)
      const rowspan = Math.max(1, Number(cell.attrs?.rowspan) || 1)
      for (let down = 0; down < rowspan; down += 1) {
        const covered = (grid[at + down] ??= [])
        for (let across = 0; across < colspan; across += 1) {
          covered[col + across] = down === 0 && across === 0 ? nodeTextOf(cell, schema) : ''
        }
      }
      col += colspan
    }
  })
  return grid.map((row) => row.map((cell) => tsvFieldOf(cell ?? '')).join('\t')).join('\n')
}

/**
 * The whole document as the stored text. Tables become quote-aware TSV; every other block keeps its
 * own line.
 *
 * This is a JSON walk, not `editor.getText()`: TipTap's getText inserts one blockSeparator per
 * nesting level (a heading followed by a list arrives as `heading\n\n\nitem`), which would put blank
 * lines inside a list and split an exported .md list into paragraphs. The walk emits exactly one
 * '\n' per block boundary and keeps a hard break as '\n'.
 */
export function documentTextOf(doc: DocNodeJson, schema: TextSchema): string {
  const top = Array.isArray(doc?.content) ? doc.content : []
  return top.map((node) => (node?.type === 'table' ? tableTsvOf(node, schema) : nodeTextOf(node, schema))).join('\n')
}
