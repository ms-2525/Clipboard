import { test, expect } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'

/**
 * Excel grid fidelity, on REAL Excel bytes.
 *
 * `?mock=excel` serves two captures lifted verbatim from the owner's clip.db (ids 53 and 51). They
 * carry exactly what a real copy carries: every look in a `<style>` class (`.xlNN`), never inline CSS
 * (verified: 21 class rules, 0 inline fills), plus `<col width>` / `<tr height>`, and a narrow column
 * whose cell text is literally `########`.
 *
 * Before the fix all of this was discarded — the row sanitizer drops `<style>` and read only inline
 * CSS, so every fill, rule and cell width came back as plain unstyled text.
 *
 * Row order is newest-first, so:
 *   row 0 = capture 53 — no fills in its own classes, but bordered, centred, 48pt columns, ########
 *   row 1 = capture 51 — the dense case: #D9D9D9/#CAEDFB/#DAF2D0/#FBE2D5 fills + rules
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=excel'

const filled = (bg: string) => bg !== 'rgba(0, 0, 0, 0)' && bg !== 'transparent'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('a real Excel row paints its class-based cell fills and rules', async ({ page }) => {
  // Capture 51 is the dense grid: `.xl67 {background:#D9D9D9; border:.5pt solid windowtext}` etc.
  const dense = page.locator('.row').nth(1)
  const cells = dense.locator('table td')
  await expect(cells.first()).toBeVisible()

  const styles = await cells.evaluateAll((nodes) =>
    nodes.map((node) => {
      const style = getComputedStyle(node as HTMLElement)
      return {
        background: style.backgroundColor,
        borderWidth: style.borderTopWidth,
        borderStyle: style.borderTopStyle,
      }
    }),
  )

  const fills = styles.filter((s) => filled(s.background))
  expect(fills.length, 'Excel fills must survive into the row').toBeGreaterThan(0)
  // #D9D9D9 is 217,217,217 — the header band Excel writes for a selected grid.
  expect(fills.map((s) => s.background)).toContain('rgb(217, 217, 217)')

  const ruled = styles.filter((s) => s.borderStyle === 'solid' && parseFloat(s.borderWidth) > 0)
  expect(ruled.length, 'Excel cell rules must survive into the row').toBeGreaterThan(0)
})

test('the narrow column keeps the hashed cell, its Excel width and its centring', async ({ page }) => {
  // Capture 53: the ###### column is `class=xl67 align=center width=64 style='width:48pt'`.
  const narrow = page.locator('.row').first()
  const hashed = narrow.locator('table td', { hasText: '########' }).first()
  await expect(hashed).toBeVisible()

  const box = await hashed.evaluate((node) => {
    const style = getComputedStyle(node as HTMLElement)
    return {
      width: Math.round(node.getBoundingClientRect().width),
      textAlign: style.textAlign,
      borderWidth: style.borderTopWidth,
    }
  })
  // A 48pt column is ~64px: the width must come from Excel, not collapse to the text.
  expect(box.width).toBeGreaterThanOrEqual(60)
  expect(box.textAlign, 'Excel centred that cell').toContain('center')
  expect(parseFloat(box.borderWidth), 'the hashed cell is bordered in Excel').toBeGreaterThan(0)

  // And the column keeps its declared width, so the grid does not re-flow.
  const colWidth = await narrow.locator('table col').first().evaluate((node) =>
    Math.round(node.getBoundingClientRect().width),
  )
  expect(colWidth).toBeGreaterThanOrEqual(60)
})

test('the editor opens the real Excel grid with its fills and keeps them after a real edit+save', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  // Select the dense capture (row 1) before opening the editor.
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()

  const cells = overlay.locator('.ProseMirror table td')
  await expect(cells.first()).toBeVisible()

  const before = await cells.evaluateAll((nodes) =>
    nodes.map((node) => getComputedStyle(node as HTMLElement).backgroundColor),
  )
  expect(before.filter(filled).length, 'the editor must show the Excel fills, not a bare table').toBeGreaterThan(0)

  // A real edit makes the document dirty, so the save path actually runs.
  await cells.first().click()
  await page.keyboard.type('X')
  await expect(overlay.getByText('Unsaved changes').first()).toBeVisible()

  await page.keyboard.press('ControlOrMeta+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  // Reopen: the fill must still be there (a dropped class would be silently persisted away).
  await page.keyboard.press('F2')
  await expect(overlay.locator('.ProseMirror table td').first()).toBeVisible()
  const after = await overlay.locator('.ProseMirror table td').evaluateAll((nodes) =>
    nodes.map((node) => getComputedStyle(node as HTMLElement).backgroundColor),
  )
  expect(after.filter(filled).length, 'a save must not lose the Excel fills').toBeGreaterThan(0)
  await page.keyboard.press('Escape')
})

test('the dense capture keeps every cell and its multi-column shape', async ({ page }) => {
  const dense = page.locator('.row').nth(1)
  const cells = dense.locator('table td')
  await expect(cells.first()).toBeVisible()
  // 4 columns x 8 rows in the real capture.
  expect(await cells.count()).toBeGreaterThanOrEqual(32)

  // Distinct column widths prove `<col>` survived rather than being flattened to one size.
  const widths = await dense.locator('table td').evaluateAll((nodes) =>
    Array.from(new Set(nodes.slice(0, 4).map((node) => Math.round(node.getBoundingClientRect().width)))),
  )
  expect(widths.length, 'columns must keep distinct Excel widths').toBeGreaterThan(1)
})

/**
 * The owner's own report, on his own Book2 bytes.
 *
 * Capture 59 is the range he copied: Excel declared `border:none` on every cell and no rule anywhere,
 * so the row rendered as loose numbers with no cell boundaries — "when i copy from excel the cells are
 * not showing". The same reset was carried into the editor as an inline style, which overrode the
 * editor's own cell border, so the grid lost its lines there too.
 *
 * Row order is newest-first, so capture 59 is row 2 and capture 57 is row 3.
 */
