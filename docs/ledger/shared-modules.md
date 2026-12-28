# Shared modules — Clip

> Kept by hand until a generator exists (see Active tech debt in `AI_LEDGER.md`). Search this list before writing a new helper; add a line with the piece's one-line purpose and path when you add a reusable piece.

<!-- generated:shared-modules -->
### Core — pure rules and persistence
- `CaptureRetry` — clipboard-open backoff table and delay lookup (`Core\CaptureHelpers.cs`)
- `ClipboardPriority` — raises a write-wins flag so capture yields the clipboard to paste/copy (`Core\CaptureHelpers.cs`)
- `ClipboardWritePlan` — bounds writer-STA calls and retry waits by the remaining paste/copy budget (`Core\CaptureHelpers.cs`)
- `ClipboardWriteState` / `ClipboardWriteRule` — written/busy/failed outcome; only a format failure may fall back from rich to plain text, every non-`Written` outcome returns the retryable error rather than a distinct permanent one, and a guarded plain-hotkey write needs the sequence it read (`Core\CaptureHelpers.cs`)
- `CaptureSequence` — treats repeated clipboard notifications with the same sequence number as one copy (`Core\CaptureHelpers.cs`)
- `PngFile` / `DibFile` / `ImageChoice` / `FormatSize` / `FormatSizes` — PNG IEND length, DIB palette/trimmed-length/BMP conversion, image-source choice, format logging (`Core\CaptureHelpers.cs`)
- `CaptureService` — capture STA thread: debounce, dedupe, clipboard snapshot/formats, image build, store write, OCR hand-off, toast preview/plain-text flag, `Partial` after `Captured`/`Skipped`, corruption notice after those (`Core\CaptureService.cs`, `Core\CaptureService.Image.cs`)
- `ClipboardStore` — SQLite store for items/bodies/formats/tabs, dedupe, cap eviction, corruption recovery (`RecoveryCount`, pending retry, WAL-first `MoveAside` + rollback), FTS rebuild for legacy bodies, exact full-body `ReadFtsMatches`/`ReadTailMatches`, shared `ItemListColumns`/`ReadListItem` projection, read-only query helpers (`Core\ClipboardStore*.cs`)
- `ClipboardItem` — stored clip model and timestamp format (`Core\ClipboardItem.cs`)
- `Config` / `ConfigWriter` — camelCase config load/save, newest-snapshot-wins background writer (`Core\Config.cs`, `Core\ConfigWriter.cs`)
- `Autostart` / `AutostartLane` — Startup-folder shortcut, serialized shell-COM lane, `Known` cache, write-only-when-different (`Core\Autostart.cs`, `Core\AutostartLane.cs`)
- `LargeClipPolicy` — text-only/too-large thresholds, Excel lower-bound cell/area estimate with scan cap, partial/too-large warnings, toast sampling, shape, top-rows preview (`Core\LargeClipPolicy.cs`)
- `TextGrid` — tabular detection, padded grid formatting for toast (`Core\TextGrid.cs`)
- `ToastLayout` / `ToastEcho` — toast cap clamping to monitor/whole pixels (`Caps`, `SnapWithinCap`), image-toast bounds inside the same caps, echo/stale-drop rules, length+hash signatures (`Core\ToastLayout.cs`)
- `ClipboardActionQueue` — runs clipboard writes/pastes one at a time in request order (`Core\ClipboardActionQueue.cs`)
- `FileDropCodec` — CF_HDROP encode/decode (including legacy ANSI multi-path), malformed-drop rebuild and copy-effect paste formats for file rows (`Core\FileDropCodec.cs`)
- `ClipExport` / `HtmlToMarkdown*` / CSV export (`CsvBytes`, `CsvDelimiter`, `TsvToCsv`) — export formats, regional list-separator delimiter, RFC 4180 quoting and TSV row parsing (`Core\ClipExport.cs`, `Core\HtmlToMarkdown*.cs`)
- `ClipSearch` / `SearchService` / `ClipTags` / `ClipLinks` — tag/text query parsing, filtering, badges, link extraction (`Core\ClipSearch.cs`, `Core\SearchService.cs`, `Core\ClipTags.cs`, `Core\ClipLinks.cs`)
- `OcrQueue` / `OcrService` — shared single-consumer OCR queue policy and WinRT OCR runner (`Core\OcrQueue.cs`, `Core\OcrService.cs`)
- `PasteTargetWindow` — taskbar/tray-overflow class names and the popup-paste foreground guard (`Core\PasteTargetWindow.cs`)
- `DiagLog` — async diagnostic log, step labels, freeze watchdog and snapshot policy (`Core\DiagLog.cs`)

