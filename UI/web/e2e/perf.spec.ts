import { test, expect, type Page } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { mkdirSync, writeFileSync } from 'node:fs'
import { installProbes, installStress, percentile, type StressCounters } from './stress'

/**
 * Owner benchmark (Win11, 8 GB, i3 10th gen): arrows and tab switches must feel instant with
 * ~1000 Excel tables (500-25,000 rows x 10/50/100 cols) and ~1000 photos in the history.
 *
 * The i3 is emulated with CDP CPU throttling (4x). The fixture is a fake WebView2 bridge
 * (e2e/stress.ts) so the page runs its real host path; numbers are printed and written to
 * test-results/perf-*.json. Budgets: key -> paint p95 <= 50 ms, tab switch <= 100 ms.
 */
const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href
const THROTTLE = Number(process.env.PERF_THROTTLE ?? 4)
const KEY_P95_MS = 50
const TAB_MS = 100
/**
 * The throttled budgets are opt-in (`PERF=1 npm run e2e -- perf`): timing budgets flake on a busy shared machine (runs during
 * concurrent agent work read 200+ ms). Quiet machine, 4x throttle, Dec 2026, three runs all passing: arrows p50 35-36 ms,
 * p95 44-47.5 ms (budget 50); tabs: first switch (Images, a real search plus cold code) 91-100 ms, every cached switch 30-67 ms
 * (budget 100). The owner (2026-12-03) accepts up to ~50 ms over these budgets and no redesign for speed now.
 */
const budget = process.env.PERF ? test : test.skip



async function boot(page: Page, throttle: boolean) {
  await installStress(page)
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  // The page warms the other tabs ~600 ms after load; measure the steady state, not the warm-up.
  await page.waitForTimeout(1800)
  await installProbes(page)
  if (throttle) {
    const cdp = await page.context().newCDPSession(page)
    await cdp.send('Emulation.setCPUThrottlingRate', { rate: THROTTLE })
  }
}

function report(name: string, numbers: Record<string, unknown>) {
  console.log(`PERF ${name} ${JSON.stringify(numbers)}`)
  mkdirSync('test-results', { recursive: true })
  writeFileSync(`test-results/perf-${name}.json`, JSON.stringify(numbers, null, 1))
}

const counters = (page: Page) => page.evaluate(() => (window as unknown as { __stress: StressCounters }).__stress)

budget('holding ArrowDown over 100 stress rows paints within budget (4x CPU throttle)', async ({ page }) => {
  await boot(page, true)
  await page.locator('.row').first().click()
  for (let i = 0; i < 100; i++) {
    await page.keyboard.press('ArrowDown')
    await page.waitForTimeout(35) // ~ the OS auto-repeat rate of a held key
  }
  await page.waitForTimeout(300)
  const ms = await page.evaluate(() => (window as unknown as { __keyMs: number[] }).__keyMs)
  const stats = {
    throttle: THROTTLE,
    samples: ms.length,
    p50: +percentile(ms, 50).toFixed(1),
    p95: +percentile(ms, 95).toFixed(1),
    max: +Math.max(...ms).toFixed(1),
    host: await counters(page),
  }
  report('arrows', stats)
  expect(ms.length).toBeGreaterThanOrEqual(95)
  // A row never asks for a table it cannot show, nor for the full picture.
  expect(stats.host.bigBodies, 'large tables must render from the head, not the body').toBe(0)
  expect(stats.host.getImage, 'rows use the stored thumbnail').toBe(0)
  expect(stats.p95, `key->paint p95 ${stats.p95} ms`).toBeLessThanOrEqual(KEY_P95_MS)
})

budget('switching tabs 10 times paints within budget (4x CPU throttle)', async ({ page }) => {
  await boot(page, true)
  const names = [/Images/, /Pinned/, /Work/, /^Inbox/]
  const times: number[] = []
  for (let i = 0; i < 10; i++) {
    await page.getByRole('tab', { name: names[i % names.length] }).click()
    await page.waitForFunction(() => (window as unknown as { __tabMs: number | null }).__tabMs != null, null, { timeout: 5000 })
    times.push(await page.evaluate(() => (window as unknown as { __tabMs: number }).__tabMs))
    await page.waitForTimeout(250)
  }
  const stats = { throttle: THROTTLE, switches: times.length, each: times.map((t) => +t.toFixed(1)), max: +Math.max(...times).toFixed(1), p95: +percentile(times, 95).toFixed(1), host: await counters(page) }
  report('tabs', stats)
  expect(stats.host.bigBodies).toBe(0)
  expect(stats.host.getImage).toBe(0)
  expect(stats.max, `slowest tab switch ${stats.max} ms`).toBeLessThanOrEqual(TAB_MS)
})

test('an arrow press re-renders only the flipped rows (8 visible rows, not all)', async ({ page }) => {
  await boot(page, false)
  await page.locator('.row').first().click()
  await page.waitForTimeout(400)
  const renders = () => page.evaluate(() => (window as unknown as { __clipRowRenders?: number }).__clipRowRenders ?? 0)
  const deltas: number[] = []
  for (let i = 0; i < 3; i++) {
    const before = await renders()
    await page.keyboard.press('ArrowDown')
    await page.waitForTimeout(250)
    deltas.push((await renders()) - before)
  }
  const visible = await page.locator('.row').count()
  report('rerenders', { visibleRows: visible, rowRendersPerPress: deltas })
  for (const delta of deltas) expect(delta).toBeLessThanOrEqual(3) // the two flipped rows + at most one row the virtualizer newly mounts
})
