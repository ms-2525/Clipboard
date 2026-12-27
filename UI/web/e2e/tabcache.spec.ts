import { test, expect } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'

const dist = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href

test('revisiting Images never flashes the empty state', async ({ page }) => {
  await page.goto(dist + '?mock=1000')
  await page.waitForSelector('.row')
  const images = page.getByRole('tab', { name: /Images/ })
  const inbox = page.getByRole('tab', { name: /^Inbox/ })

  // First visit populates the cache (may load once while uncached: allowed).
  await images.click()
  await expect(page.locator('.footer-left .t-meta')).toHaveText('Image results')
  await page.waitForSelector('.row')
  const firstCount = await page.locator('.shown-count').textContent()

  // Revisit: rows must stay on screen with no empty/loading flash.
  await inbox.click()
  await page.waitForSelector('.row')
  await images.click()
  await expect(page.locator('.shown-count')).toHaveText(firstCount ?? '')
  await expect(page.locator('.list .empty')).toHaveCount(0)
})

test('a cold tab shows its loading state instead of a false empty state', async ({ page }) => {
  await page.goto(dist + '?mock=1')
  await page.waitForSelector('.row')
  await page.evaluate(() => {
    ;(window as unknown as { __mockItemsDelayMs?: number }).__mockItemsDelayMs = 600
  })
  await page.getByRole('tab', { name: /^Work/ }).click()
  await expect(page.locator('.empty-title')).toHaveText('Loading clips…')
  await expect(page.locator('.empty-sub')).toHaveText('Reading this tab’s clips.')
  await page.waitForSelector('.row')
  await expect(page.locator('.list .empty')).toHaveCount(0)
})

test('a slow search keeps stale rows and shows a delayed Searching cue', async ({ page }) => {
  await page.goto(dist + '?mock=1000')
  await page.waitForSelector('.row')
  await page.evaluate(() => {
    ;(window as unknown as { __mockSearchDelayMs?: number }).__mockSearchDelayMs = 600
  })
  await page.keyboard.type('stripe', { delay: 10 })
  await expect(page.locator('.search-busy')).toHaveText('Searching…')
  await expect(page.locator('.row').first()).toBeVisible()
  await expect(page.locator('.search-busy')).toHaveCount(0)
  await expect(page.locator('.chip.accent')).toHaveText('Filtered')
})

test('revisiting a custom tab never flashes the empty state', async ({ page }) => {
  await page.goto(dist + '?mock=1')
  await page.waitForSelector('.row')
  const work = page.getByRole('tab', { name: /^Work/ })
  const inbox = page.getByRole('tab', { name: /^Inbox/ })

  await work.click()
  await page.waitForSelector('.row')
  const firstCount = await page.locator('.shown-count').textContent()

  await inbox.click()
  await page.waitForSelector('.row')
  await work.click()
  await expect(page.locator('.shown-count')).toHaveText(firstCount ?? '')
  await expect(page.locator('.list .empty')).toHaveCount(0)
})

test('a cached tab refresh keeps the row picked while it was loading', async ({ page }) => {
  await page.goto(dist + '?mock=1')
  await page.waitForSelector('.row')
  const inbox = page.getByRole('tab', { name: /^Inbox/ })
  const work = page.getByRole('tab', { name: /^Work/ })

  // Populate both tab caches, then slow the next fetch down.
  await work.click()
  await page.waitForSelector('.row')
  await inbox.click()
  await page.waitForSelector('.row')
  await page.evaluate(() => {
    ;(window as unknown as { __mockItemsDelayMs?: number }).__mockItemsDelayMs = 600
  })
  await work.click()
  await page.waitForSelector('.row')
  await inbox.click()

  // Cached Inbox rows are on screen at once: pick row 2 before the refresh lands.
  const second = page.locator('.row').nth(1)
  await second.click()
  const picked = await second.getAttribute('data-id')
  await page.waitForTimeout(900)
  await expect(page.locator('.row[aria-selected="true"]')).toHaveAttribute('data-id', picked ?? '')
})

test('reset keeps a row picked while the refreshed Inbox is still loading', async ({ page }) => {
  await page.goto(dist + '?mock=1000')
  await page.waitForSelector('.row')
  await page.evaluate(() => {
    ;(window as unknown as { __mockItemsDelayMs?: number }).__mockItemsDelayMs = 600
    window.dispatchEvent(new CustomEvent('clip:mock-event', { detail: { event: 'reset' } }))
  })
  // The cached Inbox paints instantly: pick row 2 before the refresh reply arrives.
  const second = page.locator('.row').nth(1)
  await second.click()
  const picked = await second.getAttribute('data-id')
  await page.waitForTimeout(900)
  await expect(page.locator('.row[aria-selected="true"]')).toHaveAttribute('data-id', picked ?? '')
})
