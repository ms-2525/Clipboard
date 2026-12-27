import { test, expect } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/**
 * Every action that has a keyboard shortcut shows it as keycap chips where the action lives:
 * footer legend, row menu, editor buttons, dialog footers and the Settings shortcut matrix.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
})

test('the footer legend shows keycaps for paste, tags, copy, plain paste and hide', async ({ page }) => {
  await expect(page.locator('.footer-right .hint')).toHaveText([
    'Enter paste',
    'Ctrl T tags',
    'Ctrl C copy',
    'Ctrl Shift V plain',
    'Esc hide',
  ])
  await expect(page.locator('.search-key .keycap')).toHaveText(['Ctrl', 'K'])
})

test('the row menu shows a keycap hint for every action that has a shortcut', async ({ page }) => {
  await page.locator('.row.selected').click({ button: 'right' })
  const menu = page.locator('.ctx-menu')
  await expect(menu).toBeVisible()
  const row = (label: string) =>
    menu.locator('.ctx-item').filter({ has: page.locator('.ctx-label', { hasText: new RegExp(`^${label}$`) }) })
  await expect(row('Edit').locator('.keycap')).toHaveText(['F2'])
  await expect(row('Copy').locator('.keycap')).toHaveText(['Ctrl', 'C'])
  await expect(row('Delete').locator('.keycap')).toHaveText(['Del'])
  await expect(row('Open in default app').locator('.keycap')).toHaveText(['Ctrl', 'O'])
  await expect(row('Clip info').locator('.keycap')).toHaveText(['Ctrl', 'I'])
  await expect(row('Move to tab').locator('.keycap')).toHaveText(['Ctrl', 'M'])
  await expect(row('Export').locator('.keycap')).toHaveCount(0)
})

test('the editor shows Save and Cancel shortcuts on the buttons and in its footer', async ({ page }) => {
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay).toBeVisible()
  await expect(overlay.getByRole('button', { name: /Save clip/ }).locator('.keycap')).toHaveText(['Ctrl', 'S'])
  await expect(overlay.getByRole('button', { name: /^Cancel/ }).locator('.keycap')).toHaveText(['Esc'])
  await expect(page.locator('.editor-foot-hint .keycap')).toHaveText(['Ctrl', 'S', 'Esc', 'F2'])
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('dialog footers and cancel buttons show their Esc and Ctrl+Z shortcuts as keycaps', async ({ page }) => {
  await page.keyboard.press('Control+i')
  const info = page.getByRole('dialog')
  await expect(info).toContainText('Esc close')
  await expect(info.locator('.dialog-foot .keycap').first()).toHaveText('Esc')
  await expect(info.getByRole('button', { name: /^Close/ }).locator('.keycap')).toHaveText(['Esc'])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await page.keyboard.press('Control+m')
  const move = page.getByRole('dialog')
  await expect(move.getByRole('button', { name: /^Cancel/ }).locator('.keycap')).toHaveText(['Esc'])
  await expect(move.locator('.dialog-foot .keycap').first()).toHaveText(['↑'])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await page.keyboard.press('Control+t')
  const tag = page.getByRole('dialog')
  await expect(tag.getByRole('button', { name: /^Cancel/ }).locator('.keycap')).toHaveText(['Esc'])
  // Each keycap stays glued to its word when the footer wraps.
  await expect(tag.locator('.hint-pair').last()).toContainText('Esc')
  expect(await tag.locator('.hint-pair').last().evaluate((el) => getComputedStyle(el).whiteSpace)).toBe('nowrap')
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

test.describe('reduced motion', () => {
  test.use({ reducedMotion: 'reduce' })

  test('the row menu opens inside the viewport instead of double-translating', async ({ page }) => {
    await page.locator('.row.selected').click({ button: 'right' })
    const menu = page.locator('.ctx-menu')
    await expect(menu).toBeVisible()
    const box = await menu.boundingBox()
    expect(box).not.toBeNull()
    expect(box!.x).toBeGreaterThanOrEqual(8)
    expect(box!.x + box!.width).toBeLessThanOrEqual(900 - 8)
    expect(box!.y).toBeGreaterThanOrEqual(8)
    expect(box!.y + box!.height).toBeLessThanOrEqual(700 - 8)
  })
})

test('the multi-delete confirm shows Ctrl+Z to restore and Esc on Cancel as keycaps', async ({ page }) => {
  await expect(page.locator('.row.selected').first()).toBeFocused()
  await page.keyboard.press('Shift+ArrowDown')
  await expect(page.locator('.row.selected')).toHaveCount(2)
  await page.keyboard.press('Delete')
  const confirm = page.getByRole('dialog')
  await expect(confirm).toContainText(/Text clips can be restored with/)
  await expect(confirm.locator('#delete-desc .keycap')).toHaveText(['Ctrl', 'Z'])
  await expect(confirm.getByRole('button', { name: /^Cancel/ }).locator('.keycap')).toHaveText(['Esc'])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

test('Settings lists the editor shortcuts and shows the zoom keys and Cancel as keycaps', async ({ page }) => {
  await page.locator('button[aria-label="Settings"]').click()
  await page.getByRole('button', { name: 'Shortcuts' }).click()
  const groups = page.locator('.shortcut-groups')
  for (const label of ['Bold', 'Italic', 'Underline', 'Redo typing', 'Pick up, move, drop or cancel a custom tab']) {
    await expect(groups.getByText(label, { exact: true })).toBeVisible()
  }
  const row = (label: string) =>
    groups.locator('.set-row').filter({ has: page.locator('.label', { hasText: new RegExp(`^${label}$`) }) })
  await expect(row('Bold').locator('.keycap')).toHaveText(['Ctrl', 'B'])
  await expect(row('Paste row 1 to 9').locator('.keycap')).toHaveText(['Ctrl', '1', 'Ctrl', '9'])

  await page.getByRole('button', { name: 'Appearance' }).click()
  await expect(page.locator('.set-note').last().locator('.keycap')).toHaveText([
    'Ctrl',
    '+',
    'Ctrl',
    '−',
    'Ctrl',
    '0',
  ])
  await expect(page.locator('.dialog-foot').getByRole('button', { name: /^Cancel/ }).locator('.keycap')).toHaveText(['Esc'])
  await page.keyboard.press('Escape')
})

test('the empty search state shows Esc as a keycap', async ({ page }) => {
  await page.locator('.row.selected').focus()
  await page.keyboard.type('zzzzzz')
  await expect(page.locator('.empty-title')).toContainText('Nothing matches')
  await expect(page.locator('.empty-sub .keycap')).toHaveText(['Esc'])
})