### Interop — Win32 and OS infrastructure
- `NativeMethods` — single home for Win32 P/Invokes used by clipboard/foreground/listener code (`Interop\NativeMethods.cs`)
- `ClipboardFormats` — raw HGLOBAL capture and write (writer STA, busy/failed, cancellation), format IDs, NUL-scanned `ReadTextOpen`, `ReadOpenCapped`, `SnapshotOpen`/`ReadSnapshot` payload trim, `BlobText` (`Interop\ClipboardFormats*.cs`)
- `ClipboardListener` — message-only window firing on clipboard updates (`Interop\ClipboardListener.cs`)
- `PasteInjector` — puts a clip on the clipboard (image/text/rich/all formats) and sends Ctrl+V / release chords (`Interop\PasteInjector.cs`)
- `ForegroundApp` — foreground app attribution, `TryActivate` (non-attaching), bounded `Force` (`Interop\ForegroundApp.cs`)
- `ForegroundWatch` — background foreground sampler, `Suggest` from activation, validated target, shell-surface test (`Interop\ForegroundWatch.cs`)
- `ExcelGuard` — throwaway-STA Excel selection size check before clipboard render: bounded sliced wait/cancel, one outstanding ask, used-range/CountA/Subtotal visible count, lower-bound/scan-cap area guard (`Interop\ExcelGuard.cs`)
- `HotKeyWindow` — global hotkey message window (`Interop\HotKeyWindow.cs`)
- `HtmlFragment` / `HtmlInlineImages` — CF_HTML wrapping and inline temp-file pictures (`Interop\HtmlFragment.cs`, `Interop\HtmlInlineImages.cs`)
- `KeyChords` — modifier release/chord rules (`Interop\KeyChords.cs`)
- `MonitorPlacement` — active-monitor DPI placement for shell and toast (`Interop\MonitorPlacement.cs`)
- `ProcessNameCache` — cached pid → process name (`Interop\ProcessNameCache.cs`)
- `ShortcutLink` — Startup-folder .lnk create/delete/target read (`Interop\ShortcutLink.cs`)
- `TrayIcon` / `TrayMenu` / `WindowChrome` — tray and borderless window chrome; `WindowChrome.Apply(window, topmost: true)` restores the popup's `WS_EX_TOPMOST` (`Interop\TrayIcon.cs`, `Interop\TrayMenu.cs`, `Interop\WindowChrome.cs`)
- `FreezeProbe` — UI dispatcher/process/memory/dump readings for DiagLog (`Interop\FreezeProbe.cs`)

### Host — WebView2 bridge
- `ClipHost` — bridge dispatch, reply/event plumbing, modal gate, settings/actions/queries/read queues (`Host\ClipHost*.cs`)
- `ReadQueue` / `ReadLane` — per-queue reader thread with lane priority and key replacement (`Host\ClipHost.ReadQueue.cs`)
- `ImagePreview` — list-row JPEG/PNG downscale (`Host\ImagePreview.cs`)

### UI — shell, toast, page
- `ShellWindow` — WPF/WebView2 host, raw show/hide, foreground integration, hidden reset/low-memory timers, bridge events (`UI\ShellWindow*.cs`)
- `NotificationWindow` — reused non-activating toast, raw hide/show, frame-gated present, text/grid fill (`UI\NotificationWindow*.cs`)
- Theme dictionaries — the only color homes (`UI\Themes\Dark.xaml`, `UI\Themes\Light.xaml`)
- Page bridge — typed host contract, timeout classification, mock (`UI\web\src\host.ts`, `UI\web\src\mock.ts`, `UI\web\src\settings.ts`)
- Page icons — shared icon components and `LogoGlyph` (`UI\web\src\icons.tsx`)
- Page diagnostics — in-memory ring buffer, batched host flush, `afterPaint` / `elapsed` timing (`UI\web\src\diag.ts`)
- Page keyboard matrix — one key map for list/search/dialogs; `typingText` guards destructive chords in a non-empty search box, `matrixEnabled` gates zoom chords in overlays (`UI\web\src\useClipboardKeys.ts`, `UI\web\src\useDialogBehaviour.ts`, `UI\web\src\App.tsx`)
- Page display helpers — TSV table parity, formatting, rich body rendering (`RowView.full` for full hover tooltips), sanitised rich HTML row rendering (`toRichHtml` / `cfHtmlFragment`), image helpers, LRU (`UI\web\src\tsvTable.ts`, `UI\web\src\format.ts`, `UI\web\src\rich.tsx`, `UI\web\src\richHtml.ts`, `UI\web\src\clipImage.ts`, `UI\web\src\lru.ts`)
- Excel/Word style resolver — reads `<style>` rules and resolves class/inline declarations (`resolveDecls` / `resolveCellStyle`) shared by `richHtml.ts` and `excelTable.ts` (`UI\web\src\clipStyles.ts`)
- Excel table editor — cell/header/row extensions and `primeSheetFrom` one-parse style priming (`UI\web\src\excelTable.ts`)
- Editor break marks — `BreakMarks` Enter/Shift+Enter decorations and `handleBreakBackspace` (`UI\web\src\breakMarks.ts`)
- Row links — `shortHref` / `allLinksText` / `LinkChip` shared by `ClipRow` and `RowMenu` (`UI\web\src\RowLinks.tsx`)
- Move/tag pickers — `moveTargets` / `PickerList` / `MovePicker` shared by `App`, `RowMenu` and `TagPicker` (`UI\web\src\MoveToTab.tsx`)
- Clip info — `ClipInfo`, `StorageNotice` and `formatBytes` shared by `App` and `SettingsDialog` (`UI\web\src\ClipInfo.tsx`)
- Shortcuts — shared `SHORTCUTS` label map, Settings key matrix and the one `Keycaps` renderer for every menu/button/footer/dialog hint (`UI\web\src\shortcuts.tsx`)
- Page surfaces — App shell, list/rows, editor, settings, dialogs, menus, tag picker, tabs (`UI\web\src\App.tsx`, `ClipList.tsx`, `ClipRow.tsx`, `EditorOverlay.tsx`, `SettingsDialog.tsx`, `RowMenu.tsx`, `TagPicker.tsx`, `TabStrip.tsx`, dialog components)
<!-- /generated:shared-modules -->
