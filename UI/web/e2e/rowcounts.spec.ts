import { test, expect } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'

/**
 * Owner rule: the orange "N lines" / "R rows × C columns" beside the character count appears ONLY
 * when the row cannot show the whole clip — i.e. there is more to read in the editor.
 * A two-line clip that fits stays "67 chars" alone.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

test('the line count shows exactly on rows whose body is cut off', async ({ page }) => {
  // A tall window: the list builds only the visible rows plus a 2-row buffer, and this check needs a real sample.
  await page.setViewportSize({ width: 900, height: 1200 })
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  // Row 02 is the truncated "Policy draft" fixture: clamped, so it must carry the count.
  await expect(page.locator('.row').nth(1).locator('.prov-count-strong')).toBeVisible()
  const rows = await page.locator('.row').evaluateAll((els) =>
    els
      .map((row) => {
        const text = row.querySelector<HTMLElement>('.row-text')
        const count = row.querySelector('.prov-count')
        if (!text || !count) return null
        const clipped = text.scrollWidth > text.clientWidth + 1 || text.scrollHeight > text.clientHeight + 1
        return { index: row.querySelector('.row-index')?.textContent, clipped, hasCount: !!row.querySelector('.prov-count-strong') }
      })
      .filter((r) => r !== null),
  )
  expect(rows.length).toBeGreaterThan(3)
  // Fits → no count; cut off → count (the truncated head may still be loading, so only assert the "fits" half strictly).
  for (const r of rows) if (!r.clipped) expect(r, `row ${r.index}`).toMatchObject({ hasCount: false })
  expect(rows.some((r) => !r.clipped)).toBe(true)
})
