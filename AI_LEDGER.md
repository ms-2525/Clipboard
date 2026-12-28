# AI_LEDGER — Clip

> AI must read this whole file before writing a ticket or plan, before changing code, and before reviewing code. It is the main part of the project's **one** code map; the other part is the generated look-up lists in `docs/ledger/`, searched for the entry needed. There is no other ledger, no line limit and no item limit. Snapshot of current truth — not a change log. Rewrite lines in place; never append history here. Every change updates every section it touches, in the same change.

## Stack
- C# / .NET 10 WPF desktop tray app (`net10.0-windows`, UseWPF + UseWindowsForms) named by `<AssemblyName>` in `Clip.csproj`.
- SQLite store (`Microsoft.Data.Sqlite`), WebView2 shell (`Microsoft.Web.WebView2`), tray icon (`H.NotifyIcon.Wpf`), legacy code pages for RTF (`System.Text.Encoding.CodePages`).
- React + TypeScript page in `UI\web`, built by Vite into `UI\web\dist` and embedded into the exe; Playwright e2e in `UI\web\e2e`.
- Product: clipboard history tray app — captures text/rich/files/images, stores them in `clip.db`, offers a hotkey shell, paste-back, search, tags/tabs, editor, toast notifications, and a global plain-text paste hotkey. One running instance per machine.
- Standing constraints:
  - Business semantics live in `Core\` only; UI and Host read/call, never re-implement dedupe, cap, format or skip rules.
  - No hardcoded colors outside `UI\Themes\Dark.xaml` / `Light.xaml`, the `:root` / `[data-theme='dark']` token blocks at the top of `UI\web\src\styles.css`, and exported-document content constants (`Core\ClipExport.cs` `ExportBorderColor`).
  - No `TODO`, `FIXME`, stubs, `[DEBUG]` or `Console.WriteLine` in production code; empty catches carry a one-line why-comment.
  - Product rename is driven by `<AssemblyName>` in `Clip.csproj` for the app, data folder and exe name; `build-release.cmd` and `dev.cmd` still hardcode Clip names (`Clip.exe`, `%APPDATA%\Clip`, `Clip.lnk`, `ClipDev`) and must be updated on rename. `ShutdownMode="OnExplicitShutdown"` stays.
  - WPF binds properties, not fields.
  - Shell and toast are raw-hidden/raw-shown with `ShowWindow`; never call WPF `Window.Hide()`/`Show()` on the hot path (render-thread waits froze the UI thread).
  - Clipboard writes run only on the writer STA; no blocking Win32 clipboard or foreground-attach call on the UI thread.

## Architecture (per module: what it owns, what it may use)
- Repo layout: `Core\` domain + persistence + pure rules; `Interop\` Win32/OS + shared infrastructure; `Host\` WebView2 bridge implementation; `UI\` WPF shell/toast/themes + React page in `UI\web`; `App.xaml(.cs)` + `App.V2.cs` composition root. `docs\CHECKLIST-features.md` and `docs\CHECKLIST-uiux.md` are the acceptance source of truth; `docs\AUDIT-*.md` hold milestone audits.
- Lifecycle: `App.OnStartup` → `StartV2Shell` (single-instance mutex, store, theme, tray, hotkeys, capture listener, shell warm) → `ShellWindow.Warm` builds the hidden warm surface → `EndWarm` raw-hides it → hotkey/tray `Toggle`/`ShowShell` raw-shows and focuses it; copy/paste go page → `ClipHost` → `ClipboardFormats`/`PasteInjector` writer STA.
- `Core\` — owns models, SQLite store, config/autostart, capture rules and service, search/export/tags, large-clip policy, clipboard action ordering, file-drop codec, toast layout/echo policy, diagnostics. May use `Interop\` listeners/models (accepted `Core ↔ Interop` deviation). Never imports `UI\` or `Host\`.
- `Interop\` — owns Win32 declarations, clipboard read/write, foreground watch/activation, keyboard chords, hotkey/listener windows, tray, monitor placement, freeze probe. May consume `Core` models. Never imports `UI\` or `Host\`.
- `Host\` — owns the page bridge: dispatch, queued read-only queries, single-row/body/blob reads, copy/paste/delete/settings/editor/export actions, modal gate. May use `Core` and `Interop`; never imports `UI`, `Core`, or `Clip.App` (theme/hotkey callbacks come through the `ClipHost` static hooks assigned by `App.V2.cs`); never touched by `Core`/`Interop`.
- `UI\` — owns `ShellWindow` (WPF + WebView2 host, raw show/hide, hidden timers), `NotificationWindow` (reused native toast), theme dictionaries, and the React page (`UI\web\src`). May use `Core`, `Interop`, `Host`. Nothing outside `UI` imports `UI`.
- `UI\web\src` — page owns rendering, keyboard matrix, dialogs, optimistic row state, and the typed `host.ts` bridge contract; pure display helpers (`tsvTable.ts`, `format.ts`, `rich.tsx`) mirror Core rules where parity is required.
- Allowed dependency directions: `UI → Host|Core|Interop`; `Host → Core|Interop`; `Core ↔ Interop` (documented accepted deviation); `App` imports everything. No other cycles.

## One home for every step (cross-cutting step — the one place it lives — how it is enforced)
- Capture pipeline (debounce, sequence dedupe, Excel guard, clipboard session, image build, OCR hand-off) — `Core\CaptureService.cs` + `Core\CaptureHelpers.cs` + `Interop\ExcelGuard.cs` — review only + `CaptureHelpersTests`.
- Clipboard write outcome/fallback policy — `Core\CaptureHelpers.cs` (`ClipboardWriteRule`) + `Interop\ClipboardFormats.Write.cs` / `Writer.cs` (writer STA, busy/failed, cancellation) + `Interop\PasteInjector.cs` — `CaptureHelpersTests` + review only for the writer/`PasteInjector` classification.
- Clipboard action ordering — `Core\ClipboardActionQueue.cs` (one at a time, request order, failure never stalls) — `CaptureHelpersTests`.
- File-drop payload encode/decode and paste formats — `Core\FileDropCodec.cs` — `FileDropCodecTests`.
- Paste orchestration and focus readiness — `Host\ClipHost.Actions.cs` (`PasteAsync`, `WriteClipboardAsync`, `FocusReadyAsync`; `IsWindow`/`BlockedByElevation` checked BEFORE the clipboard write, then rechecked after) — review only + e2e `paste-busy.spec.ts` (page-side busy guard only; Host guards are review-only).
- Multi-select delete state lookup and undo snapshot ordering — `Host\ClipHost.Actions.cs` (`ReadRowStates` one read connection in 500-id chunks; `Restore` inserts before removing the undo snapshot) — review only.
- Off-UI-thread export/launch prepare + write — `Host\ClipHost.Export.cs` (`BeginExport`/`ExportAsync`; Save dialog + `ModalGate` stay on the UI thread) — review only + `ClipExportTests`.
- Editor save guard rules — `Core\EditorSaveRules.cs` (`HtmlEmpty`, `TextEmpty`, `TooBig`, `HasScript`, `TrimText`, `IsGrid`) called by `Host\ClipHost.Settings.cs` `SaveEditor` — `EditorSaveRulesTests`.
- Hotkey combo parsing — `Interop\HotkeyRules.cs` (`TryParse`) shared by `Interop\HotKeyWindow.cs` and `Host\ClipHost.Settings.cs` (`IsHotkey`/`RebindHotkey`) — `HotkeyRulesTests`.
- Foreground target memory and paste focus guard — `Interop\ForegroundWatch.cs` (background validation, `Suggest`/`Target`) + `Core\PasteTargetWindow.cs` (`IsTaskbarOrOverflow`, `MayTakeFocusForPaste`) — `PasteTargetWindowTests`.
- Shell visibility/background work — `UI\ShellWindow.xaml.cs` (`ShowShellNative`, `HideShell`) + `UI\ShellWindow.Events.cs` — review only.
- Toast lifecycle/staleness/placement/size caps/warm-up — `UI\NotificationWindow*.cs` + `Core\ToastLayout.cs` (`Caps`, `SnapWithinCap`, `ImageBounds`) + `Core\ToastEcho` (`Signature`, `MessageSignature`) + `App.V2.cs` (`WarmHidden` at `DispatcherPriority.Normal`, ahead of capture's `Background`) — `ToastEchoTests`, `ToastLayoutTests`.
- Full-body search and list row projection — `Core\ClipboardStore.Items.cs` (`ReadFtsMatches`, `ReadTailMatches`, `ItemListColumns`, `ReadListItem`) — `FtsTests`, `ReadOnlyQueriesTests`.
- Corruption recovery file move — `Core\ClipboardStore.cs` (`Recover`, `MoveAside`, `MoveFileWithRetry`, `_recovering` gate); background compaction/checkpoint workers (`Core\ClipboardStore.Eviction.cs`, `AfterWrite`) use short-lived unpooled connections and skip while recovering — `CorruptRecoveryTests` + review only.
- Startup hint ownership — `App.V2.cs` (`_popupHotkeyOk`, `_shell.LoadFailed`, `_store.RecoveredFromCorruption`, `_showSignal`), `UI\ShellWindow.xaml.cs` (`LoadFailed`, `WindowChrome.Apply(this, topmost: true)`) — review only.
- Settings persistence ordering — `Core\ConfigWriter.cs`, `Core\AutostartLane.cs`, `Host\ClipHost.SaveConfig.cs` — `ConfigWriterTests`, `AutostartTests`.
- Diagnostics/freeze watchdog — `Core\DiagLog.cs` + `Interop\FreezeProbe.cs` — `DiagLogTests`, `FreezeSnapshotTests`.
- Theme resolution/application — `Core\ThemeRules.cs` (`Resolve`, one polarity — HKCU `AppsUseLightTheme`: 0 dark, else light) + `App.xaml.cs` (`ApplyTheme`, `ApplyThemeFromSettings`, WebView background refresh) + `Host\ClipHost.Settings.cs` + `ClipHost.ApplyThemeFromSettings` hook assigned in `App.V2.cs` — `ThemeRulesTests` + review only (dictionary swap-on-change).
- Shared queue policy — `Host\ClipHost.ReadQueue.cs` (lane priority, key replacement) — `ReadQueueTests`.
- Shortcut labels and keycap hints — `UI\web\src\shortcuts.tsx` (`SHORTCUTS`, `Keycaps`, `shortcutSections`) used by menus, buttons, footers, dialogs and Settings → Shortcuts — `UI\web\e2e\shortcut-hints.spec.ts` + review only.

## Look-up lists (one line per file in docs/ledger/: what it lists and when to search it)
- `docs/ledger/shared-modules.md` — every reusable piece (name — purpose — location) — search before writing anything new.
- No `rule-map.md`: the project has no numbered business-rule IDs; rules are named in code comments/tests.
- No `routes.md`: there are no HTTP/server routes; the only bridge is the WebView2 postMessage switch in `Host\ClipHost.cs`.
- Kept by hand until a generator exists; `RepoRulesTests` enforces that every path named in `AI_LEDGER.md` / `docs\ledger\shared-modules.md` exists and that every page module imported by 2+ files is listed; the generator itself is tracked in Active tech debt.

## Gold-standard examples (kind of change — the best existing example to copy)
- Raw HWND show/hide without render-thread wait — `UI\NotificationWindow.xaml.cs` (`HideAndReset`, `EnsureHiddenRenderable`), `UI\ShellWindow.xaml.cs` (`ShowShellNative`, `HideShell`).
- Off-UI-thread clipboard write + bounded retry — `Host\ClipHost.Actions.cs` (`WriteClipboardAsync`) + `Interop\ClipboardFormats.Writer.cs` (`OnWriterAsync`).
- Pure captured rule with unit test — `Core\LargeClipPolicy.cs` + `tests\Clip.Tests\LargeClipPolicyTests.cs`; `Core\CaptureHelpers.cs` + `CaptureHelpersTests.cs`; `Core\EditorSaveRules.cs` + `EditorSaveRulesTests.cs`; `Core\ThemeRules.cs` + `ThemeRulesTests.cs`; `Interop\HotkeyRules.cs` + `HotkeyRulesTests.cs`.
- Bridge read on its own queue/connection — `Host\ClipHost.Read.cs` + `Host\ClipHost.Rows.cs` (`ReadBodyAt`), `Host\ClipHost.Queries.cs` (`OpenRead`), `Host\ClipHost.Actions.cs` (`ReadRowStates`).
- Page regression test — `UI\web\e2e\paste-busy.spec.ts`, `UI\web\e2e\tabcache.spec.ts`, `UI\web\e2e\audit-fixes.spec.ts`.
- Repo-rule enforcement test — `tests\Clip.Tests\RepoRulesTests.cs` (hygiene, layering, color homes, ledger paths, shared page modules).
- Shortcut hint beside an action — `UI\web\src\shortcuts.tsx` (`Keycaps` + `SHORTCUTS`), shown in `RowMenu.tsx`, `EditorOverlay.tsx`, `App.tsx`, dialog footers; e2e `UI\web\e2e\shortcut-hints.spec.ts`.

## Do not build on (code a planned change will replace — what replaces it — when)
- WPF `Window.Hide()`/`Show()` for shell visibility — replaced by raw `ShowWindow` helpers + `_shown` state — do not reintroduce on the shell hot path.
- WPF `DataObject` clipboard writes — replaced by raw HGLOBAL writes in `Interop\ClipboardFormats.Write.cs` — do not reintroduce.
- `ForegroundApp.Force` on the UI thread for hide/paste polling — replaced by `TryActivate` (normal activation) and bounded attach for shell show — do not call Force from polling loops.
- Reflection into `App` private fields / direct `Clip.App` calls from `Host` — replaced by the `ClipHost` static hooks (`ApplyThemeFromSettings`, `RegisterHotkeys`, `HotkeyRegistered`) assigned once in `App.V2.cs` — do not reintroduce `Host → App`.

## Data (databases, schemas, migrations, how money and dates are stored)
- SQLite `clip.db` in `Config.DataDir` (`%APPDATA%\<AssemblyName>`); WAL mode; tables `items`, `item_bodies`, `item_formats`, `tabs`, FTS index for search. Dev runs use `dev.cmd` → `--data %LOCALAPPDATA%\ClipDev` (`Config.DataDirOverride`) so config, logs, WebView profile, database and Startup shortcut stay out of the real profile.
- Writer connection lives on the UI thread inside `ClipboardStore` behind its lock; readers use fresh read-only unpooled connections (`Host\ClipHost.Queries.cs::OpenRead`) so reads never wait on the writer lock and never hold a handle across corruption recovery. Background compaction/checkpoint workers also open short-lived unpooled connections and never hold one across a sleep.
- `ClipboardStore.Update` keeps `size_bytes` (UTF-8 byte length) and `uris` (cleared unless `kind = 'files'`) in step with the rewritten body/kind; `size_bytes` is read by Clip Info and `uris` by search.
- Timestamps are stored invariant local strings (`yyyy-MM-ddTHH:mm:ss.fff`) and formatted on the page using the saved 12h/24h choice. Sizes (`SizeBytes`, limits) are bytes/long; no money arithmetic in the product.
- Config is camelCase JSON in `Config.DataDir\config.json`, written through `ConfigWriter` newest-snapshot-wins; diagnostics log in `logs\diag.log` (15 MB × 3, no clip text).

## State ownership (what lives where)
- `Config` owns live settings (`Theme` holds resolved light/dark; raw choice lives in `_themeChoice` / saved file; `DataDirOverride` is set once by `--data` before `Config.Load`). `Autostart.Lane` owns the Startup shortcut truth and its `Known` cache.
- `ClipHost` static hooks (`ApplyThemeFromSettings`, `RegisterHotkeys`, `HotkeyRegistered`) are assigned once by `App.V2` before the shell loads and are the only bridge from Host back to the composition root.
- `ClipboardStore` owns persisted items/tabs; page `items`/`found`/caches mirror it for rendering only.
- Capture state (`_generation`, `_lastSeq`, debounce) lives on the capture STA thread in `Core\CaptureService.cs`; UI is notified via events.
- Shell visibility state `_shown` + `_warming` lives in `UI\ShellWindow` and is the only source for hidden timers (`ArmHiddenReset`, `ArmLowMemory`).
- Paste busy state and landed-check timer live in `Host\ClipHost.Actions.cs` (UI thread); page `pasteInFlight` prevents duplicate Enter.
- Ephemeral UI state (search text, dialog drafts, hover, selection per tab) lives in `UI\web\src\App.tsx` and its hooks; never persisted unless sent through `saveConfig`.
- Logs/persistence privacy: diagnostics log timings/counts/format names/app names only — never clip bodies or window titles; never include clip bodies.

## Known conventions (naming, styling, folder structure, tests)
- Smallest complete diff; reuse sibling patterns; delete replaced code in the same change; never weaken tests; never swallow errors without a one-line why-comment.
- Use `ConfigureAwait(false)` / `Task.Run` to keep disk/DFS/Win32 waits off the UI thread; bounded waits for non-cancellable Win32 calls; `shortcut:` comments for known limits.
- Tests: xUnit in `tests\Clip.Tests` links pure Core/Interop files plus the pure Host `ReadQueue` directly (no WPF/WinRT dependencies); store tests share `tests\Clip.Tests\TempStore.cs` (disposes, `SqliteConnection.ClearAllPools()`, best-effort delete); `RepoRulesTests` enforces repo-wide rules; page behavior is Playwright e2e on the built `dist/index.html` (`?mock=1000`); visual checks need a fresh sub-agent screenshot pass.
- Build owner deliverable with `build-release.cmd` → `dist\Clip.exe`; never overwrite a running owner exe or edit `%APPDATA%\Clip`.
- Cursor/selection contract (page): buttons/links/clickable controls `cursor: pointer`; `button:disabled` `default`; menus, rows, chips, toolbar/header/footer chrome, dialogs' heads/feet, toasts, tooltips, popovers `cursor: default` + `user-select: none`; text inputs/editor content stay `text`/selectable; never use `cursor: context-menu`; `ShellWindow` sets `AllowExternalDrop="False"` so a read-only shell never shows a drop cursor. Enforced by `UI\web\e2e\cursor.spec.ts` + `rowmenu.spec.ts`.
- Do not add animations/loading screens unless asked; loading cues are delayed and state-based.
- Contrast (page tokens in `UI\web\src\styles.css` `:root` / `[data-theme='dark']`): text >= 4.5:1, control rest/focus edges >= 3:1 via `--control` / `--accent-text`; `--hairline`, `--line-soft`, `--divider` are decorative container lines only; `--accent` is button/logo fill, `--accent-text` is ink for links, counts, slider ranges, meters and state dots on light surfaces; the logo glyph uses theme-fixed `--logo-line`.
- Every shortcut shown in the page comes from `SHORTCUTS` and renders through `<Keycaps>` in `UI\web\src\shortcuts.tsx` (no hardcoded shortcut labels or local keycap renderers); the same labels feed Settings → Shortcuts.

## Traps (what broke before — how to avoid it)
- WPF `Window.Hide()` / animation clocks wait on the render thread and froze the UI for seconds — use raw `ShowWindow(SW_HIDE/SW_SHOW)` for shell/toast and frame-gated show for toasts.
- `AttachThreadInput` binds input queues and hangs on a stuck foreground app — only use on a background thread with a bounded wait; never poll it.
- `GetClassName`/COM calls on a hung foreground app or Excel block for seconds/minutes — run on background thread/throwaway STA with timeout.
- Excel delayed clipboard rendering freezes Excel for 10-15 s on any read — guard with `ExcelGuard` before touching clipboard; slice the wait so newer copies cancel it.
- Repeated `WM_CLIPBOARDUPDATE` for one sequence number restarts debounce/supersedes capture — dedupe with `CaptureSequence`.
- A busy clipboard must not downgrade rich formats to plain: `Restore` returns `Busy` separately from `Failed`.
- An abandoned writer STA must check `Cancelled()` before every `SetClipboardData`, re-check it after sampling the sequence under the lock, and clear a partial write while still holding the clipboard — checking only before `EmptyClipboard` lets a timed-out write land stale content. Any mid-loop `SetClipboardData` failure must also `EmptyClipboard()` while still open, and `Abandoned` is published under the same gate as `finished`.
- The write's sequence number must be read while the clipboard is still open after the last format is set; reading it after close can return another manager's version and suppress the wrong copy or pass the plain-hotkey guard. `Busy` retries as-is; `Failed` also retries unless a row has a plain-text fallback, which is written instead (pre-existing format-failure fallback — so a transient post-open failure on a formatted row with text can downgrade to plain text). Only pre-write payload refusals (missing image, empty/pathless file list) and the guarded plain-hotkey newer-copy abort fail immediately. Reset the thread-static last sequence before the early cancelled return.
- Legacy CF_HDROP with `fWide=0` is in the system ANSI code page; decode into a `char[]` (a `StringBuilder` P/Invoke buffer stops at the first NUL and drops every path after the first). `FileDropCodec.ForPaste` rebuilds a malformed `FileDrop` and returns no formats for a pathless files row so paste fails instead of reporting success.
- The plain hotkey reads text/files and its sequence inside one owned clipboard lock (delayed rendering by Excel/Word can bump the sequence during a read, so sampling before/after a WPF read would reject valid copies).
- Toast work must never copy or parse a multi-MB body: `LargeClipPolicy.Shape` walks quoted cells allocation-free, `ToastEcho.Signature` is length + hash (images by `ImageHash`), and the signature check runs before any formatting.
- `Notification.Width`/`Height` are hard maximums for every toast kind: `ToastLayout.Caps` clamps to the monitor and floors to whole physical pixels, `SnapWithinCap` never rounds above the cap, and image toasts use `ImageBounds` inside the same caps (a 1.8x image multiplier broke the setting; never reintroduce per-kind scaling). Settings Preview must send the full draft including `position` (`NotificationPreviewDraft`), and the dialog re-reads the live tray `enabled` toggle against its dirty baseline so Save cannot revert it.
- Capture warnings are raised after `Captured` so the warning is the last card; a mid-session corruption notice is raised by `CaptureService` after that save's `Captured`/`Skipped` events (the store only bumps `RecoveryCount`, because raising from the store before the retry write let the capture toast overwrite the notice) and dispatched at `ContextIdle`; a startup corruption notice suppresses the `Ready` running hint. A failed move-aside leaves recovery pending and is retried on the next capture write; unrelated store writes before that retry can still hit the disposed connection (documented residual).
- FTS5 word/prefix indexes cannot answer infix substrings ("udget" in "budget") or exact punctuation phrases, so `ReadFtsMatches` delegates to `ReadTailMatches`'s exact `clip_search_match` over all `item_bodies.text` (including short bodies and OCR text); FTS remains a safe prefilter only for symbol terms and only when `items_fts` exists. On open, rebuild an empty `items_fts` when `item_bodies` has rows (checked via the shadow `items_fts_docsize`, not the external-content view), or old rows stay missing from symbol prefiltered searches. `MoveAside` moves `-wal`/`-shm` before `clip.db` and rolls back already-moved suffixes on failure, so a held WAL can never strand a fresh db beside the old WAL.
- Popup paste must never snatch focus after the user moved on: before hiding, proceed only when Clip or the exact intended target owns the foreground (a zero foreground aborts); `FocusReadyAsync` tolerates a transient zero and refuses to re-activate when a third app came to the front. Do not widen that guard to same-PID windows: Explorer/Excel share one PID across windows. The plain hotkey verifies its clipboard sequence inside the clipboard lock before every write attempt (so a newer copy is never overwritten during long retries) and again before Ctrl+V (so a copy during the wait is not pasted by mistake).
- Autostart Startup-folder shell COM takes 0.5-2.4 s per read — never on UI thread or first-page `init`; reuse `Autostart.Known` when a save does not touch the switch.
- `UserPreferenceChanged` fires for unrelated OS events — only swap theme dictionaries when resolved light/dark changes.
- UI-thread `GC.Collect(blocking: true, compacting: true)` pauses input — kick the browser memory target to Low and let the GC run naturally.
- The V2 popup carries `WS_EX_TOPMOST` (`WindowChrome.Apply(this, topmost: true)`); dropping it regressed ACC-v2 P1 (visible shell buried by another app makes Alt+V look dead). Create `_showSignal` right after mutex ownership and keep `SignalRunningShell`'s 3 s retry, or a second launch during WebView2 warm-up exits silently.
- A search box holding text is typing, not the list (`useClipboardKeys.ts` `typingText`): only explicitly global chords (Ctrl+1..9, Ctrl+Tab, Ctrl+F/K, Ctrl+Shift+V, native Ctrl+C/Z) may fire while it has text; `Ctrl+-`/`Ctrl+0` zoom chords follow the same `matrixEnabled` overlay guard as the rest of the key matrix. At short heights (`max-height: 500px`) lift `.empty` above `.toast-region`, and hide-image filtering applies only to unfiltered `items`, never to `found.items`.
- Zoom is 75–100% in 5% steps (slider, arrows and Ctrl±; Ctrl+0 = 100), clamped in Config/Host/App/SettingsDialog and applied once as WebView2 `ZoomFactor`. The slider keeps a local draft and commits only on `onValueCommit`: applying zoom mid-drag rescales the dialog under the pointer and makes the handle jump away (owner report 28 Dec). Larger text belongs to Windows display scaling; owner uses 90%. The page never listens for a `settingsSaved` event: `saveConfig`'s reply already carries the config, and the duplicate event reverted an unsaved theme preview and stale-zoomed the slider.
- Reduced motion must use `transition: none` in the `prefers-reduced-motion` block, not only `transition-duration: 0.01ms`: the default `transition-property: all` made a 0.01ms transform transition, so RowMenu's layout read saw the pre-transform wrapper rect and double-translated the menu off-screen.
- The row hover tooltip uses `RowView.full` (newline-normalised, capped at 100,000 display chars so the view LRU stays bounded — `rich.tsx` `TOOLTIP_MAX`), while `RowView.plain` stays capped for paint; `rowViews` LRU estimates bytes from `full`.
- Playwright cache here uses `chromium-1255`; e2e expects `chromium-1243`/`chromium_headless_shell-1243` — create temporary junctions and remove them with `cmd /c rmdir` (never delete the target).
- Windows file locks in tests/temp DB cleanup — `SqliteConnection.ClearAllPools()` and best-effort delete (`TempStore` helper).
- Background compaction/checkpoint workers must not hold a SQLite connection across a sleep or while `_recovering` is set: an open worker handle on Windows makes `MoveAside` fail and leaves recovery pending on a disposed writer connection. Short-lived unpooled connections only (`ClipboardStore.Eviction.cs` `OpenCompact`).
- `ClipboardStore.Update` leaving `size_bytes`/`uris` stale showed wrong Clip Info sizes and matched old file paths after a files row became text — update both columns in the same statement as the body/kind.
- `Host` must never reference `Clip.App` (reflection or cast): theme/hotkey callbacks are the `ClipHost` static hooks assigned by `App.V2.cs`; `RepoRulesTests` fails on any `Clip.App` reference in Core/Interop/Host.
- Tray double-click sends a second left mouse-up inside the OS double-click time; only handle `TrayLeftMouseUp` and swallow the second click within `SystemInformation.DoubleClickTime` so one double-click does not toggle multiple times.
- A failed WebView2 main-frame navigation or the missing-bundle fallback page must set `LoadFailed = true` and (on failure) show `StartFailureNotice`/`EndWarm` so the "running" hint never covers Chromium's error page; `_closed` guards async warm-up continuations, `ShowForSettings` defers its click until `OnPageLoadedAsync`, and `RegisterV2Hotkeys` clears stale `_hotkeyFailures` before rebinding.
- Toast byte formatting mirrors page `Math.round` (C# `MidpointRounding.AwayFromZero`); toast and `LargeClipPolicy.SampleForToast` hard cuts back off one char before a high surrogate. `HtmlToMarkdown.Attr` decodes HTML entities before emitting Markdown links; `HtmlInlineImages.Promote` skips single-quoted existing `<img>` and `TrySplit` tolerates a UTF-8 BOM header like `HtmlFragment.Extract`.
- Dev loop isolation: `dev.cmd` passes `--data %LOCALAPPDATA%\ClipDev`; without it the dev app wrote config/logs/WebView profile into `%APPDATA%\Clip` and migrated/wrote the real Startup shortcut.

## Enforcement map (principle — tool or lint rule — command; "review only" when no tool can check it)
- Compile zero warnings/errors — MSBuild — `dotnet build -c Release`.
- Unit tests — xUnit — `dotnet test tests\Clip.Tests`.
- Page types/build/e2e — tsc/Vite/Playwright — `cd UI\web; npm.cmd run typecheck; npm.cmd run build; npm.cmd run e2e`.
- Cursor/selection contract — Playwright computed-style assertions — `UI\web\e2e\cursor.spec.ts`, `rowmenu.spec.ts`, `countmenu.spec.ts`.
- Shortcut hints on every shortcutted action — Playwright e2e + review only for new actions — `UI\web\e2e\shortcut-hints.spec.ts`.
- No whitespace/conflict markers — git — `git diff --check`.
- No hardcoded colors outside `UI\Themes\*.xaml` — xUnit `RepoRulesTests` for WPF `.cs`/`.xaml` + `App*.cs`; page token blocks/exported-document constants review-only.
- No TODO/FIXME/stubs/Console.WriteLine — xUnit `RepoRulesTests`.
- File-size budget (400 lines; pre-existing overages accepted) — review only.
- Layering (`UI → Core|Interop|Host`, `Host → Core|Interop`, `Core ↔ Interop` accepted, nothing outside UI/App imports `UI`, no `Clip.App` in Host) — xUnit `RepoRulesTests` import/reference scan + review only (the repo has no standing dotnet architecture checker, but the test runs with `dotnet test`).
- Ledger staleness (paths named in `AI_LEDGER.md` / `shared-modules.md` exist; shared page modules imported by 2+ files are listed) — xUnit `RepoRulesTests`.
- Duplication / stale refs beyond ledger paths / EOL — review only per milestone audit (`docs\AUDIT-*.md`).
- Graph freshness — `code-review-graph build` after edits — run before review.

## Active tech debt
1. No generator for `docs/ledger/shared-modules.md` — owner: next tooling ticket — `RepoRulesTests` now enforces path existence and shared page-module coverage; generate the list from code when a generator is introduced.
2. Remaining standing gate gaps: 12-line duplication scan, stale refs beyond ledger paths, and EOL — owner: tooling ticket — currently review-only each milestone (see AGENTS.md). Hygiene, layering, color homes, ledger paths and shared page modules are enforced by `RepoRulesTests`.
3. Files over the 400-line budget accepted pre-existing: `UI\web\src\App.tsx`, `App.V2.cs`, `Host\ClipHost.Actions.cs`, `Core\ClipboardStore.Items.cs`, `Core\ClipExport.cs`, `Core\ClipTags.cs`, `UI\ShellWindow.xaml.cs`, `UI\ShellWindow.Events.cs` (near), and several UI page components (`SettingsDialog.tsx`, `EditorOverlay.tsx`, `mock.ts`, `host.ts`, etc.); split only when touched for clarity, never by layer.
4. `SaveEditor` and `BeginReOcr` still load full bodies/images on the UI thread, and `Delete` still runs its undo `ReadFullItem` snapshot (last 5 non-image rows) and `DeleteMany` on the UI thread while batching metadata reads on one connection (`ReadRowStates`); moving `Delete` async risks overlapping undo/event order — move to queued worker reads when next touched. Export/launch prepare+write already runs off the UI thread (`BeginExport`/`ExportAsync`).
5. Bulk undo still calls `host.restore` once per clip sequentially (`App.tsx` `undoDelete`); a 740-text-clip undo took ~23 s on the 1,000-row mock. A bulk host restore path would remove the wait; re-entry is now guarded by `undoInFlight` and partial failures keep only the unrestored remainder.
6. WPF theme dictionaries carry legacy keys used only by the retired WPF popup (~40 unused brushes/fonts incl. `UiFont` and the Sora WPF resource references) — trim both `Dark.xaml`/`Light.xaml` together (plus stale `Buttons.xaml` styles) when a visual/contrast pass can rerun; the page owns its own tokens in `styles.css`.
7. `ClipExport`/`ExportLaunch` still call `ClipboardStore.GetFormats`, which reads format blobs even though only format names are used — add a names-only store query when touching the store; it now runs on the export worker.
8. Toast min width (240) and 4000-char body cap live in `UI\NotificationWindow*.cs` outside `Core\ToastLayout`, duplicating the `Config.Normalize` clamp; move into `ToastLayout` with tests when next touched.
9. Several e2e specs still use fixed sleeps (`tabcache.spec.ts`, `editor-flows.spec.ts`, `paste-busy.spec.ts`, `keyboard.spec.ts`) — replace with mock completion signals when next touched.
10. `ClipTags.Classify` emits the `files` tag only from a `FileDrop` format while `ClipExport` treats any `kind == "files"` row as Files — reconcile the legacy formatless-files classification when touching tags/search.
11. Build scripts (`build-release.cmd`, `dev.cmd`) hardcode Clip names instead of reading `<AssemblyName>` — derive them if renames become frequent.

## Last verified: 2026-12-28
