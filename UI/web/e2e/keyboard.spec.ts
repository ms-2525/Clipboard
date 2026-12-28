import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import { pathToFileURL } from 'node:url'

/**
 * The owner's keyboard contract, tested on the built page with the mock host.
 * Zero network, zero WebView2: the page's own `?mock=1000` fixture is the data.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'
/** One dark-source ChatGPT capture: the row must drop its background band (S0-HANDOFF §3). */
const PAGEDARKBAND = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=darkband'

const activeTab = (page: Page) => page.locator('[role="tab"][aria-selected="true"] .tab-label')
const footerScope = (page: Page) => page.locator('.footer-left .t-meta')
const search = (page: Page) => page.getByLabel('Search clips')
const shown = (page: Page) => page.locator('.shown-count')
const selectedRow = (page: Page) => page.locator('.row.selected')
const toast = (page: Page) => page.locator('.toast')

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  // The window appears focused; the page lands focus on the selected row after mount.
  await expect(selectedRow(page)).toBeFocused()
})

test('arrows move the selection and focus follows, stopping at both ends', async ({ page }) => {
  await expect(page.locator('.row.selected .row-index')).toHaveText('01')
  await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected .row-index')).toHaveText('02')
  await expect(selectedRow(page)).toBeFocused()
  await page.keyboard.press('ArrowUp')
  await expect(page.locator('.row.selected .row-index')).toHaveText('01')
  // No wrap: up from the first row stays on the first, down from the last stays on the last.
  await page.keyboard.press('ArrowUp')
  await expect(page.locator('.row.selected .row-index')).toHaveText('01')
  await expect(selectedRow(page)).toBeFocused()
  await page.keyboard.press('End')
  await expect(page.locator('.row.selected .row-index')).toHaveText('1000')
  await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected .row-index')).toHaveText('1000')
  await expect(selectedRow(page)).toBeFocused()
})

test('Left/Right change tab in strip order and wrap', async ({ page }) => {
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).toHaveText('Images')
  await expect(footerScope(page)).toHaveText('Image results')
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).toHaveText('Pinned')
  await expect(footerScope(page)).toHaveText('Pinned history')
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).toHaveText('Work')
  await page.keyboard.press('ArrowLeft')
  await expect(activeTab(page)).toHaveText('Pinned')
  await page.keyboard.press('ArrowLeft')
  await expect(activeTab(page)).toHaveText('Images')
  await page.keyboard.press('ArrowLeft')
  await expect(activeTab(page)).toHaveText('Inbox')
  await page.keyboard.press('ArrowLeft')
  await expect(activeTab(page)).toHaveText('Snippets')
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).toHaveText('Inbox')
  // A tab switch puts the new first row under the keyboard.
  await expect(selectedRow(page)).toBeFocused()
})

test('Space picks up a custom tab and ArrowRight moves it one place', async ({ page }) => {
  const labels = page.locator('.tab .tab-label')
  await expect(labels).toHaveText(['Inbox', 'Images', 'Pinned', 'Work', 'Design', 'Snippets'])
  await page.getByRole('tab', { name: /^Work/ }).focus()
  await page.keyboard.press('Space')
  // dnd-kit attaches its keyboard listener on the next task; a 0 ms ArrowRight is dropped.
  await page.waitForTimeout(100)
  await page.keyboard.press('ArrowRight')
  await page.keyboard.press('Space')
  await expect(labels).toHaveText(['Inbox', 'Images', 'Pinned', 'Design', 'Work', 'Snippets'])
})

test('Ctrl+Tab cycles tabs forward and Ctrl+Shift+Tab cycles back', async ({ page }) => {
  await expect(activeTab(page)).toHaveText('Inbox')
  await page.keyboard.press('Control+Tab')
  await expect(activeTab(page)).toHaveText('Images')
  await page.keyboard.press('Control+Tab')
  await expect(activeTab(page)).toHaveText('Pinned')
  await page.keyboard.press('Control+Shift+Tab')
  await expect(activeTab(page)).toHaveText('Images')
  // From the search box with text, plain arrows own the caret but Ctrl+Tab still cycles,
  // and the typed query survives onto a normal tab.
  // (Entering Images always replaces the query with its saved `tag:image` view.)
  await page.getByRole('tab', { name: /Pinned/ }).click()
  await expect(activeTab(page)).toHaveText('Pinned')
  await search(page).fill('stripe')
  await page.keyboard.press('Control+Tab')
  await expect(activeTab(page)).toHaveText('Work')
  await expect(search(page)).toHaveValue('stripe')
})

