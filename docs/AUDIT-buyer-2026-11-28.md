# Clip — buyer's due-diligence audit (28 Nov 2026)

**Verdict:** the product is shippable for its core promise — copy anything, find it, paste it back
locally — with a named list of limits below. This pass found and fixed 2 P1 data-safety defects, a
privacy-contract gap, a lost-keystroke editor bug, a dark-mode Excel regression, a shipped-fixture
privacy leak and a stale release artifact. The remaining open items are listed honestly at the end;
none is a crash or data-loss bug.

## How this was tested

Ten independent sub-agents audited disjoint areas (core data, capture/interop, host bridge/lifecycle,
web UI logic, fresh visual pass, security/privacy, packaging, claims vs reality, Excel fidelity, and a
second UI pass). The tree was dirty (in-progress Excel work); every agent audited the working tree,
read-only. I then ran the deterministic gates and a live pass on an isolated profile:

| Gate | Result |
|---|---|
| `dotnet build -c Release` | **0 warnings, 0 errors** |
| `dotnet test tests\Clip.Tests` | **48/48 passed** |
| `cd UI\web; npm.cmd run typecheck` | **clean** |
| `cd UI\web; npm.cmd run e2e` | **61/61 passed** (8 spec files) |
| `dotnet publish … -o dist` | **one self-contained exe**, 206,737,862 B, **unsigned** (SAC off on this PC) |
| Embed stamp | the exe contains the page's per-build stamp `clip-build content=1795890509960` |
| Artifact SHA-256 | `752826833AA5BFAE814924521D6B13F9C383919272A5857FA202286CC71308A3` |

## Smart App Control (resolved on this PC, still a distribution caveat)

**Smart App Control** was On (`VerifiedAndReputablePolicyState = 1`) and blocked every locally built
binary, including a **Validly signed** one:

- Signed by a local CA leaf, `Get-AuthenticodeSignature` = **Valid** ("Signature verified"), local
  root trusted → launch still blocked (“An Application Control policy has blocked this file”;
  CodeIntegrity event 3033 “did not meet the Enterprise signing level requirements”).
- The signed DLL through the Microsoft-signed `dotnet` host was blocked too:
  `FileLoadException … (0x800711C7)`.
- A copy in `%TEMP%` was blocked the same way.

A local self-signed chain cannot satisfy SAC; it requires a certificate with **public reputation**.
**Resolution (29 Nov):** the owner turned Smart App Control **off** (`state = 0`), the local
“Vibe Coding” certificate authority and leaf were deleted from every certificate store, and the
unsigned build now launches (`Clip.exe` running, ~195 MB WS). **Distribution caveat:** a customer
machine with SAC on will block this unsigned build; ship a purchase-signed build and an installer.

Live pass on the published exe with `%APPDATA%` redirected to a throwaway profile: first-run state,
capture of a 2 MB clip, hotkey open, live list, search, Enter-paste of the exact text into a real
target, editor Esc, Settings Esc. Settings/Storage was additionally exercised at the store level
(xUnit) and by a live capture; the automated click path into Settings was limited by Windows
foreground rules (see "What was not proven").

## Fixed in this pass

### Data safety and correctness
- **Clear history never shrank the file.** `VACUUM` in WAL mode does not move the compacted pages home;
  the Settings meter kept reading the old peak size. `Clear()` now runs a truncating checkpoint (with
  one retry) and wraps its deletes in a transaction. Proven: 12.9 MB → 49,152 B, pinned rows intact
  (`tests\Clip.Tests\ClipboardStoreClearTests.cs`; Python WAL reproduction in the audit notes).
- **A hand-edited `maxItems: 0` deleted the whole history on the next copy.** Every config value is now
  clamped on load (`Core\Config.cs`), including hotkey, theme, limits and toast geometry.
- **A locked `config.json` was treated as corrupt**, overwritten with defaults, and re-armed autostart.
  A file that cannot be read is no longer replaced; corrupt JSON still gets defaults. Saves are atomic
  (temp + rename).
