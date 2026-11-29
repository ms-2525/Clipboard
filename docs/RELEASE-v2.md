# Clip v2 - release record (28/11/2026)

**Artifact:** `dist\Clip.exe` - 206,737,862 bytes, self-contained single file (no .NET install needed).
SHA-256 `752826833AA5BFAE814924521D6B13F9C383919272A5857FA202286CC71308A3`. The binary is **unsigned**.
The web page is embedded and carries the per-build stamp `clip-build content=1795890509960`; the
`build-release.cmd` guard proves that exact stamp is inside the published exe (the old name-only marker
passed on stale builds). Nothing needs to sit beside the exe.

**Signing / Smart App Control:** the owner turned Smart App Control **off** on this PC (29 Nov), and
the local "Vibe Coding" certificate authority used for testing was removed from every certificate
store at the owner's request. This artifact is therefore unsigned and runs because SAC is off. A local
self-signed chain was proven **insufficient** for SAC (a Valid signature was still blocked; the signed
DLL was blocked through the `dotnet` host, `0x800711C7`). Customer distribution still needs a purchased
code-signing certificate and ideally an installer.

**Branch:** generated from `master`'s working tree on 28 Nov 2026, which also contains the Excel-fidelity
work. `--legacy` is **not** reachable in this build; the old claim is removed. The full buyer audit is
`docs\AUDIT-buyer-2026-11-28.md`.

## What is in it