test('New tab closes its empty field when another tab is picked, like Escape', async ({ page }) => {
  await page.getByRole('button', { name: 'New tab' }).click()
  await expect(page.getByLabel('New tab name')).toBeVisible()
  await page.getByRole('tab', { name: /Images/ }).click()
  await expect(page.getByLabel('New tab name')).toHaveCount(0)
  await expect(activeTab(page)).toHaveText('Images')
})

test('the Images tab is a saved tag:image view and matches the tag search', async ({ page }) => {
  await page.keyboard.type('tag:image', { delay: 20 })
  await expect(search(page)).toHaveValue('tag:image')
  await expect(shown(page)).toHaveText('2/2')
  await expect(page.locator('.chip.accent')).toHaveText('Filtered')
  await page.keyboard.press('Escape')
  await expect(shown(page)).toHaveText('1,000')
  await expect(page.locator('.chip.accent')).toHaveCount(0)

  await page.getByRole('tab', { name: /Images/ }).click()
  await expect(activeTab(page)).toHaveText('Images')
  await expect(footerScope(page)).toHaveText('Image results')
  // The Images tab owns its tag:image query: plain count, no Filtered badge.
  await expect(shown(page)).toHaveText('2')
  await expect(page.locator('.chip.accent')).toHaveCount(0)

  // A bare `image:` is plain text now, never a filter.
  await page.getByLabel('Search clips').fill('image:')
  await expect(page.locator('.tag-hint')).toHaveCount(0)

  // An unknown tag under the prefix warns and searches as text.
  await page.getByLabel('Search clips').fill('tag:zzz')
  await expect(page.locator('.tag-hint')).toContainText('No tag named')
})

test('a storage notice asks once per run and never blocks saving', async ({ page }) => {
  const dispatch = () =>
    page.evaluate(() =>
      window.dispatchEvent(
        new CustomEvent('clip:mock-event', {
          detail: { event: 'storage', data: { bytes: 1_200_000_000, limit: 1_073_741_824 } },
        }),
      ),
    )
  await dispatch()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toBeVisible()
  await expect(dialog).toContainText('Clip storage limit reached')
  await expect(dialog).toContainText('use 1.1 GB of the 1 GB storage limit')
  await expect(dialog).toContainText('still saved')
  await page.getByRole('button', { name: 'OK' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  // The host re-emits on every open while over the limit; the page mutes it for the rest of the run.
  await dispatch()
  await page.waitForTimeout(150)
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

test('typing from the list searches; Escape clears the query', async ({ page }) => {
  await page.keyboard.type('stripe', { delay: 40 })
  await expect(search(page)).toHaveValue('stripe')
  await expect(search(page)).toBeFocused()
  await expect(shown(page)).not.toHaveText('1,000')
  await page.keyboard.press('Escape')
  await expect(search(page)).toHaveValue('')
  await expect(shown(page)).toHaveText('1,000')
})

test('Ctrl+1..Ctrl+9 paste the visible row; a bare digit is search text', async ({ page }) => {
  // A plain digit starts a search, so numbers like a year or an amount can be typed directly.
  await page.keyboard.type('2', { delay: 40 })
  await expect(search(page)).toHaveValue('2')
  await expect(search(page)).toBeFocused()
  await page.keyboard.press('Escape')
  await page.waitForTimeout(300)

  // Ctrl+2 pastes the second visible row and does not touch the query.
  await selectedRow(page).focus()
  await page.keyboard.press('Control+2')
  await expect(toast(page)).toContainText('Copied instead')
  await expect(search(page)).toHaveValue('')

  // Enter still pastes the selected row.
  await selectedRow(page).focus()
  await page.keyboard.press('Enter')
  await expect(toast(page)).toContainText('Copied instead')
})

test('Ctrl+C copies the selected clip and hides for a manual paste; search text keeps native copy', async ({
  page,
}) => {
  // The list owns the keys: Ctrl+C on a row copies it and hides, so Ctrl+V pastes it by hand.
  await selectedRow(page).focus()
  const hides = () => page.evaluate(() => (window as unknown as { __mockHideCalls?: number }).__mockHideCalls ?? 0)
  const before = await hides()
  await page.keyboard.press('Control+c')
  await expect.poll(hides).toBe(before + 1)

  // Typing a query puts the caret in the search box: there Ctrl+C stays a native text copy.
  await page.keyboard.type('stripe', { delay: 40 })
  await expect(search(page)).toHaveValue('stripe')
  const during = await hides()
  await page.keyboard.press('Control+c')
  await page.waitForTimeout(300)
  expect(await hides()).toBe(during)
})

test('F2 opens and closes a clean editor without a prompt', async ({ page }) => {
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toBeVisible()
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)
  await expect(page.getByText('Save changes before closing?')).toHaveCount(0)
})

test('F2 on a dirty editor asks before discarding; Escape follows the same cascade', async ({ page }) => {
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay .ProseMirror')).toBeFocused()
  await page.keyboard.type('X')
  await expect(page.getByText('Unsaved changes').first()).toBeVisible()
  await page.keyboard.press('F2')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await expect(page.locator('.editor-overlay')).toHaveCount(1)
  await page.keyboard.press('Escape')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)

  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay .ProseMirror')).toBeFocused()
  await page.keyboard.type('Y')
  await page.keyboard.press('Escape')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)
})

test('Discard and close never writes the edit', async ({ page }) => {
  const before = (await page.locator('.row.selected .row-body').textContent())?.trim() ?? ''
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay .ProseMirror')).toBeFocused()
  await page.keyboard.type('X')
  await page.keyboard.press('F2')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)
  // The stored body is untouched: the discard path must not reach the store.
  await expect(page.locator('.row.selected .row-body')).toHaveText(before)
})