- **A non-corruption SQLite error could block 30 s and then kill the process.** The connection now sets
  `busy_timeout=3000`; a capture write that still fails reports "not saved" instead of escaping the
  dispatcher.
- **`DELETE`/`Clear` were two implicit transactions** (orphan format blobs on a crash). Both are now one.
- **The list index was not covering** (`size_bytes` missing) and `ix_list` was rebuilt to include it.
- **Clear history kept the in-memory undo buffer** (full image blobs restorable after a clear). It is
  dropped with the rows.
- **Deleted pages could be carved from the database.** `PRAGMA secure_delete=ON` is set; the WAL is
  truncated on Clear.

### Editor and keyboard
- **Typing immediately after Ctrl+S could be lost or reordered.** The post-save reload treated the
  live document as saved, entered the loading state, and re-focused the caret at the start. The
  baseline is now the snapshot actually written; the reload re-checks the document after the async
  read, stays silent for a same-clip refresh, and never moves the caret. Regression test
  `editor-flows.spec.ts:220` now passes 8/8 under repetition.
- **The storage modal did not disable the key matrix** (Delete/Ctrl+P/Ctrl+Z acted behind it).
- **A partial multi-delete** dropped only the rows the host actually removed and offers only those to
  Ctrl+Z; a failed first delete no longer claims an undo entry.
- **Ctrl+Z in the search box** now belongs to the field; **Ctrl+T** works from an empty focused search;
  **Shift+Tab** no longer commits a tag suggestion; arrows over an empty tag list move the list instead
  of dying.
- **Cancel in Settings** now restores the saved theme instead of leaving the previewed one.

