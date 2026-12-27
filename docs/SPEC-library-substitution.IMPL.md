# Implementation log — SPEC-library-substitution.md

Running record of slices completed. Written so state survives a chat compaction: if you are a
later agent, read this to learn what is already done and what the measured deltas are.

**Picking this up on/after 2026-11-30?** Buckets 1, 2 and 3 are closed. Bucket 3's measured
results are under **"Bucket 3 — CLOSED"** below the orchestration plan, which is kept as the
record of how the wave was run. Bucket 4 stays deferred.

**Do not commit anything without the owner's approval.** The tree also carries pre-existing
uncommitted work that is not part of this spec.

## Gates

| Gate | Command | Baseline at start | Now |
|---|---|---|---|
| Build | `dotnet build -c Release` | 0 warn / 0 err | **0 / 0** |
| xUnit | `dotnet test tests\Clip.Tests\Clip.Tests.csproj -c Release` | 77 passed | **357 passed** |
| Typecheck | `cd UI\web; npm.cmd run typecheck` | clean | **clean (exit 0, 2026-11-29)** |
| e2e | `cd UI\web; npm.cmd run e2e` | 65 passed | **67 passed (2026-11-30, after Bucket 3)** |

---

## Slice 0 — compiler-as-seam — DONE

`UI/web/tsconfig.json`: enabled `noUnusedLocals` and `noUnusedParameters`.

Fallout was exactly **one** error: `inSearch` in `useClipboardKeys.ts:53`, a dead local superseded
by the `typing` flag two lines below. Removed. `searchRef` and `search` are both still live
(used at `:153`, `:205`, `:233`) and were left alone.

## Slice 1 — link the untested C# files — DONE (with a correction to the spec)

The spec said to link `ClipTags`, `Config`, `CaptureService`, `OcrService`. **Only two are
linkable.** The test project targets plain `net10.0`, and:
- `CaptureService` uses `System.Windows.Media` / `Imaging` (WPF) — cannot link.
- `OcrService` uses `Windows.Media.Ocr` / `Windows.Storage.Streams` (WinRT) — cannot link.

`ClipTags.cs` and `Config.cs` were added to `Clip.Tests.csproj` with a comment explaining the
exclusion. Those two files are pure BCL.

Characterisation tests written BEFORE any change (the point of the slice):
- `tests/Clip.Tests/ClipTagsTests.cs` — 76 cases: §3.1 shape order, language signatures,
  image-wins rule, preview guard, formats, shared-empty-array.
- `tests/Clip.Tests/ConfigTests.cs` — 60 cases: defaults, clamping (incl. `MaxItems 0`), the
  corrupt-vs-unreadable distinction, atomic save, literal `+`, `WasNew` not persisted.

`ConfigTests` uses `[CollectionDefinition("Config", DisableParallelization = true)]` because it
mutates the process-global `APPDATA`, which `Config.DataDir` reads on every access.

### Defect found by writing these tests (NOT introduced by them)

`ClipTags.cs:82` names `"from bank import statement"` as prose that must not be tagged:
> "…are ordinary prose, so a keyword or a vocabulary word is never proof on its own"

But the Python `from X import Y` rule **does** match it, returning `python`. That contradicts the
class's stated contract ("a missing tag is acceptable, a wrong one is not") and the doc comment
overstates the guarantee. `ProseFromImportSentence_IsWronglyTaggedPython_KNOWN_DEFECT` pins
today's behaviour so later slices cannot change it silently. **Fix is deliberately out of scope** —
tightening the rule must not lose real `from os.path import join` snippets (pinned separately).

## Slice 2 — B2-5 filenames — DONE

`Core/ClipExport.cs`: `"<>:\"/\\|?*".ToCharArray()` → `Path.GetInvalidFileNameChars()`.
Everything else in `Clean` untouched: one space per bad character, control chars, surrogate-safe
truncation, `TrimEnd` of dots/spaces, reserved device names with any extension.
New `tests/Clip.Tests/ClipExportTests.cs` (26 methods / 58 cases). 77 → 153 tests with slice 1.

## Slice 3 — B2-7 JsonSerializerContext — DONE

`Core/Config.cs`: added `ConfigJsonContext : JsonSerializerContext` with
`[JsonSourceGenerationOptions(PropertyNamingPolicy = CamelCase, WriteIndented = true)]` and
`[JsonSerializable]` for `Config` and `Config.NotificationSettings`. `Load`/`Save` now go through
`Context.Config`.