test('the Inbox count matches the list instead of a seeded zero', async ({ page }) => {
  const all = page.locator('[role="tab"][aria-selected="true"]')
  await expect(all.locator('.tab-label')).toHaveText('Inbox')
  await expect(all.locator('.tab-count')).toHaveText('1,000')
  await expect(shown(page)).toHaveText('1,000')
})

test('the Settings preview and the known-limits note are on screen', async ({ page }) => {
  await page.locator('button[aria-label="Settings"]').click()
  await expect(page.locator('.dialog')).toHaveCount(1)
  // Sidebar lands on General; the limits note lives under About.
  await page.getByRole('button', { name: 'About' }).click()
  await expect(page.getByText('Known limits', { exact: true })).toBeVisible()
  // G-03: at 900x700 each section must fit without a scroll; the limits note once pushed the sheet over.
  for (const section of ['General', 'Appearance', 'Notifications', 'Storage', 'About']) {
    await page.getByRole('button', { name: section }).click()
    // The pane remounts per section (transition); measure only once the new section has committed.
    await expect(page.locator('.settings-pane .t-title')).toHaveText(section)
    const overflow = await page.evaluate(() => {
      const body = document.querySelector('.dialog-body') as HTMLElement
      return body.scrollHeight - body.clientHeight
    })
    expect(overflow).toBeLessThanOrEqual(0)
  }
  await page.getByRole('button', { name: 'Notifications' }).click()
  await page.getByRole('button', { name: 'Preview' }).click()
  // The mock answers `shown`; a failure would surface as an error toast.
  await expect(page.locator('.toast.error')).toHaveCount(0)
  await page.keyboard.press('Escape')
  await expect(page.locator('.dialog')).toHaveCount(0)
})

