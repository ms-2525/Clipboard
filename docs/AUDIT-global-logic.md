# Clip — Global Logic Readiness Audit & Remediation Spec

**Status:** audit complete; **C1, H1, H2, H3, H4 and H7 fixed and verified** on the integrated tree (see §5). H5 is an owner decision (OCR stays English-only) and H6 is deferred. Wave 2: **M1, M2, M4, M7, M12, M15 and the `-1` half of M5 fixed**; wave 3: **M6, M11 fixed** (gate: build 0/0, unit 483/483, e2e 80/80); the app is English-only, so M5 folding and L10 are out of scope.
**Snapshot:** audited at HEAD `781b288`, 2026-11-30; the fixes are uncommitted working-tree changes. All line references are **pre-remediation** and move where the fixes landed.
**Last gate (this wave):** `dotnet build` 0 warnings / 0 errors · `dotnet test` 465/465 · `npm run typecheck` clean · `npm run build` ok · `npm run e2e` **80/80 green, three consecutive runs** · OCR spec `--repeat-each=5` 5/5.
**Audience:** builder agents (C#/WPF + React/TS) and the non-coder product owner.

---

## 0. Decision

**Global readiness: 5/10 — not ready for worldwide release.**

- The history engine is structurally strong: transactional SQLite, one writer, WAL, cap/eviction, undo, corruption recovery, correct code-point truncation, sanitised HTML rendering.
- There is **no known path that destroys the whole history**. There is **one Critical data-corruption path**: saving the editor silently changes the clip's plain-text plane (line breaks, merged-cell columns), which then feeds plain paste, search, `.txt` and CSV export. **Fixed in this wave.**
- The highest global risks are **locale/calendar semantics**, **CSV locale/type semantics**, **spreadsheet recognition and editor-save fidelity**, **OCR language**, and **false “success”** paths.
- **OCR is English-only by owner decision.** H5 is therefore recorded, not “fixed” as language selection. The product guide sentence that promises “no guessing” must be corrected instead.
- **H6 (plaintext roaming history) is recorded but excluded from this remediation wave.**

The score above is the pre-fix readiness. The seven fixed items remove the two worst correctness failures (calendar dates, editor-save corruption) and the false-success and CSV-locale failures; the M/L list is untouched.

---

## 1. Scope and method

### 1.1 What was audited

Full end-to-end product logic, not packaging or code signing:

- capture → debounce → format snapshot → dedupe → store → cap/eviction → tabs/pins → search → edit → paste-back → export → Excel-table handling;
- storage/migration/corruption/undo/delete/clear;
- multi-language text, emoji/CJK, very long text, very large ranges, multi-monitor/DPI paths where they affect logic.

### 1.2 Evidence actually executed

| Check | Command / method | Result |
|---|---|---|
| Compile | `dotnet build -c Release` | **0 warnings, 0 errors** |
| Unit suite (pre-fix) | `dotnet test tests\Clip.Tests\Clip.Tests.csproj -c Release` | **451/451 passed** |
| Unit suite (post-fix) | same | **465/465 passed** |
| Page e2e, run 1 | `cd UI\web; npm.cmd run e2e` | **73 passed, 1 failed** (`editor-flows.spec.ts:157`) |
| Page e2e, run 2 | same | **74 passed** (the failure is intermittent) |
| Page e2e, post-fix | three consecutive full runs | **80/80, 80/80, 80/80** |
| Pure-logic harness | `%TEMP%\opencode\clipaudit`, links the real `Core`/`Interop` files | outputs in §7 |
| Format-id probe | scratch console loading the built `Clip.dll` + reflection | outputs in §7 |
| Culture probe | .NET culture formatting + Node `new Date(...)` | outputs in §7 |

### 1.3 Evidence labels used below

- **[Executed]** reproduced by a command/harness/test in this audit.
- **[Source]** proven by reading the current source, not executed live.
- **[Missing]** not verified; must not be assumed.

Not assessed: code signing, installer, packaging, screen reader/accessibility, visual design, UI localisation (English-only UI is noted as a release gap, not scored).

---

## 2. Per-area scores

| Area | Score | Justification |
|---|---:|---|
| **Capture** | **7/10** | Debounce, privacy-marker skip, suppression, PNG/bomb guards, transactional store, retries and the Excel fast-path are careful. Deductions: a short/empty text aborts a coexisting image or file-drop; the 200k rule silently discards all format fidelity; `MinTextLength` silently drops legitimate clips; only `CF_HDROP` files are supported. |
| **Storage** | **8/10** | Best area: WAL + one writer, row+formats in one transaction, idempotent migration, cap/eviction, one-level undo, preview/code-point truncation (verified with 1,201 emoji), corruption recovery that moves the file aside. Deductions: dedupe can silently downgrade a rich row; undo keeps full blobs; pins/tabs are exempt from every cap; the DB is plaintext in a roaming profile. |
| **Search** | **6/10** | Whole-body tail scan is correct and measured fast (8 ms for 200 truncated rows); tag grammar, phrases, exclusion and full-history scope are sound. Deductions: `-1` is an exclusion; non-ASCII case/accent folding fails; the page hard-caps list at 1,000 and search at 500 with no paging; window titles are not searched for text clips. |
| **Export** | **5/10** | Byte work is careful for a US/UK Excel (UTF-8 no BOM, BOM for CSV, CRLF, RFC 4180 quoting, filename hardening, kind-specific refusals, PNG untouched). But CSV is locale-blind, type-lossy and formula-unsafe; browser tables and large Excel ranges cannot export CSV; the `.html` path exposes unsanitised clipboard HTML; writes are not atomic. *(Locale and tabular-clip export fixed in this wave; type/formula safety and the `.html` path remain.)* |
| **Excel-table management** | **5/10** | Read-side fidelity is good: quoted multi-line cells parse correctly, CJK/emoji widths are handled, Excel class styles are resolved, huge-range protection exists. The write/edit side corrupted the text plane; the 200k cliff strips Biff/HTML; Google Sheets was not recognised; the cell-count guard refuses valid ranges. *(Editor-save corruption and Sheets/large-range CSV fixed in this wave; the 200k fidelity cliff, the cell-count guard and tags remain.)* |
| **Overall logic** | **6/10** | Above-average integrity engineering, but calendar/number/CSV semantics are locale-bound, the Excel text plane was corrupted on edit, and several “success” paths are not verified. *(The three highest items are now fixed; the residual list is M/L.)* |

---

## 3. Global readiness

**5/10 — not ready for worldwide release** at audit time.

The store is trustworthy for data that is already written; the failures were at the edges where “global” matters. A Thai, Saudi or Iranian user saw years 543/578/621 years off and every row grouped as “Today”. A German/French user's CSV opened as one column and decimal numbers reopened as text. A Google Sheets user could not export CSV at all, and an Excel range over 200k characters lost its spreadsheet identity. OCR on a bilingual non-English machine stores English garbage as the image's searchable body. A trivially edited Excel clip had its cell line breaks and merged columns changed in the text plane, which is what plain paste and CSV export use. The release gate also had a demonstrated flaky test.

After this wave the calendar, CSV-locale, spreadsheet-export, copy-success and editor-corruption failures are fixed and gated. What still blocks a worldwide release is the Medium/Low list below (privacy of roaming plaintext history, the 200k fidelity cliff, search folding, list/search caps, plain-paste of images, the Excel guard, formula/type safety, unsanitised `.html`) plus OCR being English-only by decision.

---

## 4. Findings

### 4.1 Critical

#### C1 — Editor Save corrupts the clip's text plane (line breaks and merged columns)

**Severity:** Critical · **Evidence:** [Executed source trace; no live fixture yet]
**Affected:** `UI\web\src\EditorOverlay.tsx:73-106`, `Host\ClipHost.Settings.cs:317-329`, `Core\ClipboardStore.Items.cs:176-199`

**Reproduce**
1. In Excel, copy a range with a cell containing Alt+Enter, e.g. `Additions 1st Half⏎(upto 03/10)`, and/or a merged header.
2. Clip: `F2` → type one character → `Ctrl+S`.
3. Copy the row as plain text (`Shift+Enter`) or Export → CSV.

**Expected:** the stored text keeps the cell line break (Excel-quoted as `"Additions 1st Half\n(upto 03/10)"`) and a merged cell occupies its full column span.

**Actual:** `bodyTextOf` built table text with `inlineTextOf`, which returned `''` for a TipTap `hardBreak`; the two lines became `Additions 1st Half(upto 03/10)` (not even a space). `colspan`/`rowspan` were ignored, so a merged cell emitted one TSV cell and later columns shifted left. The same hard-break loss applied to non-table rich clips: `editor.getText({ blockSeparator: '\n' })` passes no leaf serializer, and TipTap `getTextBetween` only appends `node.isText` (`node_modules/@tiptap/core/dist/index.js:1839-1842`), so a browser/Word paragraph copied with `<br>` was saved joined.

**Why Critical:** the HTML plane still looked right, so the user saw the grid unchanged. The corrupted `text` column is what plain paste, search, `.txt` and CSV export use. A CSV exported after a trivial edit contains wrong cell contents and wrong columns.

**Fix direction:** serialise hard breaks as `\n`; quote any cell containing TAB/CR/LF and double internal quotes (mirroring `Core\ClipExport.ParseRows` / `UI\web\src\tsvTable.ts`); expand `colspan`/`rowspan` into a full occupancy grid (or refuse merged grids explicitly); do not change the global parser.

**Acceptance criteria**
- [x] An Excel fixture with `a<br>b` and `colspan=2` survives F2 → save: stored text has one quoted cell containing `\n`, merged geometry keeps later columns.
- [x] A normal rich clip with Shift+Enter keeps `\n` in stored text (and in plain copy/export).
- [x] `parseTableRows` round-trips the serializer's output to the same cells.
- [x] A tab-indented code clip is still text, not a table.

**Remediation:** fixed (§5).

---

### 4.2 High

#### H1 — Timestamps use the user's calendar and are then read as Gregorian

**Severity:** High · **Evidence:** [Executed]
**Affected:** `Core\ClipboardItem.cs:54-56`, `Core\ClipboardStore.Tabs.cs:35`, `Host\ClipHost.Export.cs:184-187`, `UI\web\src\format.ts:33-65`, `UI\NotificationWindow.xaml.cs:86`

**Reproduce:** switch Windows regional format to Thai (`th-TH`), Saudi (`ar-SA`) or Persian (`fa-IR`), copy a clip, inspect `captured_at` or the row/divider.

**Expected:** culture-independent storage (Gregorian ISO, invariant), correct dates and Today/Yesterday/7-day grouping everywhere.
**Actual:** `DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")` uses the current calendar; the page and the C# export path treat the result as Gregorian.

**Evidence (executed):**
```
en-US -> 2026-11-30T16:18:16.325   invariant parse: 2026-11-30
th-TH -> 2569-11-30T16:18:16.361   invariant parse: 2569-11-30
ar-SA -> 1448-06-20T16:18:16.367   invariant parse: 1448-06-20
fa-IR -> 1405-09-09T16:18:16.371   invariant parse: 1405-09-09
Node: new Date('2569-11-30T16:18:16.325') -> year 2569, -543 years
```

**Fix direction:** `CultureInfo.InvariantCulture` in `Stamp()` and tab `created_at`; invariant parse in `NotificationWindow`; no migration of ambiguous old rows (pre-release; a stored 1448 cannot be reliably distinguished between Hijri and Persian). Add culture tests.

**Acceptance criteria**
- [x] `Stamp()` under th-TH/ar-SA/fa-IR starts with the Gregorian year and round-trips with invariant parse.
- [x] Toast parse is invariant.
- [x] A 10-day-old clip is not grouped as “Today” in the page (after the storage fix, `new Date` gets Gregorian local ISO).

**Remediation:** fixed (§5).

#### H2 — CSV export is unusable in every locale whose Excel list separator is not `,`

**Severity:** High · **Evidence:** [Executed]
**Affected:** `Core\ClipExport.cs:389-442`, `Host\ClipHost.Export.cs:105-113`, `USER_GUIDE.md:175`

**Reproduce:** on de-DE/fr-FR Windows, copy a range containing `Preis=1,5`, `Menge=00042`; Export → CSV; double-click in Excel.

**Expected:** two columns; `1,5` is a number.
**Actual:** always comma-separated; Excel splits on `;` and puts the row in column A. Decimal-comma fields are quoted as `"1,5"`, so even a manual import makes them text.

**Evidence (executed):** `extension .csv, BOM=True`, body `Preis,Menge\r\n"1,5",00042\r\n`. The guide promises “A CSV opens with its columns intact”.

**Fix direction:** use `CultureInfo.CurrentCulture.TextInfo.ListSeparator` (fallback `,`), quote that separator plus quote/CR/LF/TAB/edge spaces, keep BOM/CRLF, no `sep=` line; make the Save dialog offer CSV when the planned extension is `.csv` even for a Text clip.

**Acceptance criteria**
- [x] de-DE produce `;` and leave `1,5` unquoted; en-US keep `,` and existing quoting.
- [x] BOM and CRLF unchanged; RFC 4180 quoting for fields containing the chosen separator.
- [x] A tabular Text clip's Save dialog shows the CSV filter.

**Remediation:** fixed (§5).

#### H3 — Copy reports success when the clipboard write failed

**Severity:** High · **Evidence:** [Source; predecessor audit fixed the paste half]
**Affected:** `Host\ClipHost.Queries.cs:341-383`, `Host\ClipHost.cs:190-193`, `UI\web\src\App.tsx:683-699`

**Reproduce:** hold the clipboard open from another process >150 ms, then `Ctrl+C` a clip.

**Expected:** “Copy failed — the clipboard is busy”, row not reordered.
**Actual:** `CopyToClipboard` computed `wrote` but only used it for suppression; `Invoke("copy")` returned `{copied:true}` and called `TouchAndNotify`; the page said “Copied to clipboard”. The next `Ctrl+V` inserts the previous clipboard contents.

**Fix direction:** return `bool`; fail on no row / no content / write failure; only `Touch`/emit on success; return `{copied:false,error}`; make `host.ts` throw so the existing page catch shows “Copy failed”. Paste already refuses on a failed write.

**Acceptance criteria**
- [x] Held clipboard → `copied:false` + error; no reorder; no “captured” event; page shows “Copy failed”.
- [x] Free clipboard → success unchanged.
- [x] Missing id → failure, never writes an empty clipboard.

**Remediation:** fixed (§5).

#### H4 — Spreadsheet identity/export is unreachable for Google Sheets, large Excel ranges, and single-column grids after edit

**Severity:** High · **Evidence:** [Executed]
**Affected:** `Core\ClipExport.cs:72-90`, `Core\ClipTags.cs:302-318`, `Core\CaptureService.cs:122-135,238-256`, `Host\ClipHost.Settings.cs:320-328`, `UI\web\src\App.tsx:55-63`

**Reproduce**
1. Copy `A1:B5` from Google Sheets → Export: only `.txt`/`.md`; no CSV; `tag:spreadsheet`/`tag:csv` miss it.
2. Copy >200,000 chars from Excel → stored `kind="text"`, zero formats; no CSV; tag search misses it.
3. Copy a one-column Excel range, edit in F2, save: `SaveEditor` only mints `kind="sheet"` when the text has a tab, so the row reverts to text and loses CSV.

**Expected:** any proven table (HTML `<table>` or TSV grid) can export CSV; large ranges remain spreadsheets; a one-column grid stays one.
**Actual:** proof is restricted to Biff/XML-Spreadsheet or `kind="sheet"`; `StoreTextOnly` stores no formats; `isGrid` requires a tab.

**Evidence (executed):** Sheets-style → `KindOf=Text`, `Export csv=REFUSED: This clip is text`, `Tags=[]`; 300,005-char Excel → `KindOf=Text`, `Export csv=REFUSED`, `Tags=[]`. The guide promises `tag:xls`/`tag:csv` and “A spreadsheet clip saves as .csv”.

**Fix direction (this wave):** allow an explicit `csv` request for a Text clip whose body is tabular (`TextGrid.IsTabular`), keep `KindOf` identity and all tag heuristics unchanged (frozen proven-only rule), add CSV to the page menu for `isTableText(preview)`, make the host filter show CSV for `.csv`, and preserve `sheet` kind on save when the row was already a sheet/Biff row. The tag gap for Google Sheets remains a documented limitation.

**Acceptance criteria**
- [x] Sheets-style item + TSV body → `Prepare("csv")` OK; page offers CSV.
- [x] 300k TSV → CSV OK.
- [x] Prose with a stray tab → still refused; tab-indented code → not a table.
- [x] One-column captured Excel row edited and saved → still exports CSV.
- [x] `tag:` semantics unchanged; guide sentences updated/reported.

**Remediation:** fixed (§5).

#### H5 — OCR always prefers English; non-English screenshots store garbage *(owner decision: OCR stays English-only)*

**Severity:** High for multi-language users · **Evidence:** [Source + the code's own measured comment]
**Affected:** `Core\OcrService.cs:135-155,246-254`; `Host\ClipHost.Settings.cs:347-396`

**Reproduce:** install English + French OCR packs; copy a French (or Hindi/Japanese) screenshot; wait for auto-OCR; search for a visible word.

**Expected:** French words, or no text. **Actual:** any installed English recogniser wins (`english ?? other`); the engine reads the screenshot as English garbage, stores it as the image's searchable body, and shows it in the editor. The guide says “Without [Hindi], Clip reads no text rather than guessing”, but the code comment records that the English engine reads Hindi as text-shaped garbage.

**Decision:** **not to be changed in this wave.** OCR is English-only by owner requirement. Required documentation action: remove/qualify the “no guessing” sentence and state that OCR is English-only and may misread other scripts.

**Remediation:** none (code); docs only when the owner asks.

#### H6 — History is plaintext in **roaming** `%APPDATA%` *(excluded from this wave)*

**Severity:** High privacy/data-safety · **Evidence:** [Source]
**Affected:** `Core\Config.cs:30-39`, `Core\ClipboardStore.cs:116-126`, `USER_GUIDE.md:307-316`

**Problem:** `clip.db` (text, HTML, RTF, images, formats), `config.json` and the WebView2 profile live in Roaming AppData; no encryption; `secure_delete` only zeroes freed pages. A domain roaming profile/UEV or a backup tool can replicate the history off the machine. The guide says “There is no cloud sync”, which is misleading for managed profiles.

**Fix direction (deferred):** `%LOCALAPPDATA%` or DPAPI at rest, retention/clear-on-exit, explicit managed-profile statement.

**Remediation:** not in this wave, per owner instruction.

#### H7 — Release gate is flaky: the image-OCR editor test fails intermittently

**Severity:** High as a gate · **Evidence:** [Executed, 1 of 2 full runs]
**Affected:** `UI\web\src\EditorOverlay.tsx:151-159,396-444`, `UI\web\e2e\editor-flows.spec.ts:112-165`

**Reproduce:** run `npm run e2e` twice. Run 1 failed at line 157 (after Re-read + Ctrl+S, “Saved” not visible); run 2 passed 74/74; isolated runs pass. The banner was a 2.6 s flash gated on `!dirty`; there was a save→reload→dirty race.

**Expected:** deterministic gate and an observable save confirmation.
**Actual:** intermittent red; a transient banner was the only signal.

**Root cause (found):** (1) the confirmation expired on a 2600 ms timer; (2) the body-reload effect had no `saving` gate and no generation check, so a `getItem` read begun before a save could resolve after it, rewrite the pre-save body and set the baseline to it, after which `setDirty(editor.getHTML() !== html)` marked the just-saved body dirty — and `showSaved` requires `!dirty`.

**Fix direction:** make “Saved” stable until the next edit/close, cancel in-flight reads while saving, drop reads that began before a completed save, and assert the stable state; repeat the OCR spec 5×.

**Acceptance criteria**
- [x] OCR spec passes `--repeat-each=5`.
- [x] Full e2e green 3× after integration (80/80 × 3).
- [x] Image OCR save still stores the words (no OCR language change).

**Remediation:** fixed (§5).

---

### 4.3 Medium

#### M1 — Text-first capture abandons coexisting images/files; short text aborts the whole capture; Outlook-style virtual files unsupported

**Evidence:** [Source] · `Core\CaptureService.cs:101-110,137-159`
**Repro/Actual:** a copy carrying a space/filename in `CF_UNICODETEXT` plus a DIB returns at the min-length check, so the image is never stored. An Outlook attachment (`FileGroupDescriptorW`/`FileContents`, no `CF_HDROP`) is not captured as files.
**Expected:** fall through to image/files when the text is below the threshold; support virtual files or document the limit.
**Fix:** do not return on short text; attempt image/file capture; support FileGroupDescriptor or state the limitation.

#### M2 — Dedupe silently downgrades a rich clip

**Evidence:** [Executed] · `Core\ClipboardStore.Items.cs:140-165`, `Core\CaptureService.cs:213`
**Repro:** copy `same words` from Word, then from Notepad.
**Actual:** `dedupe hit=True, html after=<null>, formats after=0`. The rich snapshot is deleted because `keepStoredBody` is only true when the clipboard stayed locked.
**Expected/fix:** keep the stored rich body when the new capture has none, or merge; update only when the new copy is richer.

#### M3 — Every clip over 200k chars loses all formats/HTML, for every app, silently

**Evidence:** [Source] · `Core\LargeClipPolicy.cs:17,47-48`, `Core\CaptureService.cs:122-135,238-256`
**Repro:** copy a 250k-char Word/Google Docs selection.
**Actual:** `StoreTextOnly` writes an empty formats list and only plain text; no toast. The guide only promises a 10 MB format budget, not a 200k fidelity cliff.
**Fix:** base text-only on producer/format budget, not a universal char count; at least toast the loss.

#### M4 — Standard clipboard formats are restored as custom names

**Evidence:** [Executed reflection probe] · `Interop\ClipboardFormats.cs:20-35` vs `263-274`
**Actual:** `Tiff → 0xC362`, `Dif → 0xC318`, `SymbolicLink → 0xC388`, `OemText → 0xC389`, `WaveAudio → 0xC38A`, `Riff → 0xC38B`, `PenData → 0xC38C`, `DeviceIndependentBitmapV5 → 0xC31E` — all custom, so a target asking the standard id (4,5,6,7,10,11,12,17) sees nothing.
**Fix:** map every captured standard name back to its id; add a round-trip test per format.

#### M5 — Search grammar/folding is not global

**Evidence:** [Executed] · `Core\ClipSearch.cs:38-43,61-75`, `Core\SearchService.cs:14-15`
**Actual:** `-1` is an exclusion; `Straße` is not found by `STRASSE`; `İstanbul` not by `istanbul`; `résumé` not by `resume`.
**Fix:** treat `-` before a digit as text (or require a space); use a Unicode fold (normalise + invariant case, and optionally strip diacritics) for search.

#### M6 — Hard 1,000-row list and 500-hit search caps, no paging, while the setting allows 5,000

**Evidence:** [Source] · `UI\web\src\App.tsx:252,329,350`, `Host\ClipHost.Queries.cs:76-104`
**Repro:** set History limit 5,000; store 1,500 clips; the count says 1,500 but only 1,000 rows load; search shows 500 of N.
**Fix:** paginate/load-more, or cap the setting at 1,000 until paging exists; keep the total truthful.

#### M7 — Plain paste of an image with no OCR text reports success and pastes nothing

**Evidence:** [Source] · `Host\ClipHost.Actions.cs:169-187,193-231`, `Interop\PasteInjector.cs:67-71`
**Repro:** select an image, Shift+Enter.
**Actual:** writes `item.Text ?? ""` (empty before OCR) and reports “Pasted as plain text”; `PasteLatestPlain` explicitly returns for images, so the global hotkey does nothing when the newest row is an image.
**Fix:** refuse plain paste when the body is empty, or paste the PNG; fall back to the newest text-bearing row for the hotkey. *(The Copy path for this case now fails honestly — H3 — instead of writing an empty string.)*

#### M8 — `ExcelGuard` refuses legitimate under-budget ranges and can read the wrong Excel instance

**Evidence:** [Executed arithmetic] · `Core\LargeClipPolicy.cs:42-45`, `Interop\ExcelGuard.cs:18-34,62-102`
**Repro:** 600,000 short cells (IDs): the 20-bytes/cell estimate crosses 10 MB, so history is skipped with “over the 10 MB text limit” although the TSV is ~2 MB.
**Actual/fix:** conservative estimate plus a message that states the wrong reason; the ROT-active selection may not be the clipboard owner. Use a lower-bound estimate / higher threshold, verify the instance, and make the toast honest.

#### M9 — CSV is not type/security safe

**Evidence:** [Executed] · `Core\ClipExport.cs:422-442`
**Actual:** body `=1+1,+4912345`; Excel evaluates/mangles formulas on open. Leading zeros and dates are documented losses; formula execution is not mitigated.
**Fix:** offer XLSX, or prefix formula-initiating characters and document; at minimum warn in the export UI.

#### M10 — Storage is advisory-only; pins/tabs are exempt from every cap; disk-full is misreported

**Evidence:** [Source] · `Core\Config.cs:93-95`, `Core\ClipboardStore.Items.cs:585-604`, `Core\CaptureService.cs:218-223`, `UI\ShellWindow.Events.cs:108-110`
**Actual:** `MaxStorageBytes` toasts once per run; `EnforceCap` ignores `tab_id IS NOT NULL`; `SQLITE_FULL` becomes “database is busy. Try copying it again.”
**Fix:** enforce a real budget with export/clear, cap pinned/tab content, distinguish disk-full.

#### M11 — Large-clip preview still loads the full body on the UI thread; a single-line huge clip bypasses the 500-row head

**Evidence:** [Source] · `Host\ClipHost.cs:157-175`, `Core\ClipboardStore.Items.cs:326-334`, `Core\LargeClipPolicy.cs:133-149`, `EditorOverlay.tsx:165-168`
**Actual:** `getItemPreview` calls `GetText` (full body) on the UI thread; `TakeTopRows` on a single 5M-char line returns the whole line, so `truncated=false` and the entire body goes into TipTap.
**Fix:** read the head in SQL or on the read queue; cap the head by characters as well as rows.

#### M12 — `MinTextLength=3` silently drops 1–2 character clips and is not in Settings

**Evidence:** [Source/documented] · `Core\Config.cs:83`, `Core\CaptureService.cs:110`
**Repro:** copy one Chinese character, an emoji, `42`, `OK`, a currency symbol → nothing, no toast.
**Fix:** expose it in Settings, default to 1, or toast the skip.

#### M13 — Default global `Ctrl+Shift+V` hijacks a common browser/editor shortcut

**Evidence:** [Source] · `Core\Config.cs:58`, `App.V2.cs:209,218`, `HotKeyWindow.cs:30-31`
**Actual:** the OS gives the chord to Clip, so the app's own paste-as-plain no longer runs.
**Fix:** choose a non-conflicting default (e.g. Ctrl+Alt+V) or detect/report the conflict; keep it configurable.

#### M14 — Ignore-format check treats presence of value-based privacy formats as opt-out

**Evidence:** [Source] · `Core\Config.cs:73-82`, `Core\CaptureService.cs:70-71`
**Actual:** `CanIncludeInClipboardHistory = 1` (explicit allow) is skipped because only presence is checked.
**Fix:** read the DWORD for the two value-based formats; keep presence-only for `Clipboard Viewer Ignore`/`ExcludeClipboardContentFromMonitorProcessing`.

#### M15 — “Open in app”/`.html` export writes unsanitised clipboard HTML

**Evidence:** [Source] · `Core\ClipExport.cs:196-232`, `Host\ClipHost.Export.cs:122-173`
**Actual:** `TryOpenHtmlFragment` only checks for `<table`; `WrapHtml` embeds the raw fragment, so a `<script>` in copied HTML runs when the temp file opens.
**Fix:** sanitise with the row allowlist and add a restrictive CSP to `WrapHtml`.

---

### 4.4 Low

| # | Finding | Evidence / fix |
|---|---|---|
| L1 | Unknown `tag:zzz` searches the literal token `tag:zzz` (usually no hits) while saying it was searched as text. | `Core\ClipSearch.cs:72-74`; search the name without the prefix, or say so. |
| L2 | Window titles are not searched for clips that have text. | `Core\ClipSearch.cs:209-222`; include `WindowTitle` or document it. |
| L3 | Deleting a tab permanently purges its clips; no export/undo (row deletes have undo, tab purges do not). | `Core\ClipboardStore.Tabs.cs:56-89`, `Host\ClipHost.Tabs.cs:52-66`; offer move/export before delete. |
| L4 | Undo buffer keeps full images/format blobs for the session. | `Host\ClipHost.Actions.cs:20-21,60-62`; trim to last N / drop blobs. |
| L5 | DIB image path decodes before the dimension guard; only PNG gets a header pre-check. | `Core\CaptureService.cs:318-336`; read DIB dimensions first. |
| L6 | Export writes directly over the target; a crash mid-write truncates it. “Open in app” temp files accumulate. | `Core\ClipExport.cs:380-385`, `Host\ClipHost.Export.cs:161-173`; temp sibling + move; cleanup. |
| L7 | `Update` leaves stale `size_bytes`/`uris` after an edit. | `Core\ClipboardStore.Items.cs:185-198`; recompute/clear. |
| L8 | No schema `user_version`; migration is probe-based. | `Core\ClipboardStore.cs:130-184`; stamp a version. |
| L9 | Two OS sessions of one user can each run an instance (per-session mutex) and share the DB and `config.json.tmp`. | `App.V2.cs:41`, `Core\Config.cs:188-196`; `Global\` mutex / unique temp name. |
| L10 | UI strings and date formatters are English/en-GB only. | `UI\web\src\format.ts:16-22`; localisation pass (not scored as logic). |
| L11 | Save dialog filter/DefaultExt may append `.txt` when the Markdown filter is selected. **[Missing: verify live]** | `Host\ClipHost.Export.cs:88-113`; set the extension from the selected filter. *(The filter now follows the planned extension; the typed-vs-selected mismatch is still unverified.)* |
| L12 | `Delete` returns success when only some ids existed; a stale id silently vanishes from the undo set. | `Host\ClipHost.Actions.cs:50-67`; report missing ids. |

---

## 5. Remediation delivered (this wave)

Scope: **C1, H1, H2, H3, H4, H7 only.** H5 is an owner decision (OCR English-only); H6 is deferred. No packaging/signing work.

| ID | What changed | Files | Status |
|---|---|---|---|
| C1 + H7 | Stored text is now a JSON walk (`documentTextOf`): a hard break becomes `\n`, a cell holding TAB/CR/LF is quoted with doubled inner quotes, `colspan`/`rowspan` expand into a full occupancy grid. “Saved” is a state cleared by the next edit, not a 2.6 s timer; a body read that began before a save landed is dropped (`saveSeq`). | `tsvTable.ts`, `EditorOverlay.tsx`, `mock.ts`, `excelClips.ts`, `editor-text-plane.spec.ts`, `editor-flows.spec.ts` | **fixed, tested** |
| H1 | `Stamp()` and tab `created_at` format with `CultureInfo.InvariantCulture`; the toast parses invariant. Old non-Gregorian rows are deliberately not migrated (ambiguous Hijri vs Persian). | `ClipboardItem.cs`, `ClipboardStore.Tabs.cs`, `NotificationWindow.xaml.cs`, `TimestampCultureTests.cs` | **fixed, tested** |
| H2 + H4 | CSV delimiter follows `CurrentCulture.TextInfo.ListSeparator` (fallback `,`), quoting tracks the active delimiter, BOM/CRLF kept, no `sep=` line. An explicit `csv` request now succeeds for a tabular `Text` clip (Google Sheets, >200k ranges); `auto` still yields `.txt`. The Save dialog filters by the planned extension, and `SaveEditor` keeps `kind="sheet"` for one-column grids. | `ClipExport.cs`, `ClipHost.Export.cs`, `ClipHost.Settings.cs`, `App.tsx`, `ClipExportSheetTests.cs`, `CsvLocaleTests.cs` | **fixed, tested** |
| M1 + M12 | `MinTextLength` default 1 (a stored 3, the old default with no Settings UI, loads as 1); text below the threshold falls through to the file/image paths; whitespace-only text still stores nothing (a blank Excel cell must not become a cell picture). Outlook virtual files remain unsupported. | `CaptureService.cs`, `Config.cs`, `ConfigTests.cs` | **fixed, tested (config)** |
| M2 | A plain-only recopy (Text/UnicodeText/OemText/Locale, no HTML/RTF) of the same text moves the row to the top but keeps the stored rich body. | `ClipboardStore.Items.cs`, `ClipboardStoreDedupeTests.cs` | **fixed, tested** |
| M4 | `FormatId` reverse-looks-up `StandardNames`, so all 13 standard ids restore as standard; `IsFormatOnClipboard` uses it too. | `ClipboardFormats.cs` | **fixed (no unit harness for Win32)** |
| M5 (part) | `-1`, `-500`, `-.5` search as text; `-word`/`-"phrase"`/`-tag:` still exclude. One rule (`ClipSearch.IsExcluded`) used by Core, Host and the mock. Accent/case folding dropped: the app is English-only by owner decision. | `ClipSearch.cs`, `ClipHost.Queries.cs`, `mock.ts`, `ClipSearchTests.cs` | **fixed, tested** |
| M7 | Plain paste or plain copy of a clip with no text replies “This clip has no plain text. Paste it normally instead.” while the shell is still visible; no false “Pasted”. | `ClipHost.Actions.cs`, `ClipHost.cs` | **fixed** |
| M15 | `WrapHtml` adds a CSP (`default-src 'none'; style-src 'unsafe-inline'; img-src data: https:`), so copied scripts never run in the opened file. | `ClipExport.cs`, `ClipExportTests.cs` | **fixed, tested** |
| M6 | History limit capped at 1,000 (`Config.MaxItemsCap`) in the load normaliser, the host's set-config clamp and the Settings slider; the list now always shows every counted row. A saved value above 1,000 loads as 1,000 and the next capture's `EnforceCap` deletes the oldest unpinned rows beyond it. Search still shows at most 500 hits (residual). | `Config.cs`, `ClipHost.Settings.cs`, `SettingsDialog.tsx`, `USER_GUIDE.md`, `ConfigTests.cs` | **fixed, tested** |
| M11 | The preview head is capped at 200,000 chars (`LargeClipPolicy.PreviewChars`), surrogate-safe, so a 5M single-line clip opens truncated with the read-only banner. Residual: the full body is still read once to count the totals. | `LargeClipPolicy.cs`, `mock.ts`, `LargeClipPolicyTests.cs` | **fixed, tested** |
| H3 | `CopyToClipboard` returns `bool`; a missing id, an empty body or a failed write replies `{copied:false,error}` with no reorder, no toast and no suppression; `host.ts` throws so the page shows “Copy failed”. | `ClipHost.Queries.cs`, `ClipHost.cs`, `host.ts` | **fixed, tested** |

Evidence: C1 fails 4/4 on the old writer and passes 5/5 on the new one (Alt+Enter cell → `"Additions 1st Half\n(upto 03/10)"`, merged header → `['','B3','C3b']` occupancy); H1 tests pass under th-TH/ar-SA/fa-IR; H2 pins `Preis;Menge` / `1,5;00042` on de-DE and the RFC quoting on en-US; H3 harness shows `False` twice on a held clipboard, order unchanged, `True` on a free one.

**Residual limits of this wave (not regressions):** `tag:xls`/`tag:csv` still miss Google Sheets and >200k ranges (tag heuristics intentionally frozen); the row-menu Export now saves CSV for any tabular text clip; plain-copying an image-only clip now fails instead of silently writing an empty string; the editor's own Export button still sends `auto`, so a Sheets clip exported from inside the editor saves `.txt` (the row menu gives CSV).

### 5.1 Release gate (run on the integrated tree)

```powershell
dotnet build C:\Users\mayan\CascadeProjects\Clipboard\Clip.csproj -c Release
dotnet test C:\Users\mayan\CascadeProjects\Clipboard\tests\Clip.Tests\Clip.Tests.csproj -c Release
cd C:\Users\mayan\CascadeProjects\Clipboard\UI\web
npm.cmd run typecheck
npm.cmd run build
npm.cmd run e2e
```

**Result:** build **0 warnings / 0 errors**; unit tests **465/465** (451 + 5 timestamp + 9 export); typecheck clean; page built (`dist/index.html` 3,278.67 kB); Playwright **80/80 on three consecutive full runs** (74 pre-existing + 6 new: 5 text-plane, 1 save-state); OCR spec `--repeat-each=5` → **5/5**. The pre-fix flake at `editor-flows.spec.ts:157` did not recur in any run.

### 5.2 Non-goals for this wave

- **OCR language selection (H5):** OCR remains English-only; only the guide sentence that promises “no guessing” needs an owner-approved correction.
- **Roaming/plaintext storage (H6):** deferred.
- UI localisation, packaging, signing, visual design.

---

## 6. Missing evidence / open questions

1. **No live Google Sheets/LibreOffice copy** was performed. The Sheets finding is proven from `KindOf`/`ClipTags` plus a synthetic payload; LibreOffice may or may not offer Biff.
2. **No live Excel edit-save of a multi-line/merged cell.** C1 is proven from the serialiser and TipTap `getTextBetween`; the new fixtures are hand-written to Excel's `<br>`/`colspan` markup.
3. **No non-English OCR run.** H5 is proven from language selection plus the code's own measured comment.
4. **The copy-failure race** was executed in a scratch harness with a held clipboard for the host method, not through a live WebView2 page.
5. **Format-id restore** was confirmed by reflection, not by a live paste into a TIFF/WAV consumer.
6. **No load test at maximum settings** (5,000 items with 10 MB bodies). Volume numbers below are 3,000 × 1,300 chars.
7. **No live th-TH/ar-SA/fa-IR Windows profile.** .NET culture formatting + Node `new Date` were used; the page path is unambiguous.
8. **UI localisation/RTL** was not assessed.

---

## 7. Executed evidence appendix

### 7.1 Preview / truncation boundary (emoji)

```
stored code points = 1201 (utf16 units 2402)
preview utf16 units = 2400, IsTruncated = True, Remaining = 1
full body equal    = True
```

### 7.2 Volume (3,000 rows × 1,300 chars)

```
insert 3000 rows   = 803 ms, db+wal = 19036 KB
GetRecent(1000)    = 9 ms, rows = 1000, all truncated = True
Counts()           = 0 ms -> (3001, 0)
EnforceCap(200)    = 187 ms -> remaining (200, 0)
tail scan 200 rows = 8 ms, hits = 1
```

### 7.3 Google Sheets / large Excel / CSV / parse / search / dedupe

```
Sheets-style:  KindOf=Text, Export csv=REFUSED: This clip is text, Tags=[]
300k Excel:    KindOf=Text, Export csv=REFUSED: This clip is text, Tags=[]
de-DE CSV:     extension=.csv, BOM=True
               Preis,Menge\r\n"1,5",00042\r\n
injection:     =1+1,+4912345\r\n
quoted cell:   input "He said ""hi"""\tplain  ->  cell[0][0] = "He said ""hi""" (literal)
-tag search:   query '-1' terms=[-1]; row 'Opening balance -1' matches = False
case fold:     Straße/STRASSE=False, İstanbul/istanbul=False, résumé/resume=False
dedupe:        hit=True, html after=<null>, formats after=0
```

Post-fix: the same Sheets-style and 300k rows now return `.csv` on an explicit request (`Prepare("csv")`), and de-DE returns `Preis;Menge\r\n1,5;00042\r\n`.

### 7.4 Standard format ids (reflection against built `Clip.dll`)

```
Text 0x0001 standard        DeviceIndependentBitmap 0x0008 standard
Tiff 0xC362 custom          DeviceIndependentBitmapV5 0xC31E custom
Dif 0xC318 custom           UnicodeText 0x000D standard
SymbolicLink 0xC388 custom  FileDrop 0x000F standard
OemText 0xC389 custom       Locale 0x0010 standard
WaveAudio 0xC38A custom     HTML Format 0xC0FB custom (registered, correct)
Riff 0xC38B custom          Biff12 0xC2F1 custom (registered, correct)
PenData 0xC38C custom
```

### 7.5 Culture timestamps

```
en-US  -> 2026-11-30T16:18:16.325   invariant parse: 2026-11-30
th-TH  -> 2569-11-30T16:18:16.361   invariant parse: 2569-11-30
ar-SA  -> 1448-06-20T16:18:16.367   invariant parse: 1448-06-20
fa-IR  -> 1405-09-09T16:18:16.371   invariant parse: 1405-09-09
Node: new Date('2569-11-30T16:18:16.325') -> Thu Nov 30 2569 ... (2026 - 543)
```

### 7.6 Editor text plane (post-fix, read back through the mock copy path)

```
Alt+Enter cell:  "Additions 1st Half\n(upto 03/10)"\tAmount\r\nJanuary!\t1,200\r\nFebruary\t900
                 parseTableRows -> [['Additions 1st Half\n(upto 03/10)','Amount'],['January!','1,200'],['February','900']]
Merged header:   [['Merged Header!','','C3'],['Span2','B2','C2'],['','B3','C3b'],['A4','B4','C4']]
Prose rich clip: 'Hour formats\nH — …\nHH — … tail' (no tabs, isTableText=false)
Tab-indented:    '\tif (ready) {\n\t\trun()X\n\t}' (isTableText=false)
```

---

## 8. Top 3 logic improvements before global release

1. **Make time and locale semantics invariant end-to-end.** *(Delivered: H1 + H2.)* Invariant Gregorian `captured_at`/`created_at`, invariant parsing in the toast, and tests for th-TH/ar-SA/fa-IR; the CSV delimiter now follows the user's list separator. This removes the “543 years in the future / everything is Today” and “one column in Excel” failures.
2. **Make the spreadsheet path truthful from capture to export.** *(Delivered: C1 + H4, partly.)* A table is now recognised from its TSV body for an explicit CSV export, hard breaks and colspans survive an editor save, one-column grids keep their kind, and the Save dialog offers the planned format. Still open: the 200k fidelity cliff (M3), the over-conservative cell guard (M8), type/formula safety (M9), and the tag gap for Google Sheets.
3. **Make every “success” real and every loss visible.** *(Delivered: H3 + H7; partly.)* Copy now verifies the clipboard write and never reorders on failure; the save confirmation is a state, and the release gate is deterministic. Still open: a short text aborting an image/file capture (M1), dedupe erasing the richer snapshot (M2), plain paste of an image reporting success (M7), and OCR staying English-only as an explicit product rule that the guide must state (H5).