const borderless = (page: import('@playwright/test').Page) => page.locator('.row').nth(2)
const singleColumn = (page: import('@playwright/test').Page) => page.locator('.row').nth(4)

test('a real Excel grid that declares no borders still shows its cells in the row', async ({ page }) => {
  const row = borderless(page)
  const cells = row.locator('table td')
  await expect(cells.first()).toBeVisible()
  // 2 columns x 4 rows: the values he pasted (101 102 / 201 202 / 301 302 / 401 402).
  await expect(cells).toHaveCount(8)

  const ruled = await cells.evaluateAll((nodes) =>
    nodes.every((node) => {
      const style = getComputedStyle(node as HTMLElement)
      return style.borderTopStyle === 'solid' && parseFloat(style.borderTopWidth) > 0
    }),
  )
  expect(ruled, 'every cell of a borderless Excel grid needs a visible rule').toBe(true)

  // The header cell's fill is the one look Excel DID declare for this capture (`.xl67 {background:red}`).
  const first = await cells.first().evaluate((node) => getComputedStyle(node as HTMLElement).backgroundColor)
  expect(first, 'Excel named the fill `red`; a keyword must survive, not only #hex').toBe('rgb(255, 0, 0)')
})

test('the same grid keeps its cell boundaries when opened in the editor', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()

  const cells = overlay.locator('.ProseMirror table td')
  await expect(cells.first()).toBeVisible()
  await expect(cells).toHaveCount(8)

  const ruled = await cells.evaluateAll((nodes) =>
    nodes.every((node) => {
      const style = getComputedStyle(node as HTMLElement)
      return style.borderTopStyle === 'solid' && parseFloat(style.borderTopWidth) > 0
    }),
  )
  expect(ruled, 'Excel `border:none` must not erase the editor cell border').toBe(true)
  await page.keyboard.press('Escape')
})

test('a narrow single-column copy widens instead of clipping its text', async ({ page }) => {
  // Capture 52: one 48pt (64px) column holding "Money received on 13 June 20". Excel spills that text
  // across the empty neighbours; a fixed width would cut it at 64px — "the width of the column is not
  // proper it is too small".
  const row = singleColumn(page)
  const cells = row.locator('table td')
  await expect(cells.first()).toBeVisible()

  const widths = await cells.evaluateAll((nodes) =>
    nodes.map((node) => ({
      width: Math.round(node.getBoundingClientRect().width),
      clipped: node.scrollWidth > node.clientWidth + 1,
    })),
  )
  expect(widths[0].width, 'the column must outgrow Excel 48pt to fit a long value').toBeGreaterThan(70)
  expect(widths.filter((w) => w.clipped), 'no cell may cut its own text').toHaveLength(0)
})