**Key technical constraint (worth keeping):** the context must be constructed with the *finished*
`JsonSerializerOptions` instance. A context **freezes** its options, so mutating them afterwards
throws `InvalidOperationException` at type init. Also `JsonSourceGenerationOptionsAttribute` has
no `Encoder` member, which is why the runtime-options path is required to keep `+` literal.

On-disk JSON verified byte-identical to the previous build. Bridge replies (anonymous types) were
deliberately left alone — they live in `Host/*` and are their own slice.

## Slice 4 — B2-6 Intl formatting — DONE

`UI/web/src/format.ts`: hoisted three module-level `Intl.DateTimeFormat` instances
(`weekdayFormat`, `dayMonthFormat`, `dayMonthYearFormat`), replacing `toLocaleDateString('en-GB', …)`.

**Measured (Node 26, 1,000 rows, this machine):**

| Approach | Per 1,000-row render |
|---|---|
| before: `toLocaleDateString` per row | **163.2 ms** |
| trap: `new Intl.DateTimeFormat` per row | 80.6 ms |
| after: hoisted formatters | **1.8 ms** |

**Spec correction:** the spec said to convert `clock()` to `Intl` with `hourCycle`. Measurement
disproved it — `clock()` is only `padStart` arithmetic and already costs nothing; converting it
would *add* work. Left untouched. Also corrected: `dateBucket` makes **no** locale call at all
(pure day arithmetic returning fixed labels), so it was never in scope.

Verified by snapshotting 17 cases × 5 outputs before/after and diffing: **zero differences**.
Harness was scratch and has been deleted.

## Slice 5 — B2-2 [GeneratedRegex] — DONE

`Core/ClipTags.cs`: 16/16 regexes converted, `public static class` → `public static partial class`.
Zero `new Regex(` remain. `RegexOptions.NonBacktracking` preserved on the language alternation.

`AnyLanguageRe` could not be generated from `LanguageRules` (needs a constant pattern), so it is
one hand-written `[GeneratedRegex]` whose pattern is the literal concatenation of the nine rules,
plus a runtime safeguard (`VerifyLanguageGate`) that throws `InvalidOperationException` **naming
the language** if any sample stops matching. That converts the old comment's "the type initializer
throws" into a named, actionable failure.

Measured first-call cost (fresh process, 5 runs): first prose row **~99 ms → ~72.6 ms (~27 ms
saved)**. Image/prose-free path unchanged at ~1 ms. The gate check is a lazy flag on first use,
not a static constructor — a static ctor charged the image path ~60 ms it never needed.

Equivalence proven by a side-by-side harness over 1,981 inputs: `DIFFS=0`.

---

## Slice 6 — B2-1 part 1: dead P/Invoke duplicates — DONE

`Host/ClipHost.Actions.cs`: removed **5** proven-dead duplicate declarations (`GetForegroundWindow`,
`AttachThreadInput`, `SetForegroundWindow`, `BringWindowToTop`, `GetCurrentThreadId`). Declarations in
that file went 12 → 7.

**`GetWindowThreadProcessId` was NOT removed**: my brief claimed it was dead, but line 204
(`BlockedByElevation`) really calls it to read the target PID for the elevation guard. `ForegroundApp`
owns the *focus* logic; `ClipHost` still needs PID lookup for UIPI. Moving it into a shared home is a
later cross-class extraction, not a duplicate deletion. **The brief was wrong; the agent was right to stop.**

## Slice 7 — B2-4 colours and entities — DONE (both BCL swaps REJECTED on evidence)

`Core/HtmlToMarkdown.Inline.cs` — **production code deliberately unchanged.** New
`tests/Clip.Tests/HtmlToMarkdownTests.cs` (+115 cases, 211 → 326), all driven through the single public
entry point `HtmlToMarkdown.Convert(html)`.

Both substitutions were implemented behind the existing contract and run against the pinned suite. Both
went red, so both were reverted. **The slice's delivered value is the test net.**

### (a) `ColorTranslator.FromHtml` — rejected on 22 behaviour differences

**The spec's byte argument was wrong.** `System.Drawing.Common.dll` (923,432 B) is *already* in the
shipped output via `UseWindowsForms` + H.NotifyIcon, and `ColorTranslator` actually lives in
`System.Drawing.Primitives` (132,904 B), also already present. Adopting it would have cost **zero bytes**.
So it must be rejected on behaviour, which is sufficient and harder to argue with:

