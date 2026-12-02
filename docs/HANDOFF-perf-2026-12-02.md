# Handoff — Clip performance & reliability root-fix

Written: 2026-12-02 15:32 IST
Status: all work below is UNCOMMITTED in the working tree on `master`. Do not revert it.

## Why this work exists

The owner found the app unusable:
- Paste after Enter often did not land in the other app.
- Reopening after 5 s showed the Pinned tab for 2–3 s, then jumped to Inbox.
- Tab switching was slow.
- The app went "Not Responding" and the toast froze when copying text, images and screenshots.

**Benchmark (owner's bar):** Windows 11, 8 GB RAM, 256 GB SSD, i3 10th gen, holding about 1000 Excel tables (up to 25,000 rows, 10/50/100 columns), about 1000 photos and pinned items. Any item (for example the 899th, the last one, or a 20,000-row table) must paste by keyboard Enter, every time.

**Owner decisions:**
- **Separate history limits:** up to 1000 text/table clips and, separately, up to 1000 images. Pinned and custom-tab items are never removed.
- **Root fixes, not workarounds:** proven by measurement at stress scale.
- **Diagnostic logs:** always available and switchable off; at most 3 files of 15 MB each.
- **Sub-agents:** use cheaper Sonnet sub-agents, not Opus.
- **Old databases need no support:** the owner will delete `%APPDATA%\Clip` and start fresh with this build. Do not spend effort on migrating old databases. The one-time hash backfill may stay as harmless code, or be removed if it simplifies things.

## Root causes found (code audit)

1. **Every new copy read every stored blob on the UI thread.** A legacy dedupe path scanned all rows, about 1–2 GB per copy at stress scale.
2. **All clipboard reads ran on the UI thread through WPF's clipboard,** which sleep-retries (10 × 100 ms). A busy clipboard dropped the copy silently.
3. **All database writes ran on the UI thread.** `secure_delete` was on, and the default WAL checkpoint ran on the writer.
4. **UI stalls let keys land in the previous app,** so pastes appeared to fail.
5. **List pages loaded every row's full HTML/RTF,** and the list rendered whole tables.
6. **Search and the Images tab stopped at 500 rows,** and Inbox had a single shared cap of 1000.

## Done (verified only by build and tests, NOT yet in the real app)

**Gates at handoff:**
- `dotnet build Clip.csproj -c Release` gives 0 errors and 0 warnings.
- `dotnet test tests/Clip.Tests` passes 510/510.
- `npm.cmd run e2e` gives 85 passed, with 2 opt-in perf tests skipped.

| Area | What changed | Main files |
|---|---|---|
| Diagnostic logging | Lines are queued and a background writer saves them every 0.5 s. A UI-freeze watchdog logs stalls of 100 ms or more, naming the activity. The log covers copy, toast, open/close, paste, the plain-paste hotkey, slow bridge calls and the read queue. Page events (keys and their paint time, tabs, search, paste, longtasks) are batched once per second. Files go to `logs\diag.log` in the data folder, max 3 × 15 MB, rotating. There is an on/off switch in the tray ("Diagnostic logs") and in Settings, plus a tray item "Open logs folder". | `Core/DiagLog.cs`, `UI/web/src/diag.ts`, `App.V2.cs`, `Config.DiagnosticLogs`, `SettingsDialog.tsx`, `settings.ts` |
| Store | Dedupe is hash-only and indexed, with a one-time backfill. `secure_delete` is off. One lock makes the store thread-safe. Caps are per kind (`MainHistoryLimit` = 2 × cap). A passive checkpoint runs off-thread. A trigger cleans up `item_formats` rows. Measured: new text 225 ms → 1–4 ms, new image 500 ms → about 7 ms. | `Core/ClipboardStore*.cs` (new: `.Dedupe.cs`, `.Eviction.cs`) |
| Capture | A dedicated STA "Clip capture" thread does the debounce, one raw Win32 clipboard session, the Excel guard, PNG/thumbnail/hash, the store write and the OCR hand-off. A newer copy supersedes a running capture. A busy clipboard retries for up to 1.5 s, then shows a visible "not saved" toast. The toast bitmap is prepared off the UI thread. | `Core/CaptureService*.cs`, `Core/CaptureHelpers.cs`, `Interop/ClipboardFormats.Capture.cs`, `UI/NotificationWindow.xaml.cs` |
| Paste | The clip is read off-thread and written to the clipboard before the shell hides. The code waits for modifier keys to be released, then checks focus deterministically (`GetGUIThreadInfo`) before sending Ctrl+V. Only modifiers that are actually held get key-ups. A failed paste is visible: the shell stays open with the reason. | `Host/ClipHost.Actions.cs`, `Interop/PasteInjector.cs`, `Interop/KeyChords.cs`, `Interop/ForegroundApp.cs` |
| Reopen | The reset to Inbox is sent 5 s after a hide, while the window is still hidden, so the popup opens already on Inbox. | `UI/ShellWindow.Events.cs` (`ArmHiddenReset`) |
| Host reads | Priority lanes: list, then body, then search, then blob. A superseded search is dropped. `ReadMeta` uses `typeof()`, so it never loads bodies. Paging reaches every row, with no 500/1000 limits. `getImagePreview` returns about 38 KB images for list rows. | `Host/ClipHost.ReadQueue.cs`, `.Read.cs`, `.Rows.cs`, `Host/ImagePreview.cs`, `UI/web/src/host.ts` |
| List rendering | Each row renders a bounded preview: the first rows and up to 20 columns. Previews are cached, with byte-capped caches. Rows are memoised, so an arrow press re-renders only 2–3 rows. | `UI/web/src/ClipList.tsx`, `ClipRow.tsx`, `rich.tsx`, `richHtml.ts`, `lru.ts`, `tsvTable.ts` |
| Tests | 30+ new unit tests (dedupe, backfill, caps, store threading, read queue, key chords, capture retry, log rotation). The e2e date-dependent pattern is fixed. A perf spec is opt-in with `PERF=1`. | `tests/Clip.Tests/*`, `UI/web/e2e/perf.spec.ts`, `UI/web/e2e/stress.ts` |

## Test tools (keep for all future perf work)

- **Stress database.** The generator is `tools/StressDb` and runs the real `Core` code. The golden copy is `testdata/stress/clip.db` (2.4 GB, gitignored); the photo cache is in `testdata/photos/`.
  - Contents: 999 photos, 922 texts, and 722 tables of up to about 25,000 rows. 78 oversized tables were refused, exactly as the app does. There are also Pinned, Work, Design and Archive tabs.
  - Install it into the isolated probe with `powershell -File tools\StressDb\install-probe.ps1`. That stops only `ClipProbe.exe` and copies into `%APPDATA%\ClipProbe`.
- **Isolated probe app.** Build with `dotnet build Clip.csproj -c Debug -p:AssemblyName=ClipProbe -o bin/Probe`. It uses its own data folder, the hotkey Ctrl+Alt+F11, and its own mutex. Never touch `%APPDATA%\Clip` (the owner's real data) or `Clip.exe`.
- **Perf harness.** Run `powershell -File tools\perf\run.ps1`, with options `-Reps N -Only open,reopen,paste -NoBuild`.
  - It caps the CPU to 4 threads (i3-like), drives real keys only into ClipProbe or its own target window, checks the pasted content, runs a freeze sampler, and tracks memory.
  - Results go to `tools\perf\results\<time>\summary.md`.
  - **Unreliable checks still to fix:** quick-open, PageDown, "search settled", and the files-paste compare.

## Pending (in order)

0. **Check the whole codebase first.** Many agents edited files in parallel, so integration gaps are likely.
   - Run `git status` and `git diff --stat` to list every changed and new file.
   - Run the Release build, `dotnet test tests/Clip.Tests`, and `npm.cmd run typecheck` / `build` / `e2e` in `UI\web`.
   - Review the full uncommitted diff for: conflicting edits between agents, dead or duplicate code, broken call sites, line endings, files over the 400-line budget, missing DiagLog lines, and AGENTS.md rule breaks.
   - Fix what you find before any measuring.
1. **Verify in the real app first.**
   - Install the stress DB, build the probe, run the harness, and read `%APPDATA%\ClipProbe\logs\diag.log` for FREEZE lines.
   - Test real Enter-paste of random items: around the 899th, the last item, 20,000-row tables, photos, and plain text via Ctrl+Shift+V.
   - Copy text, tables, photos and screenshots, including bursts, and confirm none are lost.
2. **Arrow keys on big tables:** about 282 ms p50 under a 4× CPU throttle, against a 50 ms budget. The cost is browser layout and paint of table cells. Try CSS `contain` on `.vitem`, fewer columns, and avoiding the second layout when a quick preview is swapped for the loaded one. A host-side HTML head for rich rows would avoid fetching full bodies.
3. **Word search takes about 0.5 s:** it still reads long bodies. Add an SQLite FTS index in the store.
4. **Memory:** 600–885 MB for the app plus WebView2, against a 400 MB budget.
5. **Small bugs:**
   - Ctrl+C in the popup can pause the UI for up to 500 ms (`ClipboardFormats.WithClipboardRetry`).
   - The popup can be hidden while still holding the keyboard.
   - A VACUUM after Clear holds the write lock.
   - Empty-string html/rtf counts as "present" (normalise to NULL on write).
   - `Touch`/`TogglePin` still rewrite the whole row (needs a body/metadata table split).
6. **Tidy-up:**
   - `Interop/ClipboardFormats.cs` is about 465 lines, over the 400 budget.
   - The stress generator can now put everything in Inbox (separate caps).
   - Confirm the window class of the harness's "untitled window" stalls (expected: unpumped WPF windows on worker threads).
7. **Commit** after verification, asking the owner first.

## Prompt for a new chat (start it in `C:\Users\mayan\CascadeProjects\Clipboard`)

```
Continue the Clip performance and reliability root-fix work from the previous session.
Read docs\HANDOFF-perf-2026-12-02.md first, and the memory notes "perf-fix-handoff",
"perf-benchmark-hardware", "root-fix-not-workaround", "history-cap-separate". All earlier
work is UNCOMMITTED in the working tree; do not revert it.

Benchmark: the app must run very smoothly on Windows 11, 8 GB RAM, 256 GB SSD, i3 10th gen,
with ~1000 Excel tables (up to 25,000 rows) + ~1000 photos + pinned items.

Do, in order:
0. First review the ENTIRE codebase and the full uncommitted diff (many agents edited in
   parallel): build, run all tests, find conflicts/broken call sites/dead code/rule
   breaks, and fix them before measuring.
1. Then verify in the REAL app: install the stress DB into the isolated probe
   (tools\StressDb\install-probe.ps1), build the probe, run tools\perf\run.ps1 on it
   (CPU limited to 4 threads), read %APPDATA%\ClipProbe\logs\diag.log for FREEZE lines,
   and test real Enter-paste of random items (incl. ~899th, last, 20,000-row tables,
   photos) into a target window you create yourself. Never touch my real Clip data
   (%APPDATA%\Clip) or type into my windows. Fix any harness checks that are unreliable.
2. Fix whatever the measurements show is still broken, at the root, then the pending items
   in the handoff doc (arrow-key paint cost on big tables, word-search index, memory,
   Ctrl+C UI pause, hidden popup holding the keyboard, VACUUM lock). Old databases need
   no migration: I will delete %APPDATA%\Clip and start fresh.
3. Re-run the same measurements to prove each fix, then tell me in plain English what is
   fixed with numbers and what is not, and ask me before committing.

Use cheaper Sonnet sub-agents for the work (not Opus), each on its own files, and keep
the usage low. I am a non-coder: report in plain English.
```
