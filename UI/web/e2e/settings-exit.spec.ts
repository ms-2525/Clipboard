import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/** Settings' Exit Clip…: asks first, then Cancel / Exit without saving / Save and exit. */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=50'

const exits = (page: Page) => page.evaluate(() => (window as unknown as { __mockExits?: number }).__mockExits)

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'About', exact: true }).click()
  await page.getByRole('button', { name: 'Exit Clip…' }).click()
})

test('Cancel backs out without exiting and keeps Settings open', async ({ page }) => {
  await page.getByRole('group', { name: 'Exit Clip' }).getByRole('button', { name: 'Cancel' }).click()
  await expect(page.getByRole('button', { name: 'Exit Clip…' })).toBeVisible()
  await expect(page.getByRole('dialog')).toBeVisible()
  expect(await exits(page)).toBe(0)
})

test('Esc in the Exit confirm cancels only the confirm, Settings stays open', async ({ page }) => {
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'Exit Clip…' })).toBeVisible()
  await expect(page.getByRole('dialog')).toBeVisible()
  expect(await exits(page)).toBe(0)
})

test('Esc in the Clear history confirm cancels only the confirm, Settings stays open', async ({ page }) => {
  await page.getByRole('group', { name: 'Exit Clip' }).getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Storage' }).click()
  await page.getByRole('button', { name: 'Clear…' }).click()
  await expect(page.getByRole('button', { name: 'Delete clips' })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'Clear…' })).toBeVisible()
  await expect(page.getByRole('dialog')).toBeVisible()
})

test('Exit without saving exits once', async ({ page }) => {
  await page.getByRole('button', { name: 'Exit without saving' }).click()
  await expect.poll(() => exits(page)).toBe(1)
})

test('Save and exit saves the draft, then exits', async ({ page }) => {
  await page.getByRole('group', { name: 'Exit Clip' }).getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await page.getByRole('radio', { name: '12-hour' }).click()
  await page.getByRole('button', { name: 'About', exact: true }).click()
  await page.getByRole('button', { name: 'Exit Clip…' }).click()
  await page.getByRole('button', { name: 'Save and exit' }).click()
  await expect.poll(() => exits(page)).toBe(1)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await expect(page.getByRole('radio', { name: '12-hour' })).toBeChecked()
})