| Pinned today | `ColorTranslator.FromHtml` |
|---|---|
| `grey` → `#808080` | **throws** (only `Gray`) |
| `rgb()` / `rgba()`, any spelling, % channels, clamping | **throws** — no CSS functional syntax at all |
| `#3B82C4FF` → `#3b82c4` (alpha is the LAST pair) | → `#82c4ff` — treats trailing `FF` as rgba |
| `#gggggg`, `#0x1234` → no colour | silently parse as numbers |
| `<font color="RED">` → no colour (attr not lower-cased) | parses |

`FromHtml` is an HTML-attribute colour parser, not a CSS `style`-attribute parser. Wrong tool.

### (b) `WebUtility.HtmlDecode` — rejected on 10 behaviour differences

Decisive conflicts: names must decode **case-insensitively** (`&AMP;`, `&NBSP;`) but HTML5 is
case-sensitive; `&#0;` must stay raw but decodes to `\0`; the **12-char length guard** must stay (without
it `&#00000008377;` decodes); and the frozen rule "an unknown entity stays raw text" is violated
(`&eacute;` → `é`). The non-semicolon concern turned out to be moot — both implementations leave `AT&T` alone.

**Kept custom: `TryParseColor`/`Channel`/`DecodeEntities`/`Entity`.** (The `&nbsp;`-only-paragraph
defect this slice pinned was subsequently fixed — see "Defect fixes" below.)

---

## Defect fixes — both CLOSED

### Defect 1 (python false positive) — FIXED

`"from bank import statement"` is no longer tagged `python`. Test is now
`ProseFromImportSentence_IsNotTaggedPython`, asserting empty.

**The landed fix is better than the one I briefed.** I proposed "require a dot in the module path",
which would have regressed `from my_module import fn`, `from bank import *`, `from bank import x as y`
and `from bank import a, b`. The rule now rejects only the genuinely ambiguous shape — one bare module
name plus one bare symbol — and keeps dotted / underscored / parenthesised / multi-symbol / aliased /
star imports as proof. Comment in the source records the accepted cost: a one-line
`from bank import reconcile` now goes untagged, which is the §3.1 "missing is allowed, wrong is not"
direction. Covered by `FromImportWithCodeShape_IsTaggedPython` (7 positives) and
`ProseThatLooksLikeCode_IsNotTaggedByThePythonRule` (3 negatives).

Note: this fix was already present in the working tree when the fix was dispatched, so the dispatched
agent correctly made **no edits** and reported the stale premise instead. The earlier KNOWN_DEFECT test
had been replaced.

**Known remaining hole in the same family (NOT fixed, needs a decision):**
`"from bank import statement, please"` is still tagged `python`, because the comma-separated-symbol
branch treats a two-symbol list as proof. Same class of defect, one branch over.

### Defect 2 (`&nbsp;`-only paragraph vanished) — FIXED

`Convert("<p>&nbsp;</p>")` now returns `"\u00A0\n"` instead of `""`.

Root cause, measured rather than assumed: an asymmetry in whitespace handling.
`TrimStart()` strips NBSP (it is `char.IsWhiteSpace`), but the explicit `TrimEnd('\r',' ','\t')`
does not. So in `Squeeze` a NBSP-only line survived `TrimEnd` and was then classified blank by
`t.Length == 0` and dropped. `Convert`'s bare `.TrimEnd()` would have stripped it a second time.

The fix is three lines in `Core/HtmlToMarkdown.cs`:
- `Squeeze`: blank-line test becomes `t.Length == 0 && line.IndexOf('\u00A0') < 0`
- `Convert`: `.TrimEnd()` → `.TrimEnd('\r', ' ', '\t')`

Genuine blank-line collapsing, the `pending`/`wrote` double-newline logic, fenced-code handling, and
space-only-paragraph vanishing are all unchanged and pinned. Verified: `<p>a</p><p></p><p>b</p>` still
gives `"a\n\nb\n"`, `<p> </p>` still vanishes, `<p>x</p><p>&nbsp;</p><p>y</p>` gives
`"x\n\n\u00A0\n\ny\n"`. New theory `Nbsp_AtTheEdgeOfTheDocumentAndBetweenParagraphs` (9 rows).

