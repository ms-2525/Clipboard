import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/**
 * Links behind a clip's words (?mock=links, src/linkClips.ts): row 1 is one linked title, row 2 an
 * Outlook paragraph with five addresses (the GST portal twice), row 3 rich text with no link.
 * The mock records what copyText / openLink received (__mockCopiedText, __mockOpenedLinks).
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=links'

const copied = (page: Page) => page.evaluate(() => (window as unknown as { __mockCopiedText?: string }).__mockCopiedText)
const opened = (page: Page) => page.evaluate(() => (window as unknown as { __mockOpenedLinks?: string[] }).__mockOpenedLinks)

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('row chip: the site for one link, a count for many, nothing without links', async ({ page }) => {
  const rows = page.locator('.row')
  await expect(rows.nth(0).locator('.link-chip')).toHaveText('docs.google.com/document/d/1Xq9Re…')
  await expect(rows.nth(1).locator('.link-chip')).toHaveText('5 links')
  await expect(rows.nth(2).locator('.link-chip')).toHaveCount(0)
  await rows.nth(1).locator('.link-chip').hover()
  const tip = page.locator('.link-tip')
  await expect(tip).toBeVisible()
  await expect(tip.locator('.link-tip-row')).toHaveCount(5)
  await expect(tip.locator('.link-tip-row').first()).toContainText('GST portal')
  await expect(tip.locator('.link-tip-row').first()).toContainText('gst.gov.in')
})

test('right-click one link: Copy link address copies the address, not the words', async ({ page }) => {
  await page.locator('.row').nth(0).click({ button: 'right' })
  await page.getByRole('menuitem', { name: 'Copy link address' }).click()
  await expect(page.locator('.toast')).toContainText('Link copied')
  expect(await copied(page)).toBe('https://docs.google.com/document/d/1Xq9Report2026Q3/edit')
  await expect(page.locator('.ctx-menu')).toHaveCount(0)
})

test('right-click a paragraph: pick one link, or Copy all links as name – address lines', async ({ page }) => {
  await page.locator('.row').nth(1).click({ button: 'right' })
  await page.getByRole('menuitem', { name: /Copy link address/ }).click()
  const list = page.locator('.ctx-links')
  await expect(list.locator('.ctx-link')).toHaveCount(5)
  await list.locator('.ctx-link', { hasText: 'Invoice #42' }).click()
  expect(await copied(page)).toBe('https://drive.google.com/file/d/9Inv42/view')

  await page.locator('.row').nth(1).click({ button: 'right' })
  await page.getByRole('menuitem', { name: /Copy link address/ }).click()
  await page.getByRole('menuitem', { name: 'Copy all links' }).click()
  expect(await copied(page)).toBe(
    [
      'GST portal – https://www.gst.gov.in/',
      'client folder – https://drive.google.com/drive/folders/1AbcClientFY26',
      'Invoice #42 – https://drive.google.com/file/d/9Inv42/view',
      'payment help page – https://www.gst.gov.in/help/payment',
      'accounts@example.com – mailto:accounts@example.com',
    ].join('\r\n'),
  )
  await expect(page.locator('.toast').last()).toContainText('5 links, one per line')
})

test('row menu keyboard: Right opens the link list, Left closes it', async ({ page }) => {
  await page.locator('.row').nth(1).click({ button: 'right' })
  const toggle = page.getByRole('menuitem', { name: /Copy link address/ })
  await toggle.focus()
  await page.keyboard.press('ArrowRight')
  await expect(page.locator('.ctx-links')).toBeVisible()
  await page.keyboard.press('ArrowRight')
  await expect(page.locator('.ctx-link').first()).toBeFocused()
  await page.keyboard.press('ArrowLeft')
  await expect(page.locator('.ctx-links')).toHaveCount(0)
  await expect(toggle).toBeFocused()
})

test('no links: the row menu has no Copy link address', async ({ page }) => {
  await page.locator('.row').nth(2).click({ button: 'right' })
  await expect(page.locator('.ctx-menu')).toBeVisible()
  await expect(page.getByRole('menuitem', { name: /Copy link address/ })).toHaveCount(0)
})

test('editor link card: hover shows the address; Copy, Open, Edit and Remove act on that link', async ({ page }) => {
  await page.locator('.row').nth(1).click()
  await page.keyboard.press('F2')
  const link = page.locator('.editor-page .tiptap a', { hasText: 'client folder' })
  await link.hover()
  const card = page.locator('.link-card')
  await expect(card).toBeVisible()
  await expect(card.locator('.link-card-href')).toHaveText('https://drive.google.com/drive/folders/1AbcClientFY26')

  await card.getByRole('button', { name: 'Copy' }).click()
  await expect(card.getByRole('button', { name: 'Copied' })).toBeVisible()
  expect(await copied(page)).toBe('https://drive.google.com/drive/folders/1AbcClientFY26')

  await card.getByRole('button', { name: 'Open' }).click()
  expect(await opened(page)).toEqual(['https://drive.google.com/drive/folders/1AbcClientFY26'])

  await card.getByRole('button', { name: 'Edit' }).click()
  await expect(page.locator('.link-pop input')).toHaveValue('https://drive.google.com/drive/folders/1AbcClientFY26')
  await page.keyboard.press('Escape')

  await link.hover()
  await page.locator('.link-card').getByRole('button', { name: 'Remove' }).click()
  await expect(page.locator('.editor-page .tiptap a', { hasText: 'client folder' })).toHaveCount(0)
  await expect(page.locator('.editor-page .tiptap')).toContainText('client folder')
})

test('editor link card: the caret inside a link shows it too (keyboard users)', async ({ page }) => {
  await page.locator('.row').nth(0).click()
  await page.keyboard.press('F2')
  await page.locator('.editor-page .tiptap a').click()
  await page.mouse.move(5, 5)
  await expect(page.locator('.link-card')).toBeVisible()
  await expect(page.locator('.link-card-href')).toHaveText('https://docs.google.com/document/d/1Xq9Report2026Q3/edit')
})
