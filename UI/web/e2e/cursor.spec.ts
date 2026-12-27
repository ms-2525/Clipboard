import { test, expect } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/**
 * Pointer shape contract: interactive controls read as clickable, menus and
 * static chrome read as plain UI (arrow, never a text I-beam or selectable).
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('tab menu items use the menu arrow, not a text cursor', async ({ page }) => {
  await page.getByRole('tab', { name: /^Work/ }).click({ button: 'right' })
  const menu = page.locator('.tab-menu')
  await expect(menu).toBeVisible()
  await expect(menu).toHaveCSS('cursor', 'default')
  const item = menu.locator('.pop-item').first()
  await expect(item).toHaveCSS('cursor', 'default')
  await expect(item).toHaveCSS('user-select', 'none')
})

test('disabled settings switch is not a hand; enabled switch is', async ({ page }) => {
  await page.locator('button[aria-label="Settings"]').click()
  await page.getByRole('button', { name: 'Notifications', exact: true }).click()
  // The master switch stays live; everything below it goes disabled while notifications are off.
  await page.getByRole('switch', { name: 'Show notifications' }).click()
  const disabled = page.locator('.switch[disabled]').first()
  await expect(disabled).toBeVisible()
  await expect(disabled).toHaveCSS('cursor', 'default')
  const enabled = page.locator('.switch:not([disabled])').first()
  await expect(enabled).toHaveCSS('cursor', 'pointer')
})

test('static tag chips are not clickable hands and do not select text', async ({ page }) => {
  await page.locator('.row.selected').click({ button: 'right' })
  await page.getByRole('menuitem', { name: 'Clip info' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toBeVisible()
  const chip = dialog.locator('.chip.tag').first()
  await expect(chip).toHaveCSS('cursor', 'default')
  await expect(chip).toHaveCSS('user-select', 'none')
})
