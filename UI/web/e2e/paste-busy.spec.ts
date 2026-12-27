import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

/**
 * diag.log evidence: a 5.5 s paste into Word, Enter pressed again three times. Each extra Enter was
 * refused by the host and the page then copied that clip, so three clipboard writes landed right after
 * the real paste. And every show fired 2-3 listTabs (focus flaps), each timing out behind a frozen host.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=1000'

type Mock = {
  __mockPasteIds: number[]
  __mockCopyIds: number[]
  __mockListTabsCalls: number
  __mockPasteDelayMs?: number
  __mockPasteReply?: { pasted: boolean; code?: string; onClipboard?: boolean; error?: string }
  __clipDiag: string[]
}
const read = <K extends keyof Mock>(page: Page, key: K) => page.evaluate((k) => (window as unknown as Mock)[k], key) as Promise<Mock[K]>

test.beforeEach(async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  await expect(page.locator('.row[tabindex="0"]')).toBeFocused()
})

test('Enter during a slow paste sends no second paste and no copy', async ({ page }) => {
  await page.evaluate(() => {
    const w = window as unknown as Mock
    w.__mockPasteDelayMs = 800
    w.__mockPasteReply = { pasted: true }
  })
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')
  await expect(page.getByText('Paste in progress…').first()).toBeVisible()
  await expect(page.getByText('Pasted', { exact: true })).toBeVisible({ timeout: 3000 })
  expect(await read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(1)
  expect(await read(page, '__mockCopyIds')).toEqual([])
  // Once the first answers, Enter pastes again.
  await page.keyboard.press('Enter')
  await expect.poll(() => read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(2)
})

test('a held Enter (auto-repeat) reports "paste in progress" once per paste', async ({ page }) => {
  await page.evaluate(() => {
    const w = window as unknown as Mock
    w.__mockPasteDelayMs = 800
    w.__mockPasteReply = { pasted: true }
  })
  await page.keyboard.down('Enter')
  for (let i = 0; i < 8; i++) await page.keyboard.down('Enter') // repeats while still held
  await page.keyboard.up('Enter')
  await expect(page.getByText('Pasted', { exact: true })).toBeVisible({ timeout: 3000 })
  expect(await read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(1)
  const ignored = (await read(page, '__clipDiag')).filter((line) => line.includes('ignored: paste id='))
  expect(ignored.length).toBe(1)
})

test('a host "previous paste is still running" refusal is not copied', async ({ page }) => {
  await page.evaluate(() => {
    ;(window as unknown as Mock).__mockPasteReply = { pasted: false, code: 'busy', error: 'The previous paste is still running.' }
  })
  await page.keyboard.press('Enter')
  await expect(page.getByText('Paste in progress…')).toBeVisible()
  await expect.poll(() => read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(1)
  expect(await read(page, '__mockCopyIds')).toEqual([])
})

test('a failure after the clip reached the clipboard does not copy it again', async ({ page }) => {
  await page.evaluate(() => {
    ;(window as unknown as Mock).__mockPasteReply = {
      pasted: false,
      onClipboard: true,
      error: 'That app did not come back to the front. The clip is on the clipboard: press Ctrl+V in that app.',
    }
  })
  await page.keyboard.press('Enter')
  await expect(page.getByText('Clip is on the clipboard: press Ctrl+V', { exact: true })).toBeVisible()
  await expect.poll(() => read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(1)
  expect(await read(page, '__mockCopyIds')).toEqual([])
})

test('a paste timeout never copies the clip over the clipboard', async ({ page }) => {
  await page.evaluate(() => {
    ;(window as unknown as Mock).__mockPasteReply = {
      pasted: false,
      code: 'timeout',
      error: 'Clip did not respond in time. The clip may still be on the clipboard.',
    }
  })
  await page.keyboard.press('Enter')
  await expect(page.getByText('Paste timed out', { exact: true })).toBeVisible()
  await expect.poll(() => read(page, '__mockPasteIds').then((ids) => ids.length)).toBe(1)
  expect(await read(page, '__mockCopyIds')).toEqual([])
})

test('focus flapping on show reads the tabs once', async ({ page }) => {
  // Let the mount-time refreshes settle first.
  await page.waitForTimeout(300)
  const before = await read(page, '__mockListTabsCalls')
  await page.evaluate(() => {
    window.dispatchEvent(new CustomEvent('clip:mock-event', { detail: { event: 'reset' } }))
    for (let i = 0; i < 4; i++) {
      window.dispatchEvent(new Event('blur'))
      window.dispatchEvent(new Event('focus'))
    }
  })
  await page.waitForTimeout(500)
  expect((await read(page, '__mockListTabsCalls')) - before).toBe(1)
  // The flaps are one counted diag line, not eight.
  const lines = (await read(page, '__clipDiag')).filter((line) => line.includes(' window '))
  expect(lines.some((line) => / window focus\/blur x\d+ in \d+ms last=focus$/.test(line))).toBe(true)
  expect(lines.filter((line) => / window (focus|blur)$/.test(line))).toEqual([])
})

test('a tab mutation during a show refresh still re-reads the tabs afterwards', async ({ page }) => {
  await page.waitForTimeout(300)
  const before = await read(page, '__mockListTabsCalls')
  await page.evaluate(() => {
    window.dispatchEvent(new Event('focus'))
    // A capture while that refresh is in flight: its count must not be lost to the coalescing.
    window.dispatchEvent(new Event('clip:mock-captured'))
  })
  await expect.poll(() => read(page, '__mockListTabsCalls')).toBe(before + 2)
  await page.waitForTimeout(300)
  expect(await read(page, '__mockListTabsCalls')).toBe(before + 2)
})