Behaviour worth knowing: `"<p>&nbsp;x&nbsp;</p>"` now keeps its trailing NBSP before the newline. That
is the correct reading of "NBSP is content", but a consumer that trims trailing whitespace on read will
see `" x"`.

---

## Slice 8 — B2-3 OCR queue — DONE (queue policy verified; OCR itself needs a live run)

`Core/OcrService.cs`: `BlockingCollection<Action>` + manual `Thread` + `static SemaphoreSlim Gate` all
deleted. Now `OcrQueue<Job>` (bounded channel, `DropOldest`, `SingleReader`, capacity **4**), one
consumer via `Task.Run`, `TryRead` → `async Task<OcrResult> TryReadAsync`, and
`public static OcrService Shared` so `BeginReOcr` reuses the capture worker instead of constructing a
second service (that second instance was the only reason the static gate existed).

**The fix is verifiable because the policy was extracted** into `Core/OcrQueue.cs` — pure BCL, no
WinRT, no thread — which the test project CAN link. `tests/Clip.Tests/OcrQueueTests.cs` adds 12 tests.
The drop-oldest test genuinely discriminates: 6 items into a capacity-4 queue asserts survivors
`{3,4,5,6}`; under `DropWrite` it would be `{1,2,3,4}` and fail.

Behaviour change to be aware of: a burst drops the OLDEST queued OCR jobs. **Images are still stored
and pasteable** — `CaptureService` commits the row at line 175 before OCR is ever queued at line 181,
so only the searchable *text* is skipped, and `App.tsx` still exposes a manual re-read for image clips.

**NOT verified:** OCR accuracy and that the engine still runs. `Windows.Media.Ocr` is unreachable from
the `net10.0` test project. A live check is required: copy a screenshot with text and confirm it
becomes searchable; run "re-read" from the editor; confirm a no-text image reports "No text found"
rather than garbage; and burst 8+ screenshots while watching RSS against the 250 MB ceiling.

## Slice 9 — B2-1 P/Invoke consolidation — DONE

Two sub-slices (eight files would have exceeded the ≤5-file rule).

**B2-1a** created `Interop/NativeMethods.cs` with five declarations (`GetForegroundWindow`,
`GetWindowThreadProcessId`, `GetWindowText`, `GetWindowLong`, `SetWindowLong`) and repointed
`ForegroundApp.cs`, `WindowChrome.cs`, `NotificationWindow.xaml.cs`, `ShellWindow.xaml.cs`.
**B2-1b** added `GetClipboardSequenceNumber` and `RegisterClipboardFormat`, and repointed
`CaptureService.cs`, `ClipboardFormats.cs`, `PasteInjector.cs`, `ClipHost.Actions.cs`.

**Result: zero duplicate `static extern` declarations remain anywhere.** All seven names live in one
file. Earlier the repo had 7 names declared 2–3 times each (~50 extern declarations).

Traps that were real, not hypothetical:
- The two `RegisterClipboardFormat` copies **differed**: `ClipboardFormats` had `SetLastError = true`,
  `CaptureService` did not. The superset was kept after verifying nothing calls `Marshal.GetLastWin32Error`.
- `CharSet = CharSet.Unicode` on it is load-bearing — dropping it switches to ANSI marshalling and
  breaks non-ASCII format names.
- `GetWindowText`'s `CharSet.Unicode` likewise.
- `ClipHost.Actions.cs`'s five other declarations (`IsWindow`, `OpenProcess`, `CloseHandle`,
  `OpenProcessToken`, `GetTokenInformation`) were left in place — they are a coherent elevation block,
  not duplicates, and moving them would have been scope creep.

Deliberately not done: the spec's `Window.Topmost` swap (a behaviour change, not a declaration move).

---

## Bucket 1 + Bucket 2 — CLOSED (2026-11-29)

Buckets 1 and 2 are done and committed (`cf879d3`, `6e31ac1`). Where each deletion lives:

- **B2-1** — one declarations home at `Interop/NativeMethods.cs`; **zero duplicate `static extern`
  remain**. `Interop/ScreenDpi.cs` deleted, monitor placement moved to `Interop/MonitorPlacement.cs`.
- **B2-2** — `Core/ClipTags.cs` is `partial` with 16 `[GeneratedRegex]`; no `new Regex(` remains.
- **B2-3** — `Core/OcrQueue.cs`, bounded `Channel` with `BoundedChannelFullMode.DropOldest`, capacity 4;
  `OcrQueueTests.cs` (+12). OCR accuracy still needs a live run (Slice 8 note above).