test('the Shortcuts section stacks one group below the other with room to read', async ({ page }) => {
  await page.locator('button[aria-label="Settings"]').click()
  await page.getByRole('button', { name: 'Shortcuts' }).click()
  await expect(page.locator('.settings-pane .t-title')).toHaveText('Shortcuts')
  // Single column, so the combos never starve the labels.
  const columns = await page.evaluate(() => {
    const groups = document.querySelector('.shortcut-groups') as HTMLElement
    return getComputedStyle(groups).gridTemplateColumns.split(' ').filter(Boolean).length
  })
  expect(columns).toBe(1)
  // The worst case is the longest label beside the widest combo: one line, not a word per line.
  const labelHeight = await page.evaluate(() => {
    const labels = [...document.querySelectorAll('.shortcut-groups .label')] as HTMLElement[]
    const worst = labels.find((label) => label.textContent === 'Move the clip to the next tab')
    return worst ? worst.getBoundingClientRect().height : -1
  })
  expect(labelHeight).toBeGreaterThan(0)
  expect(labelHeight).toBeLessThanOrEqual(24)
  await page.keyboard.press('Escape')
  await expect(page.locator('.dialog')).toHaveCount(0)
})

test('arrow keys change time format, theme and zoom', async ({ page }) => {
  await page.locator('button[aria-label="Settings"]').click()
  await page.getByRole('button', { name: 'Appearance' }).click()
  const time = page.getByRole('radiogroup', { name: 'Time format' })
  await time.getByRole('radio', { name: '24-hour' }).focus()
  await page.keyboard.press('ArrowRight')
  await expect(time.getByRole('radio', { name: '12-hour' })).toHaveAttribute('aria-checked', 'true')

  await page.getByRole('button', { name: 'Appearance' }).click()
  const theme = page.getByRole('radiogroup', { name: 'Theme' })
  const before = (await theme.locator('[aria-checked="true"]').innerText()).trim()
  await theme.locator('[aria-checked="true"]').focus()
  await page.keyboard.press('ArrowRight')
  await expect(theme.locator('[aria-checked="true"]')).not.toHaveText(before)

  // press() focuses the thumb and delivers the key to it. A page-level press
  // lands on the theme radio, which still owns focus after the arrow above.
  const zoom = page.getByRole('slider', { name: 'App size' })
  const start = Number(await zoom.getAttribute('aria-valuenow'))
  await zoom.press('ArrowLeft')
  await expect(zoom).toHaveAttribute('aria-valuenow', String(start - 5))
  await page.keyboard.press('Escape')
  await expect(page.locator('.dialog')).toHaveCount(0)
})

test('Ctrl + / − step zoom by 5% within 75–100% and Ctrl+0 resets', async ({ page }) => {
  for (let i = 0; i < 10; i++) await page.keyboard.press('Control+-')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  const zoom = page.getByRole('slider', { name: 'App size' })
  await expect(zoom).toHaveAttribute('aria-valuenow', '75')
  await expect(zoom).toHaveAttribute('aria-valuemin', '75')
  await expect(zoom).toHaveAttribute('aria-valuemax', '100')
  await expect(zoom).toHaveAttribute('aria-valuetext', '75%')
  await page.keyboard.press('Escape')

  await page.keyboard.press('Control+=')
  await page.keyboard.press('Control+=')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await expect(zoom).toHaveAttribute('aria-valuenow', '85')
  await page.keyboard.press('Escape')

  await page.keyboard.press('Control+0')
  await page.getByRole('button', { name: 'Settings', exact: true }).click()
  await page.getByRole('button', { name: 'Appearance', exact: true }).click()
  await expect(zoom).toHaveAttribute('aria-valuenow', '100')
})