- The whole tested clipboard engine (`Core\` + `Interop\`) unchanged: CF_HTML, RTF, CF_HDROP, CF_DIB/DIBV5,
  named formats, dedupe, cap, password-manager exclusions, SendInput paste.
- A React 19 + TipTap UI in one warm WebView2: rows with index, up to 10 lines, provenance and automatic
  tags; virtualised list (8-20 rows in the DOM for 1,000 clips); light/dark; 430-900 px; zoom 80-150 %.
- Keyboard first: the window lands focus on the selected row, Up/Down move and wrap, Left/Right change
  tab (wrapping), typing starts a search, Esc clears it and a second Esc hides, F2 opens and closes the
  editor (a discard prompt only when the body changed), Ctrl+1-Ctrl+9 paste the visible row and a bare
  digit is search text; the Settings icon is always in the top bar.
- Tag search (`image:`, `excel:`, `code:`, `-tag:`, phrases, unknown tags fall back to text), the
  explicit **`tag:`** prefix (`tag:image`, `tag:excel`, `-tag:files`), full-body search including text
  past the 1,200-character preview, and a built-in **Images** tab (a live `image:` view, never a folder).
- Tabs: create, rename, delete (warns "its N clips will be deleted, and this cannot be undone"), move a
  clip by context menu, Ctrl+M picker or Ctrl+Shift+Left/Right; Ctrl+T filters by a clip's tags.
- Editor: F2 overlay, full TipTap toolbar, CF_HTML round-trip, dirty discard, focus trap.
- Export: Ctrl+E quick-saves with the host's default format (.txt / .md / .csv / .png by clip kind).
  CSV is RFC 4180 with a UTF-8 BOM and no `sep=`; Excel may still reinterpret `007` and `=1+1` on
  open. There is no format-picker menu on Ctrl+E.
- Offline OCR of captured images via Windows.Media.Ocr; text stored in the clip, searchable, marked
  "Text read from image". English only on this machine; Hindi OCR was explicitly skipped for this
  release (owner decision) and needs a Windows language pack if it is ever wanted.
- Native tray, global hotkey, auto-fitting toast (**width and height both follow content**, capped at the
  configured maximum), single instance, autostart, corruption recovery with a notice, a first-run hint
  naming the hotkey, a real-toast **Preview** in Settings and a **Known limits** note on the same page.
- A dropped over-budget clipboard format is named in a toast instead of vanishing (named standard
  formats; unnamed registered formats are still skipped). Image decode, thumbnail and SHA-256 run on a
  worker; the whole multi-format snapshot for text/rich copies still runs on the UI thread.

## Measured

| Metric | Value |
|---|---|
| Warm show, keypress → window visible (external, 150 % DPI) | **97.9 ms median** / 110.7 p90 / 81.4 min (19 samples) |
| Cold first `Alt+V` (0.4 s after launch) | **160.8 ms**; process start → visible 688 ms |
| Internal show path (in-app probe) | 3.5 ms median (the OS hotkey + window animation dominate the numbers above) |
| First-ever launch after an update | 10.8 s inside `Process.Start` (single-file extraction / AV), then 11-15 ms |
| Release exe at idle | 527.5 MB working set / 270.5 MB private, 7 processes |
| OCR accuracy, real screenshot | 93.7 % of characters |
| Full-body search | 9.3-12.4 ms p50 at 1,000 clips |
| Migration of the real 38-row DB | lossless, identical row and blob digests |
| Build | 0 warnings, 0 errors; `tsc --noEmit` clean; `npm run e2e` **61/61** in ~1.3 min; xUnit **48/48** |

## Verification state

- **Page gate:** 61/61 Playwright tests on the built page (8 spec files) and 48/48 xUnit; `tsc --noEmit`
  clean; Release build 0 warnings. The suite covers arrows/wrap, search, tabs, Ctrl+1..9, F2, discard,
  editor save races, settings, Excel tables, the tag picker, the storage notice and zero network/console
  noise.
- **Buyer audit 28 Nov:** ten independent sub-agents audited the tree. Fixed P1s: Clear-history
  compaction (WAL checkpoint), unclamped `maxItems` (could wipe history), the post-save typing race,
  dark-mode Excel fills, owner data shipped in the mock fixtures, and the stale artifact. The full
  finding-and-fix list is `docs\AUDIT-buyer-2026-11-28.md`.
- **Live pass on the earlier isolated build:** first-run state; capture of a 2 MB clip; hotkey open;
  list; search; Enter-paste of the exact text into a real target; Esc in the editor and in Settings
  both kept the shell open. The final unsigned artifact launched and is running on this PC with Smart
  App Control off.
- **No open P0.** The remaining open items are named below and in the audit document.

## Known limits (named, not hidden)

1. **Not run live:** the Office paste matrix (Excel→Excel, Word RTF, Chrome HTML, Paint/Photos) and a
   real IME. Cold first `Alt+V` is unmeasured on this artifact (last: 160.8 ms cold / 97.9 ms warm on an
   earlier build). The 1,000-item scroll/memory acceptance is also unmeasured on this artifact.
2. **Memory** is WebView2-heavy (~500 MB working set idle on the previous artifact; re-measure).
3. **Paste needs the target's editor to hold internal focus.** If a window is foreground but its text
   area is not focused, nothing lands; click into the document or paste again.
4. **OCR cannot be trusted for amounts:** neither engine reads the rupee sign, and Indian digit grouping
   is lost. It is for finding a screenshot, never for a figure.
5. **`CF_DIBV5`** is restored as a custom clipboard format, not under its own name - a Win32 limit shared
   with the old app.
6. **Product choices:** Ctrl+E quick-saves with the default format (no picker menu); a single `Delete`
   is immediate with Ctrl+Z undo (a multi-row range asks first); Settings keeps a fixed height, so short
   panes have dead space.
7. **Deleting a tab permanently deletes its clips after a confirm;** there is no tab-level undo.
8. **Large Excel sheets:** 10k cells cost ~0.5 s and ~2 MB of HTML; editing a sheet that large can hit
   the 2 MB editor save cap. Nine files still exceed the 400-line budget.
9. **History is plaintext** in the user profile (per-user ACL only): no encryption, no sensitive-clip
   flag. There is no installer, Apps-list uninstall entry, code signing or auto-update; deleting the
   exe leaves `%APPDATA%\Clip` and its WebView2 profile behind. The app runs on this PC because Smart
   App Control is **off**; customer machines with SAC on will block an unsigned build — use a
   purchased certificate and an installer for distribution.
10. **Whole clipboard snapshots for text/rich copies still run on the UI thread** (the measured Excel
    pass is ~237 ms after dropping OLE plumbing). Unnamed registered clipboard formats are skipped
    without a notice; named standard formats and the byte budget are reported.
11. **`dist-fd`** needs the .NET 10 desktop runtime; the self-contained exe is x64 only.

## How to publish

From this worktree: `build-release.cmd` (rebuilds the web bundle when stale, **stamps the page**,
publishes to `dist`, proves that exact stamp is inside the exe, then starts it). A plain `dotnet publish`
does not stamp; the guard lives in the script.
