# AGENTS.md — Clip

Owner: non-coder product owner. AI agents do all implementation; the owner judges only on-screen results.

## Project layout (map to the builder contract)

- `Clip.csproj` — WPF net10.0-windows app (UseWPF + UseWindowsForms). Packages: Microsoft.Data.Sqlite, H.NotifyIcon.Wpf, Microsoft.Web.WebView2.
- `Core\` — business rules + persistence (domain + store): `Config` (camelCase JSON in `%APPDATA%\<AssemblyName>\config.json`), `ClipboardItem`, `ClipboardStore` (SQLite: items / item_bodies / tabs / item_formats), `CaptureService` (debounced capture: text / rich / files / image; dedupe; Skipped), `SearchService`, `Autostart`, `ClipboardActionQueue`, `FileDropCodec`.
- `Interop\` — Win32 / shared infrastructure: `ClipboardListener`, `HotKeyWindow`, `ClipboardFormats` (Snapshot/Restore), `PasteInjector`, `ForegroundApp`, `MonitorPlacement`, `HtmlFragment`.
- `Host\` — the WebView2 bridge (`ClipHost*`): page dispatch, queued reads, copy/paste/delete/settings actions. May use Core + Interop; nothing else imports it except UI/App.
- `UI\` — the shell + WPF toast and theme dictionaries (NO MVVM framework): `ShellWindow` (WebView2 host), `NotificationWindow` (toast), `Themes\Dark|Light.xaml` — the ONLY WPF color homes. The React page lives in `UI\web`.
- `UI\web\` — the product UI: React + TS, built by vite, embedded into the exe; Playwright e2e in `e2e\`.
- `App.xaml(.cs)` — composition root: single-instance mutex, tray, theme apply, wiring.
- `docs\` — frozen contracts + research. **`docs\CHECKLIST-features.md` and `docs\CHECKLIST-uiux.md` are the acceptance source of truth**; evidence required, no self-reported green.

Layering that HOLDS: `UI → Core|Interop|Host` only; nothing imports `UI`; `App` imports everything. Known accepted deviation: `Core ↔ Interop` import each other (CaptureService uses Interop listeners; PasteInjector consumes Core models) — documented here rather than restructured (existing-project rule).

## Gates (this project's own commands)

- Compile: `dotnet build -c Release` — 0 errors, 0 warnings is the bar.
- Owner build: double-click `build-release.cmd` → one self-contained exe at `dist\Clip.exe` (no .NET runtime needed on the target machine; `dist/` is gitignored).
- Component verification: scratch harness in `%TEMP%\opencode` linking the REAL files; every `[H]` checklist item needs observed values.
- Page e2e: `cd UI\web; npm.cmd run e2e` - all Playwright specs under `UI\web\e2e` (counts grow; `npm run e2e` is the truth) on the built page (`?mock=1000`) covering the owner's keyboard contract; perf budgets are gated by `PERF=1`. Uses Chromium from `%LOCALAPPDATA%\ms-playwright`; the cache holds `chromium-1255`, so temporary `chromium-1243` / `chromium_headless_shell-1243` junctions are needed per the AI_LEDGER trap. A red test blocks release.
- Visual verification: a FRESH `deepseek-v4.1-flash#high` sub-agent takes and reads its own screenshots; builders never mark `[U]` items.
- Pre-release: `ca-milestone-audit` dual-axis pass over both checklists.

## Known gate gaps (checked in review per ca-autonomous-builder; tooling tickets welcome)
- `tests\Clip.Tests\RepoRulesTests.cs` enforces hygiene markers, layer import directions, WPF color homes, ledger path existence and shared page-module coverage; the remaining Node-gate stages (12-line duplication scan, stale-refs beyond ledger paths, EOL) still have no standing automation in this dotnet-only repo — audit agents check them each milestone and their findings live in docs\AUDIT-*.md.

## Standing rules

- One slice ≤ 5 production files; sprint agents own disjoint file sets; two strikes → the slice is reset and split.
- No TODO / FIXME / stubs / `[DEBUG]` / `Console.WriteLine` in production code; no empty `catch` without a one-line comment saying why.
- No hardcoded colors outside `UI\Themes\*.xaml`, the theme token blocks (`:root` / `[data-theme='dark']`) at the top of `UI\web\src\styles.css`, and exported-document content constants.
- 400-line file budget; split by feature, never by layer.
- Product rename: `<AssemblyName>` in `Clip.csproj` drives the data folder and exe name, but `build-release.cmd` and `dev.cmd` still hardcode Clip names (`Clip.exe`, `%APPDATA%\Clip`, `Clip.lnk`, `ClipDev`) and must be updated on rename.
- WPF binds properties, not fields. `ShutdownMode="OnExplicitShutdown"` stays (a tray app must never die with its last window).
- Business semantics live in `Core\` only — UI code-behind reads and calls, never re-implements (dedupe, cap, formats, skip rules).