- **B2-5** — `Core/ClipExport.cs` uses `Path.GetInvalidFileNameChars()`.
- **B2-6** — `UI/web/src/format.ts` hoists three `Intl.DateTimeFormat` instances.
- **B2-7** — `Core/Config.cs` has `ConfigJsonContext : JsonSerializerContext`.
- **B2-8** — `PointFromScreen` in `UI/NotificationWindow.xaml.cs`; `Motion.On`
  (`SystemParameters.ClientAreaAnimation`) is now consulted at `NotificationWindow.xaml.cs:287,312`.
- **B2-4** — **deliberately NOT substituted.** `ColorTranslator.FromHtml` and `WebUtility.HtmlDecode`
  both failed the pinned suite (22 and 10 behaviour differences) and were reverted. The value delivered
  is `tests/Clip.Tests/HtmlToMarkdownTests.cs`. **Do not re-attempt either swap.**

### Baseline re-verified 2026-11-29 (this machine)

| Gate | Result |
|---|---|
| `dotnet build -c Release` | **0 warnings, 0 errors** |
| `dotnet test tests\Clip.Tests\Clip.Tests.csproj -c Release` | **357 passed, 0 failed** |
| `npm.cmd run typecheck` | **exit 0** |
| `npm.cmd run build` | succeeded — `UI/web/dist/index.html` = **3,187,805 bytes** |
| `npm.cmd run e2e` | **not run to completion this session** — last clean run was 65; the specs now hold **66** `test(` calls in 9 files |

**Cold open is not measured here.** Last recorded 262.7 / 282.4 / 309.9 ms vs the <150 ms budget
(`docs/ACCEPTANCE-v2.md`). No headless agent can measure it; record the built-page byte delta per wave
and hand the live ×3 measurement to the owner or a fresh visual agent.

### Working tree at handoff — 10 dirty paths (the owner's B2-8 work)

```
 M App.V2.cs                       ?? Interop/MonitorPlacement.cs
 M Core/Config.cs                  M UI/NotificationWindow.xaml.cs
 M Host/ClipHost.Settings.cs       M UI/ShellWindow.Events.cs
 D Interop/ScreenDpi.cs            M UI/ShellWindow.xaml.cs
 M UI/web/src/SettingsDialog.tsx   M UI/web/src/settings.ts
```

**Do not stash, revert, clean or reformat it.** `SettingsDialog.tsx` is dirty **and is a B3-4 target** —
build on what is there.

---

## Bucket 3 — CLOSED (2026-11-30)

Ran the orchestration plan below. Nothing was committed.

| Wave | Result |
|---|---|
| W0 baseline | Release 0/0, xUnit 357, typecheck exit 0, e2e 65, `dist/index.html` **3,188,115** bytes |
| W0 after one `npm install` of the eight packages | typecheck, build, e2e 65. Page still **3,188,115** (nothing imported yet) |
| W1 icons, row menu, tab strip | typecheck, build, e2e 65, Release 0/0. Page **3,252,602** (+64,487) |
| W2 radios, progress, table selection, ink tokens | typecheck, build, e2e **67**, Release 0/0. Page **3,260,654** |
| W3a dialog helper + four dialogs | e2e 67. Page **3,260,319** |
| W3b remaining Escape / close-focus sites | e2e 67. Page **3,260,126** |
| W4 `clsx` + dialog heading margins | typecheck, build, e2e 67, Release 0/0. Page **3,260,357** |

Final page versus the W0 baseline: **+72,242 bytes**. Cold open was not measured; no headless run can time the real popup.

New Playwright assertions: arrow keys change time format, theme and zoom; a shifted table-cell range paints `td.selectedCell::after` with a non-transparent background.