test('the image editor offers Open in app and Export; the files editor offers neither', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  await page.keyboard.press('End')
  await expect(page.locator('.row.selected .row-index')).toHaveText('1000')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()
  await expect(overlay.getByRole('button', { name: 'Open in app' })).toBeVisible()
  await expect(overlay.getByRole('button', { name: 'Export' })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)

  await page.keyboard.press('Home')
  for (let i = 0; i < 3; i++) await page.keyboard.press('ArrowDown')
  await expect(page.locator('.row.selected .row-index')).toHaveText('04')
  await page.keyboard.press('F2')
  await expect(overlay).toBeVisible()
  await expect(overlay.getByRole('button', { name: 'Open in app' })).toHaveCount(0)
  await expect(overlay.getByRole('button', { name: 'Export' })).toHaveCount(0)
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('Ctrl+S saves without closing and flashes a green Saved bar', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  await page.keyboard.press('F2')
  await expect(overlay.locator('.ProseMirror')).toBeFocused()
  await page.keyboard.type('X')
  await expect(overlay.getByText('Unsaved changes').first()).toBeVisible()
  await page.keyboard.press('Control+s')
  await expect(overlay.getByText('Saved', { exact: true })).toBeVisible()
  // Still open: Ctrl+S persists but never closes.
  await expect(overlay).toHaveCount(1)
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('Esc in the editor returns to the list: same row, same scroll, window stays open', async ({ page }) => {
  await page.locator('.row.selected').focus()
  await page.keyboard.press('End')
  await expect(page.locator('.row.selected .row-index')).toHaveText('1000')
  for (let i = 0; i < 10; i++) await page.keyboard.press('ArrowUp')
  // The swapped webfonts re-wrap text rows and shift heights mid-test; measure only once they land.
  await page.evaluate(() => document.fonts.ready)
  // The virtualizer re-measures the re-wrapped rows over the next frames.
  await page.waitForTimeout(120)
  const beforeId = await page.locator('.row.selected').getAttribute('data-id')
  const beforeScroll = await page.locator('.list').evaluate((el) => el.scrollTop)

  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)

  // The same keystroke must not reach the window matrix: the app stays open.
  expect(await page.evaluate(() => (window as unknown as { __mockHideCalls?: number }).__mockHideCalls ?? -1)).toBe(0)
  await expect(page.locator('.row.selected')).toHaveAttribute('data-id', beforeId ?? '')
  expect(await page.locator('.list').evaluate((el) => el.scrollTop)).toBe(beforeScroll)
  await expect(selectedRow(page)).toBeFocused()
})

test('Esc on a dirty editor discards without hiding the window', async ({ page }) => {
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay .ProseMirror')).toBeFocused()
  await page.keyboard.type('X')
  await page.keyboard.press('Escape')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)
  expect(await page.evaluate(() => (window as unknown as { __mockHideCalls?: number }).__mockHideCalls ?? -1)).toBe(0)
  await expect(selectedRow(page)).toBeFocused()
})

test('the Settings icon is in the top bar and works from the keyboard', async ({ page }) => {
  const button = page.locator('button[aria-label="Settings"]')
  await expect(button).toBeVisible()
  await expect(button.locator('svg')).toHaveCount(1)
  await button.focus()
  await page.keyboard.press('Enter')
  await expect(page.locator('.dialog')).toHaveCount(1)
  await page.keyboard.press('Escape')
  await expect(page.locator('.dialog')).toHaveCount(0)
  expect(await page.evaluate(() => (window as unknown as { __mockHideCalls?: number }).__mockHideCalls ?? -1)).toBe(0)
  // Close lands back on the list, not the button: Up/Down work with no extra click.
  await expect(selectedRow(page)).toBeFocused()
  const first = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  await page.keyboard.press('ArrowDown')
  const second = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  expect(second).not.toBe(first)
})

test('the theme toggle hands the keyboard back to the list', async ({ page }) => {
  await page.locator('button[aria-label="Toggle theme"]').click()
  await expect(selectedRow(page)).toBeFocused()
  const first = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  await page.keyboard.press('ArrowDown')
  const second = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  expect(second).not.toBe(first)
  await page.keyboard.press('ArrowUp')
  await expect(page.locator('.row.selected .row-index')).toHaveText(first)
})

test('both arrows move the list from the search box', async ({ page }) => {
  await search(page).focus()
  await page.keyboard.type('stripe', { delay: 30 })
  await expect(search(page)).toHaveValue('stripe')
  const first = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  await page.keyboard.press('ArrowDown')
  const second = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  expect(second).not.toBe(first)
  await page.keyboard.press('ArrowUp')
  await expect(page.locator('.row.selected .row-index')).toHaveText(first)
  // The caret stays in the box while the arrows move the list.
  await expect(search(page)).toBeFocused()
})

test('Enter and F2 work while the search box has focus', async ({ page }) => {
  await page.keyboard.type('stripe', { delay: 30 })
  await expect(search(page)).toHaveValue('stripe')
  await page.keyboard.press('Enter')
  await expect(toast(page)).toContainText('Copied instead')
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toBeVisible()
  await page.keyboard.press('F2')
  await expect(page.locator('.editor-overlay')).toHaveCount(0)
})

