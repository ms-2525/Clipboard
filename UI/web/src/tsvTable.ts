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
 * Quoting: a producer that quotes a cell (Excel does, when the cell holds a tab or a line break) also
 * supplies `HTML Format`, so it takes the HTML table path above and never reaches this function. A
 * payload that reaches here has no tabs or line breaks inside a cell, so splitting on the separators
 * is exact. Cells and rows are built through the DOM, so text can never be read as markup.
 */

/** The payload's rows of cells, or null when it carries no cell separator (so it is prose). */
export function rowsOf(text: string): string[][] | null {
  if (!text || !text.includes('\t')) return null
  const lines = text.split(/\r\n|\r|\n/)
  // A payload ends with one line break; that terminator does not add an empty row.
  if (lines.length > 0 && lines[lines.length - 1] === '') lines.pop()
  if (lines.length === 0) return null
  return lines.map((line) => line.split('\t'))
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