Deliberately not done:
- No new Playwright test for Space-to-reorder on a custom tab. The existing "Left/Right from the tab strip change one tab, not two" test still passes. Keyboard pickup is Space only.
- Zoom is a slider (75–100 in 5% steps since 28 Dec; 1% steps in that wave), not a third radio group. Time format has two options and theme has three. The old "nine radios" count is not what the file contains.
- `lucide-react` 1.84.0 has no `Bold`, `TriangleAlert` or `Trash2`. The adapter uses `LetterB`, `TriangleExclamationPoint` and `Trash`. `IconAddRow`, `IconTaskList` and `IconOrderedList` stay hand-drawn.
- This Radix radio build moves focus on an arrow before it checks the item. `SettingsDialog` applies the next value on `onKeyDownCapture`.
- Settings close-focus still focuses the Settings button only. It does not fall back to `.row[tabindex="0"]`.
- Visual sign-off of the icon set was not done here. A builder does not mark a visual row.
- Bucket 4 (`@tanstack/react-query`, `HtmlAgilityPack`, Tiptap `colwidth` / `resizable`, FTS5, Tailwind) was not started.

## Bucket 3 — orchestration plan (executed 2026-11-30)

### Why "start 7 agents at once" is not possible

Four resources are single-writer and every B3 ticket wants at least one:

| Shared resource | Wanted by | Rule |
|---|---|---|
| `UI/web/package.json` + `package-lock.json` | B3-1/2/3/4/5 | **orchestrator only**, one install in W0 |
| `UI/web/src/styles.css` | B3-4 (maybe), B3-6, B3-7, B3-5 | **one owner per wave** |
| `UI/web/dist/` | `npm run build`, `npm run e2e` | **orchestrator only**, never concurrent |
| `bin/` `obj/` `node_modules/` | `dotnet build`, `npm` | **orchestrator only**, never concurrent |

`playwright.config.ts` is `workers: 1`, `fullyParallel: false` — the suite is serial by design. The old
warning stands: **concurrent agents that build corrupt each other's output.**

Ceiling: **3 concurrent agents in W1**, 2 in W2, 1 from W3 on. Agents **edit only**; the orchestrator
runs every gate.

### Conflict map

| File | Tickets that want it | Owner |
|---|---|---|
| `src/icons.tsx` | B3-1 | A — W1 |
| `src/RowMenu.tsx` | B3-2 | B — W1 |
| `src/TabStrip.tsx` | B3-3 | C — W1 |
| `src/SettingsDialog.tsx` | B3-4 | D — W2 |
| `src/styles.css` | B3-4 (maybe), B3-6, B3-7, B3-5 | E — W2 |
| `src/EditorToolbar.tsx` | B3-7 | E — W2 |
| `src/DeleteConfirm.tsx`, `ClipInfo.tsx`, `MoveToTab.tsx`, `TagPicker.tsx`, `TabStrip.tsx` | B3-4 hook | W3 — **split, ≤5 files/slice** |
| almost every `src/*.tsx` | B3-5 `clsx` | W4 — alone |

### W0 — orchestrator, serial, once

1. Re-run the baseline gates above. Stop if any is red.
2. Install every B3 package in **one** command so the lockfile is written once:

```
cd UI\web
npm.cmd install lucide-react @radix-ui/react-context-menu @radix-ui/react-radio-group @radix-ui/react-progress @radix-ui/react-dropdown-menu @dnd-kit/core @dnd-kit/sortable clsx
```

`@radix-ui/react-{roving-focus,primitive,popper,slot,...}` are already in `node_modules`, so the Radix
additions reuse them. A package adds **no bundle bytes until it is imported**, so deferring a wave
costs nothing.
3. Typecheck → build → e2e; record `dist/index.html` bytes (should be ≈unchanged; nothing is imported yet).

### W1 — three parallel agents, three disjoint files

| Agent | Ticket | File it may edit | "Done" means |
|---|---|---|---|
| **A** | B3-1 icons | `src/icons.tsx` | ~38 generic icons become `lucide-react` imports; **keep** `IconAddRow`, `IconTaskList`, `IconOrderedList` hand-drawn; **every export name unchanged**; keep `size`/1.5-stroke mapping via `absoluteStrokeWidth`; every `aria-label` untouched |
| **B** | B3-2 menu | `src/RowMenu.tsx` | Radix Context Menu provides dismissal / roving focus / Home / End / Escape / collision; delete the manual outside-click listener, `querySelector` focus dance, `offsetParent` walk and the `innerWidth-256` / `innerHeight-360` clamps; menu stays **flat** (Move-to-tab stays an inline `menuitemradio` section, never a `Sub`); every existing `className` preserved |
| **C** | B3-3 tabs | `src/TabStrip.tsx` | `@dnd-kit` sortable for custom tabs + `KeyboardSensor` / `sortableKeyboardCoordinates` + `activationConstraint:{distance:8}`; the tab context popover becomes a Radix dropdown; **do not touch the single-tab-stop roving workaround** (`focusId` / `tabIndex`) — it has its own regression history |