test('Enter typed before the search answers pastes a hit, never a stale row', async ({ page }) => {
  // No typing delay: Enter lands inside the 120 ms debounce, while the unfiltered Inbox is still on screen.
  await page.keyboard.type('reconciliation') // row 03: the stale 1st row would not match
  await page.keyboard.press('Enter')
  await expect(toast(page)).toContainText('Copied instead')
  const pasted = await page.evaluate(() => (window as unknown as { __mockPasteIds: number[] }).__mockPasteIds)
  expect(pasted).toHaveLength(1)
  const row = page.locator(`.row[data-id="${pasted[0]}"]`)
  await expect(row).toContainText(/reconciliation/i)
})

test('Left/Right from the tab strip itself change one tab, not two', async ({ page }) => {
  await page.locator('[role="tab"][aria-selected="true"]').focus()
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).toHaveText('Images')
  await expect(page.locator('[role="tab"][aria-selected="true"]')).toBeFocused()
  await page.keyboard.press('ArrowLeft')
  await expect(activeTab(page)).toHaveText('Inbox')
})

test('Left/Right/Home/End in the search field move the caret, never the list or tab', async ({ page }) => {
  await page.keyboard.press('Control+k')
  await expect(search(page)).toBeFocused()
  await page.keyboard.type('ab')
  // Let the debounced search replace the unfiltered list before snapshotting the selected row.
  await expect(selectedRow(page).locator('mark.hit').first()).toHaveText(/ab/i)
  const tab = await activeTab(page).textContent()
  const sel = await selectedRow(page).textContent()
  await page.keyboard.press('ArrowLeft')
  await expect(search(page)).toHaveValue('ab')
  await expect(activeTab(page)).toHaveText(tab || '')
  await expect(selectedRow(page)).toHaveText(sel || '')
  expect(await search(page).evaluate((el) => (el as HTMLInputElement).selectionStart)).toBe(1)
  await page.keyboard.press('Home')
  expect(await search(page).evaluate((el) => (el as HTMLInputElement).selectionStart)).toBe(0)
  await expect(selectedRow(page)).toHaveText(sel || '')
  await page.keyboard.press('End')
  expect(await search(page).evaluate((el) => (el as HTMLInputElement).selectionStart)).toBe(2)
  await expect(search(page)).toHaveValue('ab')
  await expect(selectedRow(page)).toHaveText(sel || '')
  await expect(activeTab(page)).toHaveText(tab || '')
})

test('row tooltips only appear when the text is clipped', async ({ page }) => {
  // Row 01 is a short one-line link: fully visible, so hovering sets no tooltip.
  const short = page.locator('.row[data-id="1"] .row-text')
  await short.hover()
  await expect(short).not.toHaveAttribute('title')
  // Row 02 is a long clamped clip: the tooltip carries the full text.
  const long = page.locator('.row[data-id="2"] .row-text')
  await long.hover()
  const tip = await long.getAttribute('title')
  expect(tip != null && tip.length > 0).toBe(true)
})

test('empty search still drives the list with Left/Right/Home/End', async ({ page }) => {
  await search(page).focus()
  await expect(search(page)).toHaveValue('')
  await page.keyboard.press('End')
  const last = (await page.locator('.row.selected .row-index').textContent()) ?? ''
  expect(last).not.toBe('01')
  await page.keyboard.press('Home')
  await expect(page.locator('.row.selected .row-index')).toHaveText('01')
  const tab = await activeTab(page).textContent()
  await page.keyboard.press('ArrowRight')
  await expect(activeTab(page)).not.toHaveText(tab || '')
  // Right from Inbox lands on Images, which is a saved search: entering it fills the box.
  await expect(activeTab(page)).toHaveText('Images')
  await expect(search(page)).toHaveValue('tag:image ')
  await page.keyboard.press('Escape')
  await expect(activeTab(page)).toHaveText(tab || '')
  // The caret never owned these keys: the box is empty again and keeps focus.
  await expect(search(page)).toHaveValue('')
  await expect(search(page)).toBeFocused()
})

