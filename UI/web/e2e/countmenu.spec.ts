import { test, expect } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/**
 * Right-clicking the top-right count deletes exactly the clips on screen:
 * the whole view unfiltered, or only the filtered rows while a filter is active.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('count right-click menu fits in viewport', async ({ page }) => {
  await page.locator('.shown-count').click({ button: 'right' })
  const item = page.getByRole('menuitem', { name: /Delete .* (shown|filtered)/ })
  await expect(item).toBeVisible()
  const box = await item.boundingBox()
  expect(box).not.toBeNull()
  const viewport = page.viewportSize()!
  expect(box!.x).toBeGreaterThanOrEqual(0)
  expect(box!.x + box!.width).toBeLessThanOrEqual(viewport.width + 1)
  await expect(item).toHaveCSS('cursor', 'default')
  await expect(item).toHaveCSS('user-select', 'none')
})

test('count menu deletes the shown clips after confirm', async ({ page }) => {
  await page.locator('.shown-count').click({ button: 'right' })
  await page.getByRole('menuitem', { name: /Delete .* (shown|filtered)/ }).click()
  await expect(page.getByRole('dialog')).toContainText(/Delete \d+ clips\?/)
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.locator('.toast-region')).toContainText(/Deleted \d+ clips/)
  await expect(page.locator('.row')).toHaveCount(0)
})

test('count menu on a filtered list deletes only the filtered clips', async ({ page }) => {
  await page.locator('.search input').fill('tag:image')
  await page.waitForSelector('.chip.accent')
  const shown = (await page.locator('.shown-count').textContent()) ?? ''
  expect(shown).toMatch(/\//)
  await page.locator('.shown-count').click({ button: 'right' })
  await page.getByRole('menuitem', { name: /Delete .* filtered/ }).click()
  await expect(page.getByRole('dialog')).toContainText(/Delete \d+ clips\?/)
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.locator('.toast-region')).toContainText(/Deleted \d+ clips/)
})
