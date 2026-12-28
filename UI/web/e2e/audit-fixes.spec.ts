import { test, expect } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/** Regressions for the audit-fixes batch, on the built page with the mock host. */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('live settings read updates the base so tray changes are not dirty', async ({ page }) => {
  // Simulate the tray switching these while Settings is closed; the page's init snapshot stays old.
  await page.evaluate(() => {
    window.dispatchEvent(new CustomEvent('clip:mock-config', { detail: { startOnLogin: false, diagnosticLogs: false } }))
  })
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  const startOnLogin = page.getByRole('switch', { name: 'Start on login' })
  const diagnosticLogs = page.getByRole('switch', { name: 'Diagnostic logs' })
  await expect(startOnLogin).toHaveAttribute('aria-checked', 'false')
  await expect(diagnosticLogs).toHaveAttribute('aria-checked', 'false')
  await expect(page.locator('.settings-nav-item[data-on="true"] .nav-dirty')).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Save changes' })).toBeDisabled()
})

test('a partially failed undo leaves only the unrestored clips for the next Ctrl+Z', async ({ page }) => {
  const firstId = Number(await page.locator('.row').nth(0).getAttribute('data-id'))
  const secondId = Number(await page.locator('.row').nth(1).getAttribute('data-id'))

  await page.keyboard.press('Shift+ArrowDown')
  await expect(page.locator('.row.selected')).toHaveCount(2)
  await page.keyboard.press('Delete')
  await page.getByRole('dialog').getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.locator('.toast').filter({ hasText: 'Deleted 2 clips' })).toBeVisible()
  await expect(page.locator(`.row[data-id="${firstId}"]`)).toHaveCount(0)
  await expect(page.locator(`.row[data-id="${secondId}"]`)).toHaveCount(0)

  // The first restore succeeds; the second fails once.
  await page.evaluate((id) => {
    (window as unknown as { __mockRestoreFailOnce?: number }).__mockRestoreFailOnce = id
  }, secondId)
  await page.locator('.row.selected').first().focus()
  await page.keyboard.press('Control+z')
  await expect(page.locator('.toast.error').filter({ hasText: 'Could not restore the clip' })).toBeVisible()

  // Retry restores only the still-missing clip and brings both rows back.
  await page.locator('.row.selected').first().focus()
  await page.keyboard.press('Control+z')
  await expect(page.locator('.toast').filter({ hasText: 'Restored' })).toBeVisible()
  await expect(page.locator(`.row[data-id="${firstId}"]`)).toBeVisible()
  await expect(page.locator(`.row[data-id="${secondId}"]`)).toBeVisible()
})

test('the active tab shows a focus ring when reached by keyboard', async ({ page }) => {
  const activeTab = page.getByRole('tab', { name: /^Inbox/ })
  await expect(activeTab).toHaveAttribute('data-state', 'active')
  await page.locator('button[aria-label="Settings"]').focus()
  await page.keyboard.press('Tab')
  await expect(activeTab).toBeFocused()
  await expect(activeTab).toHaveCSS('outline-style', 'solid')
  await expect(activeTab).toHaveCSS('outline-width', '2px')
})

test('clearing history after previewing a theme reverts the preview and closes Settings', async ({ page }) => {
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await page.getByRole('radio', { name: 'Dark' }).click()
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  await page.getByRole('button', { name: 'Storage', exact: true }).click()
  await page.getByRole('button', { name: 'Clear…' }).click()
  await page.getByRole('button', { name: 'Delete clips' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light')
})

test('clicking a tag chip on the Images tab leaves Images mode', async ({ page }) => {
  const imagesTab = page.getByRole('tab', { name: /^Images/ })
  const inboxTab = page.getByRole('tab', { name: /^Inbox/ })
  await imagesTab.click()
  await expect(imagesTab).toHaveAttribute('data-state', 'active')
  const chip = page.locator('.row button.chip.tag').filter({ hasText: 'spreadsheet' }).first()
  await expect(chip).toBeVisible()
  await chip.click()
  await expect(inboxTab).toHaveAttribute('data-state', 'active')
  await expect(imagesTab).not.toHaveAttribute('data-state', 'active')
  await expect(page.getByRole('combobox', { name: 'Search clips' })).toHaveValue('tag:spreadsheet ')
  await expect(page.locator('.footer-left')).not.toContainText('Image results')
})