test('the page makes no network request and logs no console error', async ({ page }) => {
  const errors: string[] = []
  const http: string[] = []
  page.on('console', (message) => { if (message.type() === 'error') errors.push(message.text()) })
  page.on('pageerror', (error) => errors.push(String(error)))
  page.on('request', (request) => { if (/^https?:/.test(request.url())) http.push(request.url()) })
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  await page.keyboard.type('tag:image', { delay: 20 })
  await page.waitForTimeout(600)
  expect(http).toEqual([])
  expect(errors).toEqual([])
})

test('Change case offers upper, lower, title and sentence case', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  await page.keyboard.press('F2')
  await expect(body).toBeFocused()
  // The mock clip loads its stored body first; replace it so the assertions see only typed text.
  await expect(body).not.toHaveText('')
  await page.keyboard.press('Control+a')
  await page.keyboard.type('the cat and the dog. it ran!')
  // A collapsed caret acts on the whole clip, like Clear formatting.
  await overlay.getByRole('button', { name: 'Change case' }).click()
  await overlay.getByRole('button', { name: 'UPPERCASE', exact: true }).click()
  await expect(body).toHaveText('THE CAT AND THE DOG. IT RAN!')

  await page.keyboard.press('Control+a')
  await overlay.getByRole('button', { name: 'Change case' }).click()
  await overlay.getByRole('button', { name: 'Title Case', exact: true }).click()
  await expect(body).toHaveText('The Cat and the Dog. It Ran!')

  await page.keyboard.press('Control+a')
  await overlay.getByRole('button', { name: 'Change case' }).click()
  await overlay.getByRole('button', { name: 'Sentence case', exact: true }).click()
  await expect(body).toHaveText('The cat and the dog. It ran!')

  await page.keyboard.press('Control+a')
  await overlay.getByRole('button', { name: 'Change case' }).click()
  await overlay.getByRole('button', { name: 'lowercase', exact: true }).click()
  await expect(body).toHaveText('the cat and the dog. it ran!')
  await expect(overlay.getByText('Unsaved changes').first()).toBeVisible()
})

