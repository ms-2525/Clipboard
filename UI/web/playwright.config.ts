import { defineConfig } from '@playwright/test'

// The page is one self-contained file; file:// is the same way the release harness loads it.
// Cache trap: %LOCALAPPDATA%\ms-playwright holds chromium-1255, not the 1243 builds this Playwright
// expects; temporary chromium-1243 / chromium_headless_shell-1243 junctions are created per the
// AI_LEDGER Traps entry (remove with `cmd /c rmdir`, never delete the target). Tests download nothing.
export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  expect: { timeout: 5_000 },
  fullyParallel: false,
  workers: 1,
  reporter: [['list']],
  use: {
    viewport: { width: 900, height: 700 },
    headless: true,
    // The mock host is selected by the page itself when it is not inside WebView2; ?mock fixes the size.
    baseURL: undefined,
  },
})
