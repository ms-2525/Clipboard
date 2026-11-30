import { test, expect } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'

/**
 * Cell text with NO HTML table beside it (`?mock=tsv`).
 *
 * A spreadsheet copy normally carries `HTML Format`, and the row/editor already render that table.
 * This suite covers the payload that has ONLY tab-separated text: a TSV copy out of a terminal or
 * editor, or a spreadsheet whose HTML blob was over the clip budget. Those used to render as
 * paragraphs, where a tab lands on the browser's default 8-character stop and values no longer sit
 * under their own headers.
 *
 * The rule under test is the payload's own shape (UI\web\src\tsvTable.ts): two or more rows of the
 * same cell count are a table; a ragged, tab-indented block is not.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=tsv'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('a tab-separated row with no HTML renders as a real table', async ({ page }) => {
  const grid = page.locator('.row').first()
  const table = grid.locator('table')
  await expect(table).toBeVisible()
  // 3 rows x 3 columns, exactly the payload: the empty Feb amount is still a cell.
  await expect(table.locator('tr')).toHaveCount(3)
  await expect(table.locator('td')).toHaveCount(9)
  await expect(table).toContainText('Month')
  await expect(table).toContainText('Remarks')
  await expect(table).toContainText('Unpaid')
})

test('cells keep their own column, including the empty one', async ({ page }) => {
  const table = page.locator('.row').first().locator('table')
  // The header sits above its own column: Month/Amount/Remarks start where the data starts.
  const header = table.locator('tr').first().locator('td')
  const feb = table.locator('tr').nth(2).locator('td')
  const headerX = await header.evaluateAll((cells) => cells.map((cell) => Math.round(cell.getBoundingClientRect().left)))
  const febX = await feb.evaluateAll((cells) => cells.map((cell) => Math.round(cell.getBoundingClientRect().left)))
  expect(febX).toEqual(headerX)
  // The middle cell of the Feb row really is empty, not merged away.
  await expect(feb.nth(1)).toHaveText('')
})

test('tab-indented code stays text, not a table', async ({ page }) => {
  const code = page.locator('.row').nth(1)
  await expect(code).toContainText('if (ready)')
  await expect(code.locator('table')).toHaveCount(0)
})

test('the editor keeps the spaces a plain clip was copied with', async ({ page }) => {
  const code = page.locator('.row').nth(1)
  await code.click()
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay).toBeVisible()
  const lines = overlay.locator('.ProseMirror p')
  await expect(lines).toHaveCount(4)
  const texts = await lines.evaluateAll((nodes) => nodes.map((node) => node.textContent))
  expect(texts.slice(0, 3)).toEqual(['\tif (ready) {', '\t\trun()', '\t}'])
  const indent = await lines.first().evaluate((paragraph) => {
    const text = paragraph.firstChild
    const word = paragraph.textContent ?? ''
    const at = word.indexOf('i')
    if (!text || at < 0) return 0
    const range = document.createRange()
    range.setStart(text, at)
    range.setEnd(text, at + 1)
    return range.getBoundingClientRect().left - paragraph.getBoundingClientRect().left
  })
  expect(indent).toBeGreaterThan(20)
})

test('the editor footer names the same totals as the list row', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  const foot = overlay.locator('.editor-foot .t-meta').first()
  // Row 0 is the 3x3 grid: the footer names its shape, exactly like the list banner.
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()
  await expect(foot).toContainText('3 rows × 3 columns')
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
  // Row 1 is tab-indented code, not a table: the footer names lines instead.
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()
  await expect(foot).toContainText('lines')
  await expect(foot).not.toContainText('columns')
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('a TSV clip opens in the editor as a grid and saves its columns back as tabs', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  // Row 0 (the rectangular fixture) is already selected on load; no arrow press needed.
  await expect(page.locator('.row.selected')).toContainText('Month')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()
  const cells = overlay.locator('.ProseMirror table td')
  await expect(cells).toHaveCount(9)
  // Edit a cell in place, then save: the grid has to survive as tabs, not collapse to paragraphs.
  await cells.first().click()
  await page.keyboard.type('Q')
  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
  // Reopened: still 3x3 with the edit, so the save wrote TSV and it round-tripped as a table.
  // The caret landed mid-word, so the cell reads MoQnth — the point is that Q is in THAT cell.
  await page.keyboard.press('F2')
  await expect(overlay.locator('.ProseMirror table td')).toHaveCount(9)
  await expect(overlay.locator('.ProseMirror table td').first()).toHaveText('MoQnth')
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})