### Privacy and security
- **Windows privacy opt-outs were ignored.** `CanIncludeInClipboardHistory` and
  `CanUploadToCloudClipboard` are now honoured on capture (a password manager's request is respected).
  Clip's own writes set both markers, plus `Clipboard Viewer Ignore`, so Win+V and cloud clipboard do
  not ingest them.
- **Owner data shipped in the exe.** The `?mock=real` fixtures contained the owner's paths, project
  name and real ledger figures. They are now same-shape synthetic values; the structural tests are
  unchanged.
- **The bridge accepted messages from any origin**, and `data:text/html` navigation was allowed. The
  host now accepts only `https://clip.local`, the DEBUG dev origin, or the no-bundle fallback;
  `data:`/`file:`/`http:` navigation is refused. `CLIP_WEB_URL` is DEBUG-only.
- **No CSP.** The page now ships `default-src 'none'` with only its own inline script/style, data/blob
  images and inline fonts; `connect-src 'none'`. WebView2 denies every permission request and cancels
  downloads by default.
- **Clipboard formats were dropped silently.** Standard formats that had no name (SYLK, DIF, TIFF, OEM
  text, pen data, RIFF/WAVE) are named and counted against the budget; a large blob is refused by
  `GlobalSize` before it is copied into memory.
- **Images were snapshotted twice and raised a false over-budget toast** (a 2560×1440 DIB exceeds the
  10 MB format budget). The format snapshot is skipped for image clips; the image blob is the payload.
- **A refused `SendInput` still claimed success.** The chord's return count is checked and the host
  reports a precise "Windows blocked the paste" instead of `pasted:true`.
- **Crash logs grew without bound**; one previous generation is kept. A shell-start failure is logged
  and named instead of always claiming WebView2 is missing; an unwritable data folder shows a dialog
  with the path.

### Visual / UX
- **Dark first paint:** the theme is applied by an inline bootstrap before React mounts.
- **Settings at 430:** the section nav wraps (all seven sections reachable) instead of clipping after
  "Ap".
- **Tab strip at 430:** a right-edge fade cues more tabs, and the active tab is scrolled into view.
- **Editor footer** (character count, save state, Ctrl+S/Esc) is outside the scrolling sheet, so it is
  visible on any length of clip.
- **Image rows** use the contracted 96×60 thumbnail again (they had grown to a full-width 240 px image).
- **Selection** has the 3 px accent rail; **index** is a fixed 31 px at `1000`; **tabs** show a focus
  ring; **toasts** cap at two at 430; **storage meter** has a visible minimum fill; the **Shortcuts**
  pane is a two-column grid.
- **Excel fills in dark mode:** filled cells now choose black or white ink for their own fill instead of
  inheriting the row's near-white ink (the "cells are not showing" symptom, inverted). Per-side borders
  (header underlines, total rules) survive the base `border:none` reset. Non-Excel table backgrounds
  are dropped, as the row rule requires.

### Packaging
- The shipped `dist\Clip.exe` embedded a page older than the source. It is rebuilt from this tree.
- The embed guard was name-only and passed on any stale build. `build-release.cmd` now stamps the page
  (`UI\web\scripts\stamp-build.mjs`) and proves that exact stamp is inside the published exe.
- `.gitignore` now excludes the generated `UI/web/dist`.

## What is still open (honest list)

1. **Live Office paste matrix** (Excel→Excel, Word RTF, Chrome HTML, Paint/Photos) has not been run;
   automation cannot hold an Office window in the foreground. The payload contract is proven at the
   harness level.
2. **Cold first `Alt+V`** on this exact artifact is unmeasured; the last numbers were 160.8 ms cold /
   97.9 ms warm on a different build.
3. **A real IME** (Hindi/Chinese/Japanese) has not been driven; the `isComposing` gate is unit-level.
4. **1,000-item scroll/memory acceptance** on this artifact is unmeasured (search and `GetRecent` were
   measured earlier at 9.3 ms / 4 ms).
5. **Paste needs the target's editor to hold internal focus.** If a window is foreground but its text
   area is not focused, nothing lands; the guard checks the foreground window, not the focused child.
6. **No installer, uninstall entry, code signing or auto-update.** Deleting the exe leaves history and
   the WebView2 profile in `%APPDATA%\Clip`; replacing the exe while it runs is a manual step.
7. **History is plaintext** in the user profile (per-user ACL only). There is no encryption, no
   sensitive-clip flag and no per-app exclusion beyond the clipboard opt-out formats.
8. **Whole clipboard snapshots for text/rich copies still run on the UI thread** (the measured Excel
   pass is 237 ms after dropping OLE plumbing; a very large copy can still hitch). Image decode, hash
   and thumbnail are on a worker.
9. **Unnamed registered clipboard formats** are still skipped without a notice; named standard formats
   and the budget are reported.
10. **Memory** is WebView2-heavy (~500 MB working set idle on the previous artifact; not re-measured on
    this one).
11. **Product choices, not defects:** Ctrl+E quick-saves with the host's default format (no format
    menu); a single Delete is immediate with Ctrl+Z undo (a multi-row range asks); Settings keeps a
    fixed height, so short panes have dead space.
12. **Large Excel sheets:** 10k cells cost ~0.5 s and ~2 MB of HTML; an edit on a sheet that large can
    hit the 2 MB editor save cap. Nine files still exceed the 400-line budget.

## What was not proven

The Settings→Storage→Clear path was driven at the store level and by a live capture, but the automated
click into Settings is blocked by Windows foreground rules when a terminal owns the foreground; the
live pass opened the shell, list, search, paste, editor Esc and Settings Esc, and the screenshots are
in the session record. The exe itself is verified by build, hash, stamp and the 61-test page suite.

## Reproduce

```
dotnet build -c Release
dotnet test tests\Clip.Tests\Clip.Tests.csproj
cd UI\web
npm.cmd run typecheck
npm.cmd run e2e
cd ..\..
dotnet publish Clip.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o dist
```
`build-release.cmd` is the owner build; it stamps the page, publishes, proves the stamp is inside the
exe, and starts exactly one copy. The artifact is unsigned; this PC runs it because Smart App Control
is off.