test('the Breaks toggle is off by default and shows ¶ and ↵ in the same grey', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  await page.keyboard.press('F2')
  await expect(body).toBeFocused()
  const toggle = overlay.getByRole('button', { name: 'Show line and paragraph breaks' })
  // Off on open: the editor renders exactly as before, with no mark paint.
  await expect(toggle).toHaveAttribute('aria-pressed', 'false')
  await expect(overlay.locator('.editor-page')).not.toHaveClass(/show-breaks/)
  const soft = overlay.locator('.pb-soft')
  const before = await soft.count()
  await toggle.click()
  await expect(toggle).toHaveAttribute('aria-pressed', 'true')
  // The toggle steals focus; land the caret back at the end of the clip first.
  await body.click()
  await page.keyboard.press('End')
  await page.keyboard.press('Enter')
  await page.keyboard.press('Shift+Enter')
  await expect(soft).toHaveCount(before + 1)
  // ¶ and ↵ share one quiet grey (no accent shouting).
  const widgetColor = await soft.last().evaluate((el) => window.getComputedStyle(el).color)
  const paraColor = await overlay.evaluate(() => {
    const el = document.querySelector('.editor-page p.brk-para') as HTMLElement
    return window.getComputedStyle(el, '::after').color
  })
  expect(widgetColor).toBe(paraColor)
  await toggle.click()
  await expect(overlay.locator('.editor-page')).not.toHaveClass(/show-breaks/)
  await page.keyboard.press('Escape')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('exiting a list leaves the trailing blank unmarked', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  const paras = overlay.locator('.ProseMirror p')
  await page.keyboard.press('F2')
  await expect(body).toBeFocused()
  // Replace the stored body so the list scenario starts from exactly one paragraph.
  await page.keyboard.press('Control+a')
  await page.keyboard.type('one')
  // The toolbar click steals focus; chain().focus() restores the editor but the
  // caret position is unreliable, so park it explicitly before pressing Enter.
  await overlay.getByRole('button', { name: 'Numbered list' }).click()
  await body.click()
  await page.keyboard.press('End')
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')
  await overlay.getByRole('button', { name: 'Show line and paragraph breaks' }).click()
  // However many blanks the exit leaves, the trailing one is never marked: no stuck icon.
  await expect(overlay.locator('.ProseMirror ol li')).toHaveCount(1)
  await expect(paras.last()).not.toHaveClass(/brk-para/)
  await page.keyboard.press('Escape')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('Backspace removes the trailing blank line below a list', async ({ page }) => {
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  const paras = overlay.locator('.ProseMirror p')
  await page.keyboard.press('F2')
  await expect(body).toBeFocused()
  // Replace the stored body so the list scenario starts from exactly one paragraph.
  await page.keyboard.press('Control+a')
  await page.keyboard.type('one')
  // The toolbar click steals focus; chain().focus() restores the editor but the
  // caret position is unreliable, so park it explicitly before pressing Enter.
  await overlay.getByRole('button', { name: 'Numbered list' }).click()
  await body.click()
  await page.keyboard.press('End')
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')
  // Each Backspace clears one trailing blank until only the list item remains.
  for (let guard = 0; guard < 5 && ((await paras.count()) as number) > 1; guard++) {
    await page.keyboard.press('Backspace')
  }
  await expect(paras).toHaveCount(1)
  await expect(overlay.locator('.ProseMirror ol')).toHaveCount(1)
  await expect(paras.first()).toHaveText('one')
  await page.keyboard.press('Escape')
  await expect(page.getByText('Save changes before closing?')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

/**
 * The owner's report: a ChatGPT/Edge dark-mode copy showed black bands in the list while the
 * editor looked right. A row renders FOREGROUND only (S0-HANDOFF §3) — the source background is
 * dropped and its near-white ink falls back to the row's own --fg. The editor keeps fidelity.
 */
test('a dark-source clip draws no black band in the row, and the editor keeps its colours', async ({ page }) => {
  await page.goto(PAGEDARKBAND)
  const body = page.locator('.row .clip-rich')
  await expect(body).toBeVisible()
  await expect(body).toContainText('Hour formats')

  // No element inside the row body may carry a source background — the black slab is the bug.
  const painted = await body.evaluate((root) => {
    const offenders: string[] = []
    for (const el of [root as HTMLElement, ...Array.from(root.querySelectorAll<HTMLElement>('*'))]) {
      const bg = window.getComputedStyle(el).backgroundColor
      // A transparent/inherited background is fine: any opaque fill is a source band.
      if (bg && bg !== 'transparent' && bg !== 'rgba(0, 0, 0, 0)') offenders.push(`${el.tagName}:${bg}`)
    }
    return offenders
  })
  expect(painted).toEqual([])

  // The row falls back to its own ink, which is readable on the row surface.
  const ink = await body.evaluate((el) => window.getComputedStyle(el).color)
  expect(ink).not.toBe('rgb(253, 251, 247)')

  // The editor is the half the owner called correct: it opens on the same clip with its text and
  // never draws the source band either. Left as-is by design.
  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  await expect(overlay.locator('.ProseMirror')).toContainText('Hour formats')
  const editorBands = await overlay.locator('.ProseMirror').evaluate((root) =>
    Array.from(root.querySelectorAll<HTMLElement>('*'))
      .map((el) => window.getComputedStyle(el).backgroundColor)
      .filter((bg) => bg !== 'transparent' && bg !== 'rgba(0, 0, 0, 0)'),
  )
  expect(editorBands).toEqual([])
  await page.keyboard.press('Escape')
  await expect(overlay).toHaveCount(0)
})

test('the global plain-paste hotkey forwarded by the host pastes the selected row', async ({ page }) => {
  // RegisterHotKey swallows Ctrl+Shift+V system-wide; the host replays it as a `plainPaste` event.
  const id = Number(await selectedRow(page).getAttribute('data-id'))
  await page.evaluate(() => window.dispatchEvent(new CustomEvent('clip:mock-event', { detail: { event: 'plainPaste' } })))
  await expect.poll(() => page.evaluate(() => (window as unknown as { __mockPasteIds: number[] }).__mockPasteIds)).toEqual([id])
})
