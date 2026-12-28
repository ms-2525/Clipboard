import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/** Regressions found in the independent end-to-end audit (keyboard, search, zoom, a11y, undo, short-height layout). */
const BASE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href
const searchBox = (page: Page) => page.locator('.search input')

test('typing in search never fires destructive clip chords', async ({ page }) => {
  await page.goto(BASE + '?mock=1000')
  await page.waitForSelector('.row')
  const search = searchBox(page)
  await search.click()
  await search.fill('release')
  await expect(page.locator('.shown-count')).toHaveText(/^\d+\/\d+$/)
  const before = await page.locator('.shown-count').textContent()

  for (const chord of ['Control+Shift+ArrowRight', 'Control+p', 'Control+o', 'Control+i', 'Control+m', 'Control+t']) {
    await page.keyboard.press(chord)
  }
  expect(await page.locator('.shown-count').textContent()).toBe(before)
  expect(await search.inputValue()).toBe('release')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(page.locator('.toast')).toHaveCount(0)
  expect(await page.evaluate(() => (window as unknown as { __mockOpenedLinks?: string[] }).__mockOpenedLinks?.length ?? 0)).toBe(0)
})

test('tag:image search still shows results when Show images in Inbox is off', async ({ page }) => {
  await page.goto(BASE + '?mock=1000')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await page.getByRole('switch', { name: 'Show images in Inbox' }).click()
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await searchBox(page).fill('tag:image')
  await expect(page.locator('.row').first()).toBeVisible()
  const shown = (await page.locator('.shown-count').textContent()) ?? ''
  expect(shown).toMatch(/^[1-9]\d*/)
  expect(await page.locator('.row').count()).toBeGreaterThan(0)
})

test('zoom chords stay inert while Settings or the editor owns the keyboard', async ({ page }) => {
  await page.goto(BASE + '?mock=1000')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await expect(page.getByText('100%', { exact: true })).toBeVisible()
  await page.keyboard.press('Control+-')
  await expect(page.getByText('100%', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')

  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toBeVisible()
  // No Ctrl+0 here: any zoom change from the editor would still show as 95% at the final check.
  await page.keyboard.press('Control+-')
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await expect(page.getByText('100%', { exact: true })).toBeVisible()
})

test('every Settings slider thumb has an accessible name', async ({ page }) => {
  await page.goto(BASE + '?mock=1000')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  const names: (string | null)[] = []
  for (const section of ['Storage', 'Appearance', 'Notifications']) {
    await page.getByRole('button', { name: section, exact: true }).click()
    const thumbs = page.locator('[role="slider"]')
    for (let i = 0; i < await thumbs.count(); i++) {
      names.push(await thumbs.nth(i).getAttribute('aria-label'))
    }
  }
  expect(names.length).toBe(6)
  expect(names.every((name) => !!name && name.trim().length > 0)).toBe(true)
})

test('zooming while a theme is only previewed keeps that preview', async ({ page }) => {
  await page.goto(BASE + '?mock=1000')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await page.getByRole('radio', { name: 'Dark' }).click()
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  const zoom = page.getByRole('slider', { name: 'App size' })
  await zoom.focus()
  await page.keyboard.press('ArrowLeft')
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  await expect(zoom).toHaveAttribute('aria-valuenow', '95')
  await expect(page.getByRole('radio', { name: 'Dark' })).toBeChecked()
})

test('undo after deleting shown clips refreshes the tab counts', async ({ page }) => {
  await page.goto(BASE + '?mock=real')
  await page.waitForSelector('.row')
  await page.locator('.shown-count').click({ button: 'right' })
  await page.getByRole('menuitem', { name: /Delete .* shown/ }).click()
  await expect(page.getByRole('dialog')).toContainText(/Delete \d+ clips\?/)
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.locator('.row')).toHaveCount(0)
  // Blur the search field: Ctrl+Z belongs to its text caret while it owns focus.
  await page.locator('.empty-inner').click()
  await page.keyboard.press('Control+z')
  await expect(page.locator('.row').first()).toBeVisible()
  await expect(page.locator('.shown-count')).toHaveText(/^[1-9]\d*$/)
  const shown = await page.locator('.shown-count').textContent()
  await expect(page.getByRole('tab', { name: `Inbox ${shown}` })).toBeVisible()
})

test('Settings stays readable and keeps its nav pinned at 720px (zoom breakpoint gap)', async ({ page }) => {
  await page.setViewportSize({ width: 720, height: 560 })
  await page.goto(BASE + '?mock=50')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()

  const layout = await page.evaluate(() => {
    const pane = document.querySelector('.settings-pane') as HTMLElement
    const group = document.querySelector('.set-group') as HTMLElement
    const grow = document.querySelector('.set-row .grow') as HTMLElement
    const cards = Array.from(document.querySelectorAll('.radio-row .radio-card')).map((el) => el.getBoundingClientRect().right)
    return {
      paneOverflow: pane.scrollWidth - pane.clientWidth,
      groupRight: group.getBoundingClientRect().right,
      cardRight: Math.max(...cards),
      growWidth: grow.getBoundingClientRect().width,
    }
  })
  expect(layout.paneOverflow).toBeLessThanOrEqual(1)
  expect(layout.cardRight).toBeLessThanOrEqual(layout.groupRight + 1)
  expect(layout.growWidth).toBeGreaterThan(150)

  // A long section scrolled to the end must still show the pinned nav (it scrolled out before).
  await page.getByRole('button', { name: 'Shortcuts', exact: true }).click()
  const sticky = await page.evaluate(async () => {
    const body = document.querySelector('.dialog-body') as HTMLElement
    const nav = document.querySelector('.settings-nav') as HTMLElement
    const before = nav.getBoundingClientRect().top
    body.scrollTop = body.scrollHeight
    await new Promise((resolve) => requestAnimationFrame(resolve))
    const rect = nav.getBoundingClientRect()
    return {
      before,
      after: rect.top,
      bottom: rect.bottom,
      scrollTop: body.scrollTop,
      bodyBottom: body.getBoundingClientRect().bottom,
    }
  })
  expect(sticky.scrollTop).toBeGreaterThan(0)
  expect(Math.abs(sticky.after - sticky.before)).toBeLessThanOrEqual(4)
  expect(sticky.bottom).toBeLessThanOrEqual(sticky.bodyBottom)
})

test('at 430x400 the in-page toast does not cover the empty-state guidance', async ({ page }) => {
  await page.setViewportSize({ width: 430, height: 400 })
  await page.goto(BASE + '?mock=50')
  await page.waitForSelector('.row')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Storage', exact: true }).click()
  await page.getByRole('button', { name: 'Clear…' }).click()
  await page.getByRole('button', { name: 'Delete clips' }).click()
  await expect(page.locator('.empty-sub')).toBeVisible()

  const toast = await page.locator('.toast').boundingBox()
  const sub = await page.locator('.empty-sub').boundingBox()
  expect(toast).not.toBeNull()
  expect(sub).not.toBeNull()
  expect(sub!.y + sub!.height).toBeLessThanOrEqual(toast!.y)
  if (await page.locator('.empty-hint').count() > 0) {
    const hint = await page.locator('.empty-hint').boundingBox()
    if (hint) expect(hint.y + hint.height).toBeLessThanOrEqual(toast!.y)
  }
})
