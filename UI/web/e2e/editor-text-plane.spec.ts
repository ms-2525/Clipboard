import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'
import { isTableText, parseTableRows, tableTsvOf, tsvFieldOf } from '../src/tsvTable'

/**
 * The editor's STORED text plane (issue C1).
 *
 * The document's HTML is not the whole clip: plain paste, search, .txt and CSV export all read the
 * stored `text`. TipTap's getText drops a hard break (`<br>`), which is how Excel stores Alt+Enter,
 * and the old table writer ignored colspan/rowspan, so a merged cell shifted every later column.
 *
 * Every assertion below reads the text the mock would paste (mock.copy writes the stored body to the
 * clipboard), never the editor DOM alone. `?mock=excel` fixtures 62 and 63 are the Alt+Enter and
 * merged-cell captures, appended after the real ones so no existing row index moved.
 */
const PAGE_EXCEL = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=excel'
const PAGE_TSV = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=tsv'
const PAGE_DARK = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=darkband'

test.beforeEach(async ({ context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
})

/** The text plane the host stores: the selected row's copy path reads it, exactly like a plain paste. */
async function storedText(page: Page): Promise<string> {
  await page.keyboard.press('Enter')
  // A save toast may still be on screen; wait for the copy's own toast, not the first one.
  await expect(page.locator('.toast').filter({ hasText: 'Copied' })).toHaveCount(1)
  // Windows puts CRLF on the clipboard; the stored text plane is LF.
  const raw = await page.evaluate(() => navigator.clipboard.readText())
  return raw.replace(/\r\n/g, '\n')
}

test('an Excel Alt+Enter line break survives the save in the stored text', async ({ page }) => {
  await page.goto(PAGE_EXCEL)
  await page.waitForSelector('.row')
  for (let i = 0; i < 5; i++) await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected')).toContainText('Alt+Enter')
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay).toBeVisible()
  const cells = overlay.locator('.ProseMirror table td')
  // 3 rows x 2 columns; the header cell really carries a <br>, not two cells.
  await expect(cells).toHaveCount(6)
  await expect(cells.first().locator('br')).toHaveCount(1)

  // A real edit makes the document dirty, so the save path actually serializes.
  await cells.nth(2).click()
  await page.keyboard.press('End')
  await page.keyboard.type('!')
  await expect(overlay.getByText('Unsaved changes').first()).toBeVisible()
  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  const text = await storedText(page)
  // Quoted, because the cell holds a line break — the same rule the parser reads.
  expect(text).toContain('"Additions 1st Half\n(upto 03/10)"\tAmount')
  const rows = parseTableRows(text)
  expect(rows[0]).toEqual(['Additions 1st Half\n(upto 03/10)', 'Amount'])
  expect(rows[1]).toEqual(['January!', '1,200'])
  expect(rows[2]).toEqual(['February', '900'])
  expect(rows).toHaveLength(3)
})

test('merged cells keep every later column in place in the stored text', async ({ page }) => {
  await page.goto(PAGE_EXCEL)
  await page.waitForSelector('.row')
  for (let i = 0; i < 6; i++) await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected')).toContainText('merged cells')
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay).toBeVisible()
  const cells = overlay.locator('.ProseMirror table td')
  // colspan=2 and rowspan=2 are in the document, not flattened away.
  await expect(cells.first()).toHaveAttribute('colspan', '2')
  await expect(cells.filter({ hasText: 'Span2' })).toHaveAttribute('rowspan', '2')

  await cells.first().click()
  await page.keyboard.press('End')
  await page.keyboard.type('!')
  await expect(overlay.getByText('Unsaved changes').first()).toBeVisible()
  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  const rows = parseTableRows(await storedText(page))
  // A full occupancy grid: covered slots are empty fields, every real value keeps its own column.
  expect(rows).toEqual([
    ['Merged Header!', '', 'C3'],
    ['Span2', 'B2', 'C2'],
    ['', 'B3', 'C3b'],
    ['A4', 'B4', 'C4'],
  ])
})

test('a non-tabular rich clip saves paragraphs, not a table', async ({ page }) => {
  await page.goto(PAGE_DARK)
  await page.waitForSelector('.row')
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  await expect(body).toBeFocused()
  await page.keyboard.press('Control+End')
  await page.keyboard.type(' tail')
  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  const text = await storedText(page)
  // Paragraph boundaries are newlines, exactly what a .md/.txt export writes; no tabs anywhere.
  expect(text).not.toContain('\t')
  expect(text.split('\n')).toEqual([
    'Hour formats',
    'H — 24-hour format without leading zero',
    'HH — 24-hour format with leading zero tail',
  ])
  expect(isTableText(text)).toBe(false)
})

test('tab-indented code stays text when it is edited and saved', async ({ page }) => {
  await page.goto(PAGE_TSV)
  await page.waitForSelector('.row')
  await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected')).toContainText('Indented code')
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay).toBeVisible()
  const lines = overlay.locator('.ProseMirror p')
  await expect(lines).toHaveCount(4)
  await lines.nth(1).click()
  await page.keyboard.press('End')
  await page.keyboard.type('X')
  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  const text = await storedText(page)
  expect(text.startsWith('\tif (ready) {\n\t\trun()X\n\t}')).toBe(true)
  // One indented word per line is code, not a grid: the indentation is not read as columns.
  expect(isTableText(text)).toBe(false)
})

test('the TSV serializer parses back to the same cells', () => {
  type Cell = { type: string; text?: string; attrs?: Record<string, unknown>; content?: Cell[] }
  const cell = (text: string): Cell => ({
    type: 'tableCell',
    attrs: { colspan: 1, rowspan: 1 },
    content: [{ type: 'paragraph', content: [{ type: 'text', text }] }],
  })
  const schema = { nodes: { paragraph: { isBlock: true } } }
  const table: Cell = {
    type: 'table',
    content: [
      { type: 'tableRow', content: [cell('a\nb'), cell('say "hi"'), cell('5" tape')] },
      { type: 'tableRow', content: [cell(''), cell('x\ty'), cell('"leading quote')] },
    ],
  }
  const tsv = tableTsvOf(table, schema)
  // Only a real tab/line break is quoted; an inner quote is doubled only inside a quoted cell.
  expect(tsv).toBe('"a\nb"\tsay "hi"\t5" tape\n\t"x\ty"\t"leading quote')
  expect(parseTableRows(tsv)).toEqual([
    ['a\nb', 'say "hi"', '5" tape'],
    ['', 'x\ty', '"leading quote'],
  ])
  // A lone quote is literal data, never the start of a quoted field.
  expect(tsvFieldOf('"')).toBe('"')
  expect(parseTableRows(tsvFieldOf('"'))).toEqual([['"']])
})