**Hard rails — put verbatim in every W1 prompt:**
- Edit **only** the file listed above. Do not create new files.
- **Do not run** `npm install`, `npm run build`, `npm run e2e`, `dotnet build`, `dotnet test`, or any
  git command. The orchestrator gates centrally.
- Do not touch `package.json`, `package-lock.json`, `styles.css`, or any other component.
- No new hardcoded colours; no TODO/FIXME/stub; no `any` to silence the compiler.
- Report: files changed, line count before/after, the behaviours you moved to the library, what you
  deliberately left alone, and anything you could not complete.

**Gate after W1:** typecheck → build → e2e → `dotnet build`; record bytes.

### W2 — two parallel agents, disjoint including CSS

| Agent | Ticket | Files | Notes |
|---|---|---|---|
| **D** | B3-4 radios + progress | `src/SettingsDialog.tsx` | `@radix-ui/react-radio-group` for the three 3-option groups (time format, theme, zoom) — this is the arrow-key fix for the nine radios. Keep the visual state by passing `data-on={value === option}` yourself; **do not rely on new CSS**. `@radix-ui/react-progress` for the storage bar, `aria-valuemin/max/now`. **Do not edit `styles.css`** — report any rule you need |
| **E** | B3-6 + B3-7 | `src/styles.css` + `src/EditorToolbar.tsx` | (a) `prosemirror-tables` was never imported: add token-based rules for `.selectedCell:after`, `.ProseMirror-gapcursor`, `.column-resize-handle`, `.ProseMirror-selectednode` — **do not import the library stylesheet** (it hardcodes colours). (b) `EditorToolbar.tsx:277` holds five literals `#C2410C #2F8A5B #3B82C4 #C23B3B #8A92A1`; add named ink tokens **in both the light and dark blocks** and reference them. `#C2410C` duplicates `--accent-text`; `#8A92A1` equals dark `--fg48`. |

D and E are disjoint. The only shared risk is a CSS rule D wants, which E owns — D reports it and E or
the orchestrator applies it before the gate.

**Gate after W2**, plus two new Playwright assertions: (i) arrow keys change time format / theme / zoom;
(ii) a table cell range is visibly highlighted.

### W3 — shared dialog hook, ONE agent, split into two slices

The `Escape` stop-propagation block exists in `SettingsDialog`, `DeleteConfirm`, `ClipInfo`, `MoveToTab`,
`TagPicker`, `TabStrip`, `EditorOverlay` and `App`. The `.row[tabindex="0"]` close-focus fallback is
copy-pasted in `DeleteConfirm`, `ClipInfo`, `MoveToTab`, `TagPicker`. That exceeds the 5-file budget:

- **W3a:** new `src/useDialogBehaviour.ts` + four dialogs (5 files).
- **W3b:** the remaining call sites.

Make the `.row[tabindex="0"]` coupling explicit (pass the fallback selector or row ref in); **do not
silently change the focus target**. Keep `stopPropagation` — the window key matrix re-subscribes on close.

### W4 — B3-5 `clsx`, ONE agent, last

Touches ~13 files including everything above. `clsx` for class joins; move the worst inline-style objects
to named classes. **Tailwind stays rejected** (124 certified contrast pairs). Do not churn token names.
Run last so it rebases onto W1–W3.

### Out of scope still binds

`@tanstack/react-query`, `HtmlAgilityPack`, Tiptap `colwidth` / `resizable`, FTS5, Tailwind, and **any**
change to the clipboard engine, paste injection, focus forcing, the keyboard matrix or CF_HTML offsets.

## Standing constraints for any agent picking this up

- **Parallel edits are allowed; parallel builds are not.** `dist/`, `obj/`, `bin/`, `node_modules/` and
  `package-lock.json` are single-writer. Sub-agents may run concurrently **only** when their file sets
  are disjoint (see the B3 conflict map) and **only** as editors — the orchestrator runs every gate.
  Worktrees are not a workaround: they miss the uncommitted B2-8 work, and `dist/` is shared anyway.
- Never leave a red gate. Never commit without approval. Never `git stash`/`checkout --`/`clean`.
- Report per wave/slice: files changed, verbatim gate output, `dist/index.html` byte delta, measured
  behaviour delta, and what was deliberately not changed.
