# Clip — reduce hand-rolled code: Buckets 2, 3 and 4 (agent spec)

**Status (2026-11-29):** Buckets 1 and 2 are **done**. Bucket 3 has **not started**. The authoritative
state, the measured baseline and the B3 orchestration plan (file ownership per wave, hard rails for
sub-agents) live in `docs/SPEC-library-substitution.IMPL.md`. **Read that file first**; its numbers
supersede the original baseline below.

**Original baseline (kept for history):** after the dead-code deletion pass — Release build
0 warnings / 0 errors, xUnit 77/77, Playwright 65/65 across 9 spec files, typecheck clean.

**Scope note:** Bucket 1 (delete dead code) is **already done** and is not part of this spec:
`Core\HtmlToRtf.cs`, `Core\RtfText.cs`, `Core\TextCase.cs`, `Core\ImageCache.cs` and
`UI\ShellWindow.ClearHistory.cs` are deleted; `SearchFull`, `IsAsciiLetter`, `DecodeFileDrop`,
`DragQueryFileW`, `InsertFormats` (the public wrapper), `ShellWindow.NotifyCleared`,
`Motion.Spline`, `Motion.Pulse` and the unused mock exports are removed. Do not re-add any of them.

**How to read the sizing:** Size is S/M/L and complexity/risk is Low/Medium/High. These are effort
classes, not calendar promises. Work in slices of ≤5 production files; every slice must end on a green
gate. A slice that needs a test seam it does not have **adds the test first** (see §Testing Decisions).

---

## Start here (read this before touching anything)

This spec was written from a six-way audit of the whole tree. The conversation that produced it is not
available to you, so the appendices carry the evidence. **Read Appendix B before proposing any package**
— 29 candidates were evaluated and rejected, each for a recorded reason.

**1. The working tree is dirty, and most of that is not yours.** At handoff there were 67 changed paths
on top of commit `4dce899`. Only a minority came from the dead-code pass this spec describes as done:

| Category | What it is | Your action |
|---|---|---|
| 5 deletions | `HtmlToRtf.cs`, `RtfText.cs`, `TextCase.cs`, `ImageCache.cs`, `ShellWindow.ClearHistory.cs` | **Done. Do not re-add.** Already proven by a green build + 77 xUnit + 65 e2e. |
| ~48 tracked modifications | Mostly **pre-existing uncommitted work** from before this spec (Excel fidelity, store update rules, settings, styles) | **Not yours to review or revert.** Do not "clean up" or reformat files you are not changing. |
| 14 untracked | Includes `docs/SPEC-library-substitution.md` (this file), `docs/SPEC-release-hardening.md`, `Core/TextGrid.cs`, the Excel fixtures and 2 e2e specs | Live code and docs. Leave them. |

**Do not `git stash`, `git checkout --`, or `git clean` anything.** The owner has not committed since
`4dce899` and that pile includes work in progress.

**2. Verify the baseline before you change anything.** If these do not hold, stop and report:

```
dotnet build -c Release            # expect 0 warnings, 0 errors
dotnet test tests\Clip.Tests       # expect 77 passed
cd UI\web; npm.cmd run typecheck   # expect clean
cd UI\web; npm.cmd run build       # then npm.cmd run e2e  -> expect 65 passed
```

**3. Start with slice 0 and slice 1 from the order table.** They are small, and every later C# slice
depends on slice 1 having linked the four untested files. Do not skip to a visible Bucket 3 change
because it is more satisfying; the accessibility fixes have no test net until slice 1 exists.

**4. One slice, one gate, one report.** Run all four gates above. Never leave a red gate behind. If a
slice needs to be abandoned, say so with the gate output rather than leaving partial edits.

**5. Sub-agent instructions (if this is implemented by delegation).** Give each sub-agent exactly one
slice and its own disjoint file set — `AGENTS.md` rule: one slice ≤5 production files, two strikes and
the slice is reset and split. A sub-agent that reports "done" without gate output has not finished;
ask for the commands and their results.

---

## Problem Statement

Clip's own repository contains roughly 4,000 lines of code that re-implement things the platform, the
BCL, or a library Clip already ships. That is not a style complaint — it has three user-visible
consequences:

1. **It is a performance tax on the exact path the product is judged by.** Cold open measures
   262.7 / 282.4 / 309.9 ms against a <150 ms budget. Sixteen `RegexOptions.Compiled` patterns in tag
   classification emit dynamic IL on first use, and that classification runs over every visible row.
   The list also formats dates with `toLocaleDateString` per row per render across a 1,000-row
   virtualised list.
2. **It is an accessibility gap in a keyboard-first product.** The Settings dialog has nine radio
   buttons with `role="radio"` but **no arrow-key navigation and no roving tabindex**. Tab reordering
   is raw HTML5 drag-and-drop, so **there is no keyboard path to reorder a tab at all**. Table cell
   selection and the gap cursor work but are invisible, because `prosemirror-tables`' stylesheet was
   never imported.
3. **It is a maintenance trap.** The hotkey grammar exists as four separate parsers in two languages,
   and the two that must agree are not covered by any test. The OCR queue is unbounded, so a burst of
   screenshots pins that many full PNGs in memory. Clipboard colour and entity parsing exist in two
   copies each, one of which was deleted only in the last pass.

The user of this spec is the owner, who has to trust that a paste is faithful and that a 400-line file
budget means something.

## Solution

Replace hand-rolled code with off-the-shelf code where the replacement is **strictly better or
strictly safer**, and leave it alone everywhere the custom code is the product:

- **Bucket 2 — platform/BCL.** Swap hand-written parsers and formatters for `WebUtility`,
  `ColorTranslator`, `Path.GetInvalidFileNameChars`, `[GeneratedRegex]`, `Intl.*`,
  `System.Threading.Channels`, `JsonSerializerContext`, and WPF's own `PointFromScreen` / `Topmost`.
  No new packages, no exe growth. Includes consolidating 11 P/Invoke functions that are declared two
  or three times each into one declarations home.
- **Bucket 3 — libraries.** Adopt `lucide-react`, `@radix-ui/react-context-menu`,
  `@radix-ui/react-radio-group`, `@radix-ui/react-progress`, `@dnd-kit/sortable` and a shared Radix
  dialog hook. One slice at a time, each measured against cold open.
- **Bucket 4 — deferred with written triggers.** `@tanstack/react-query`, `HtmlAgilityPack` for the
  Markdown scanner, Tiptap `colwidth`+`resizable`, and FTS5 are **explicitly not to be built now**.
  Each has a measurable trigger recorded below so the decision is not re-litigated from chat.

The clipboard engine, paste injection, focus forcing, the keyboard matrix and the CF_HTML byte-offset
path are **not touched**. WPF's `DataObject` is measured to degrade an Excel range paste to a single
cell; that is the reason the engine is custom and it stays that way.

## User Stories

1. As a customer, I want the popup to open faster than 150 ms, so that the first Alt+V of the day feels
   instant rather than sluggish.
2. As a customer, I want tag classification to stop paying a first-use regex compilation cost, so that
   the first list render after launch is not the slowest one.
3. As a customer with 1,000 clips, I want timestamps to format without re-running locale machinery for
   every row on every render, so that scrolling stays smooth.
4. As a keyboard-only user, I want to pick the theme, time format and zoom with the arrow keys, so that
   I never have to reach for the mouse.
5. As a keyboard-only user, I want to reorder my custom tabs from the keyboard, so that tab order is not
   a mouse-only feature.
6. As a keyboard-only user, I want the right-click menu to be reachable and walkable with arrows, Home,
   End and Escape, so that every clip action has a keyboard equivalent.
7. As a keyboard-only user, I want Escape inside a menu or dialog to close only that surface and never
   hide the whole popup, so that I can back out one level at a time.
8. As a screen-reader user, I want the settings progress indicator to announce its value, so that I know
   how full the history is without reading the label.
9. As a screen-reader user, I want the icon buttons to keep their accessible names after the icon set
   changes, so that nothing becomes an unlabelled button.
10. As a user editing a spreadsheet clip, I want to see which cells are selected, so that I know what a
    delete or a merge will affect.
11. As a user editing a spreadsheet clip, I want the gap cursor to be visible when the caret is between
    blocks, so that I know where text will land.
12. As a user with a screen full of screenshots being copied, I want Clip's memory to stay bounded, so
    that a burst of image copies does not pin every full image in RAM.
13. As a user copying accented text, I want search to find it the same way from the list and from the
    full-body path, so that CAFÉ never matches in one place and not the other.
14. As a user who typed a hotkey in Settings, I want the saved chord to be accepted by the same grammar
    that validates it and the same parser that registers it, so that a saved hotkey can never be one
    the app refuses to honour.
15. As a user who copies rich text with colours, I want the colours to survive a Markdown export, so
    that a highlighted or accent-coloured clip is not flattened to plain text.
16. As a user who copies HTML entities, I want named and numeric entities decoded correctly, so that
    `&nbsp;`, `&amp;` and `&#8377;` do not leak into an exported file as raw text.
17. As a user exporting a clip, I want the suggested filename to use Windows' real invalid-character
    set, so that a name Clip proposes can always be saved.
18. As a customer, I want the tray icon to render crisply at every DPI and taskbar theme, so that it does
    not look blurry or invisible on a light taskbar.
19. As a developer, I want one home for the Windows declarations, so that a fix to `SetForegroundWindow`
    cannot silently apply to only one of three copies.
20. As a developer, I want the tag rules' "no lookarounds" constraint to be a compile error, so that
    adding a rule cannot throw at type initialisation in production.
21. As a developer, I want `ClipTags`, `Config`, `CaptureService` and `OcrService` covered by tests, so
    that a refactor in those files is not a blind change.
22. As a developer, I want the web page to fail the build on an unused local, so that the next dead
    helper is caught by the compiler rather than by an audit.
23. As a developer, I want each adopted library to be measured against cold open, so that a 50 kB of
    convenience does not cost 40 ms of first paint.
24. As the owner, I want the deferred items to carry a written trigger, so that "we decided not to" is
    not re-argued from scratch next month.
25. As the owner, I want every slice to keep 0 warnings and a green e2e suite, so that tidiness never
    buys a regression.
26. As a support engineer, I want the hotkey error message to name the chord that failed, so that a
    user-reported "hotkey stopped working" is diagnosable.
27. As a user on a 150 % display, I want the toast and the popup to place themselves using the platform's
    own point conversion, so that neither lands off-screen or blurred.
28. As a user who turned off Windows Animations, I want the toast to respect that, so that motion is not
    forced on me.
29. As a user who pastes a table into the editor and copies it back out, I want tab-separated output, so
    that pasting into Excel lands in columns rather than one.
30. As a maintainer, I want the icon set to come from one maintained library, so that adding an icon is an
    import rather than hand-drawing a path.

## Implementation Decisions

### Seams (agreed before implementation)

Three seams. No new test infrastructure beyond what Bucket 2 needs to make an existing seam reachable.

1. **Core seam (existing, extended).** xUnit compiles production files directly via `<Compile Include
   Link=…>` in the test project. **This is the gap to close first:** `ClipTags`, `Config`,
   `CaptureService` and `OcrService` are *not* linked today, so four of the eight Bucket 2 items would
   land untested. Linking them is part of the work, not an assumption. Files that touch WPF or WinRT
   cannot be linked; the policy below says which are testable.
2. **Page seam (existing).** Playwright against the built single-file page with `?mock=…`. All Bucket 3
   UI changes are proven here. The suite is 65 tests across 9 specs; it is the gate.
3. **Declaration seam (new, minimal).** For the P/Invoke consolidation there is no runtime seam worth
   building — the proof is that the build is green and the marshalled struct sizes are unchanged. Add one
   startup assertion that `Marshal.SizeOf<INPUT>()` is the expected 40 bytes on x64, which is the single
   fact the current `InputUnion` comment says is load-bearing and which nothing verifies today.

**Not proposed:** any host-bridge seam, any OCR integration harness, or any change to the clipboard
engine's structure. Those are out of scope.

### B2-1. Consolidate the duplicated Windows declarations — S / Low

Eleven functions are declared two or three times:

| Function | Copies |
|---|---|
| `GetClipboardSequenceNumber` | 3 |
| `GetForegroundWindow`, `GetWindowThreadProcessId` | 3 each |
| `GetWindowText`, `AttachThreadInput`, `SetForegroundWindow`, `BringWindowToTop`, `GetCurrentThreadId` | 2 each |
| `GetWindowLong`, `SetWindowLong` | 2 each |

- Introduce **one internal declarations home** per assembly boundary (Core may not reference Interop,
  so Interop owns the Win32 set and Core's three clipboard calls go through it — see the architecture
  note below). Signatures are copied verbatim; **no semantic change is permitted in this slice.**
- **Do not** adopt `Vanara.PInvoke.*`. Ten to fifteen packages at ~200–400 KB each in a single
  self-contained exe is a real cost, and each is a new supply-chain surface for a 20-line saving.
  `Microsoft.Windows.CsWin32` is the one acceptable option **if** the slice proves it adds no runtime
  assembly; otherwise hand-consolidate and stop there.
- **Architecture constraint:** `AGENTS.md` records that `Core ↔ Interop` currently import each other as
  an accepted deviation. Do not widen it. `CaptureService`'s three clipboard calls should move behind
  the existing Interop surface rather than growing a new cross-reference.
- Use `Window.Topmost` in place of the hand-rolled `SetWindowPos(HWND_TOPMOST…)` re-assert, since the
  shell already sets `Topmost` elsewhere.

### B2-2. `[GeneratedRegex]` for tag classification — M / Medium

Sixteen `Regex` instances with `RegexOptions.Compiled`, including one built at runtime by string-joining
the nine language rules into a `NonBacktracking` alternation.

- Convert the fifteen static patterns to `[GeneratedRegex]` with identical pattern text and options.
  `RegexOptions.NonBacktracking` must be preserved on the alternation.
- **The runtime-built alternation cannot be generated.** Replace it with one hand-written
  `[GeneratedRegex]` alternation and add a test asserting it matches the concatenation of the ordered
  language rules. This converts the existing comment's "a new rule must stay free of lookarounds or the
  type initializer throws" into a build-time failure, which is strictly better.
- **Rule set is frozen.** The nine language signatures, the six shape rules, `WholeTextTags`
  (link, email, path, color, number, json) and the "an image is a picture whatever its OCR says" rule are
  product semantics — see `DESIGN-language.md §3.1`. Only the regex engine usage changes.
- **Test file comes first** (see Testing Decisions), because this file is currently unlinked.

### B2-3. Bound the OCR queue and remove the static gate — M / Medium

Today: an **unbounded** `BlockingCollection<Action>`, a dedicated MTA thread, and a static process-wide
`SemaphoreSlim` whose only job is to stop two `OcrService` instances calling `RecognizeAsync` at once.

- Replace with one bounded `System.Threading.Channels` channel (`BoundedChannelFullMode.DropOldest`,
  a documented small capacity) and a single consumer task. Dropping the *oldest queued* image is correct:
  the newest screenshot is the one the user just took.
- The single shared reader makes the semaphore unnecessary. `ReOcr` currently constructs a **second**
  `OcrService`, relying entirely on the static gate for serialisation; it must instead share the one
  queue.
- Preserve every measured WinRT quirk the class documents: one `RecognizeAsync` at a time, full-image
  input, the downscale guard against `MaxImageDimension`, and the typed `LanguageNotAvailable` result
  rather than silent garbage.
- This is **only** the queue mechanics. `Windows.Media.Ocr` stays; Tesseract, ImageSharp and SkiaSharp
  are all rejected (licence, native payload, or measured-worse accuracy).

### B2-4. Colour and entity parsing to the BCL — S / Medium

Two hand-written parsers, now single copies after Bucket 1:

- **Colour**: `TryParseColor` + `Channel` (hex3, hex6, hex8, `rgb()`, `rgba()` percent channels, and a
  sixteen-name table). Replace the parsing with `System.Drawing.ColorTranslator.FromHtml` behind a thin
  adapter that keeps the existing contract: **unknown, `inherit` and `transparent` return null** (the
  caller's fallback), and output is lower-case `#rrggbb`.
- **Entities**: `DecodeEntities` + `Entity`, with a deliberate rule that an *unknown* entity is left as
  raw text. `System.Net.WebUtility.HtmlDecode` decodes the full HTML5 named-entity table but also
  decodes some entities without a trailing semicolon. **Write the entity test first**, then decide
  whether the behaviour change is acceptable; if the no-semicolon case matters, keep a narrow wrapper
  that pre-checks for a trailing `;`.
- Applies to the Markdown export path only. Nothing here is on the capture path.

### B2-5. `Path.GetInvalidFileNameChars()` — S / Low

Replace the hand-listed `<>:"/\|?*` array with the BCL call inside the existing `Clean` routine. Keep
everything else in that routine, which is real Win32 knowledge with no BCL equivalent: one space per bad
character (so `a/b` becomes `a b`, not `ab`), code-point-safe truncation so a surrogate pair is never
halved, `TrimEnd` of dots and spaces, and the reserved-device-name prefix (any extension — `CON.txt` is
still `CON`).

### B2-6. `Intl` for date and number formatting — S / Low

`formatTime`, `dateBucket` and `formatStamp` currently call `toLocaleDateString` **per row, per render**.
`clock()` hand-rolls 12/24-hour output with `padStart`.

- Create three module-level `Intl.DateTimeFormat` instances once and reuse them. Keep the existing
  English grammar ("Yesterday", weekday name for the rest of the week, short date beyond) and the
  existing `'en-GB'` locale choice — this is a performance change, not a localisation change.
- `clock()` becomes an `Intl` format with `hourCycle: 'h12' | 'h23'`; uppercase the marker to preserve
  the current `09:25 PM` shape and keep the `12h`/`24h` setting authoritative.
- The row-count "1.2k" compactor may use `Intl.NumberFormat` with `notation: 'compact'` only if it is
  lower-cased to preserve the design language; otherwise leave it.
- `formatBytes` **stays custom** — `Intl` has no binary (1024) unit and `pretty-bytes` is not worth a
  dependency for ten lines.

### B2-7. `JsonSerializerContext` for config and bridge DTOs — S / Low

- Add a source-generated serializer context for `Config` and its nested notification settings, and use
  it in `Load`/`Save`. `[JsonIgnore]` on the non-persisted flag must remain ignored.
- Doing the same for the bridge replies requires first converting the **anonymous types** used for
  `init`, `storageUsage` and config replies into named records. That conversion is the real cost and may
  be split into its own slice.
- Preserve the existing, well-reasoned failure handling: corrupt JSON → defaults; `IOException` or
  `UnauthorizedAccessException` → **keep the file, never overwrite**. That distinction is load-bearing
  and must not be flattened by a rewrite.

### B2-8. WPF point conversion and toast animation respect — S / Low

- Replace the hand-rolled `ScreenToClient` + signed 16-bit `lParam` unpacking + `TransformFromDevice`
  sequence in the toast hit-test with `Visual.PointFromScreen`.
- `Motion.On` exposes `SystemParameters.ClientAreaAnimation` and is currently **read by nobody**. Either
  consult it in the toast fade (the documented intent) or delete it — do not leave it as decoration.
  The first option is preferred; it is a real accessibility setting.
- **Do not** remove the `WM_NCHITTEST` click-through hook. Making the root background null is a
  behaviour change on a UX-critical path and is not in this spec.

### B3-1. Icons to `lucide-react` — S / Low

- Replace the ~38 generic icons with `lucide-react` imports. **Keep hand-drawn:** the add-row icon, the
  task-list icon and the ordered-list icon (hand-digitised numerals), which are this product's shapes.
- Keep the icons module as an adapter: re-export the same export names and map `size`/stroke onto
  lucide's 24-unit grid with `absoluteStrokeWidth` so the 1.5-stroke look at 16 px is preserved. That
  keeps every consumer import unchanged and makes this a one-file slice.
- Every button keeps its existing `aria-label`; the checklists require drawn 16/20 px strokes and "one
  icon family", so a visual pass by a fresh reviewer is part of acceptance.

### B3-2. `RowMenu` to Radix Context Menu — M / Medium

- Adopt `@radix-ui/react-context-menu` for dismissal, roving focus, Home/End, Escape and
  floating-ui collision handling. This deletes the hand-written outside-click listener, the
  `querySelector('[role=menuitem]')` focus dance, the arrow walk with an `offsetParent` filter, and the
  hard-coded `innerWidth - 256` / `innerHeight - 360` clamps.
- **Keep the menu flat.** The "no flyout to clip, flip or portal" decision is documented and deliberate;
  the Move-to-tab section must stay an inline section, not a Radix `Sub`. Convert its `data-move` toggle
  attribute into proper `menuitemradio` semantics *in place*.
- Preserve every class name via `className` on each Radix part, because the row-menu spec asserts the
  danger colour and an inline no-overflow layout.
- Radix menus add **typeahead** (typing `d` jumps to Delete). Confirm it does not collide with the
  window key matrix, which already stands down while a menu is open.

### B3-3. Tab drag to `@dnd-kit`, popover to Radix — M / Medium

- `@dnd-kit/core` + `@dnd-kit/sortable` with a horizontal strategy restricted to custom tabs, plus
  `KeyboardSensor` and `sortableKeyboardCoordinates`. This closes the "no keyboard path to reorder"
  gap. Mandatory: `activationConstraint: { distance: 8 }`, or a click-drag steals the mouse-down that
  selects a tab.
- Replace the third hand-rolled popover (outside-click + arrow walk + Escape + inline collision magic
  numbers) with a Radix dropdown menu positioned by floating-ui `shift`.
- **Do not touch the roving-tabindex workaround in the same slice.** There is a deliberate
  single-tab-stop implementation that exists so `Left`/`Right` from a focused tab are not double-counted
  by both Radix and the keyboard matrix. It has a dedicated regression test that exists because it broke
  before. Separate slice, separate proof.

### B3-4. Radix radio group, progress and a shared dialog hook — S / Low

- `@radix-ui/react-radio-group` for the three settings groups (time format, theme, zoom). This is both a
  dedupe and a bug fix: those nine radios have no arrow-key navigation today.
- `@radix-ui/react-progress` for the storage bar, preserving `aria-valuemin/max/now`.
- Extract one hook for the dialog close-focus behaviour and one for the Escape-stop-propagation
  behaviour. They are copy-pasted across five dialogs — eight copies of the escape block and five of the
  close-focus block. The `.row[tabindex="0"]` fallback selector is a stringly-typed contract with the
  row component; extracting the hook must make that coupling explicit, not silently change it.
- The settings nav declares `role="tabpanel"` with no `tablist`/`tab` around it. Either adopt Radix Tabs
  or drop the role. **Caution:** Radix `Tabs.Trigger` renders `role="tab"`, and the keyboard spec clicks
  those nav items by `role="button"`. Use `asChild` with a real button, or leave the nav alone.

### B3-5. `clsx` + named utility classes for inline styles — S / Low

- Adopt `clsx` (~0.3 kB) for the hand-rolled class concatenation and replace the worst inline style
  objects with named classes in the existing stylesheet.
- **Tailwind is explicitly rejected.** The stylesheet is already a token layer, and the UX checklist
  certifies 124 contrast pairs against computed values. A port churns all of them for no user-visible
  gain. The debt is the 59 inline style objects, not the token system.

### B3-6. Make the table selection visible — S / Low

`prosemirror-tables`' stylesheet was never imported, so `CellSelection` and the gap cursor are functional
but invisible.

- Add theme-token rules for selected cell, gap cursor, column resize handle and selected node. The
  library's own stylesheet hard-codes colours and would violate the no-hardcoded-colours rule, so write
  the rules against existing tokens rather than importing the file.
- **Do not** enable `resizable: true` / `colwidth` in this spec. See Out of Scope.

### B3-7. Fix the hardcoded colour swatches — S / Low

Five literal hex values sit in the editor toolbar's colour swatch list, one of which duplicates the
accent-text token. Move them into the theme as named ink tokens and reference the variables. This is a
standing-rule violation, not a preference.

## Testing Decisions

**What makes a good test here.** Assert the user-visible contract with literal expected values: a paste
produces these bytes, a key produces this row, an export produces this Markdown. One behaviour per test.
No test may assert a private helper's existence or shape. Where the current code documents a measured
defect (the accent-matching mismatch, the `####` column width, the "empty cell keeps its column" rule),
the test name should name the defect.

**Gate before any refactor.** `ClipTags`, `Config`, `CaptureService` and `OcrService` are not linked into
the test project. Any slice touching them **starts** by linking the file and writing a characterisation
test of today's behaviour, then changes the code, then keeps the test green. Without this the slice is a
blind change and should be rejected at review.

**Per-item seams.**

| Item | Seam | Prior art |
|---|---|---|
| B2-1 declarations | Build + one struct-size assertion | The struct-size invariant is currently only a comment |
| B2-2 tag regexes | xUnit, new `ClipTags` test file | `TextGridTests` (tabulation rules), `ClipSearch` grammar tests |
| B2-3 OCR queue | xUnit for queue policy only (bounded, drop-oldest, single consumer); OCR accuracy stays a live manual check | The class documents WinRT quirks that only a live run proves |
| B2-4 colours/entities | xUnit, golden strings | `ClipExportSheetTests`, `HtmlFragmentTests` |
| B2-5 filenames | xUnit on `SuggestedName` | Reserved-name and surrogate cases have no test today — add them |
| B2-6 `Intl` | Playwright assertions on rendered timestamps | `keyboard.spec` asserts list meta text |
| B2-7 JSON context | xUnit: round-trip + the corrupt/locked distinction | `Config` has no test today |
| B2-8 WPF point math | Manual: toast placement at 125/150 % and on a second monitor | Recorded DPI matrix in the acceptance doc |
| B3-1 icons | Playwright (accessible names survive) + fresh visual review | `rowmenu.spec` uses accessible names |
| B3-2 menu | Playwright `rowmenu` spec, extended for the inline move section | Existing 4 tests |
| B3-3 tabs | Playwright: arrow-select, and **new** keyboard reorder test | `keyboard.spec` tab tests |
| B3-4 radios | Playwright: arrow keys change theme/zoom | None today — this is the new coverage |
| B3-6 table | Playwright: selection is visibly highlighted | `excel-fidelity`, `tables` specs |

**Compiler as a seam.** Enable `noUnusedLocals` and `noUnusedParameters` in the web typecheck. That
converts "an audit found dead code" into "the build fails". Land it as its own slice so the fallout is
reviewed rather than bundled.

**Cold-open measurement is a gate, not a note.** Measure cold open ×3 before and after each Bucket 3
slice. Budget is <150 ms; the baseline is already 262–310 ms. A slice that adds measurable time must
justify itself or be dropped.

## Out of Scope

Deliberately deferred, each with the trigger that would reopen it:

1. **`@tanstack/react-query`.** Would remove a hand-rolled cache and three race-sequence refs (~150
   lines) but rewrites the trickiest state machine in the app, which has three dedicated specs with zero
   tolerance (no empty-state flash; exact scroll preservation). Trigger: the app-state component is
   split up first, or a fourth race bug is reported.
2. **`HtmlAgilityPack` for the Markdown scanner.** Export path only, no test net, and the converter's
   nine pinned output behaviours (CSS-derived spans, task lists, blank-line policy, table shape) would
   need re-specifying. Trigger: the converter produces a user-reported export bug.
3. **Tiptap `colwidth` + `resizable: true`.** `table-layout: fixed` is exactly what reintroduced the
   owner's reported "column too small and not expandable" bug; a long remarks cell must be allowed to
   widen. Trigger: a `min-width`-preserving strategy is designed and proven against the Excel fixtures.
4. **FTS5 search.** Already bundled and costs zero bytes, but the team measured 0.12–0.38 ms at 1,000
   rows and recorded "revisit only with paged history". Trigger: `MaxItems` moves past ~2,000 for real
   users, or the per-term full-body scan appears in profiles.
5. **Tailwind migration.** Rejected above.
6. **Any change to the clipboard engine, paste injection, focus forcing, the keyboard matrix, or
   CF_HTML byte offsets.** These are the product. WPF's `DataObject` is measured to degrade an Excel
   range paste to a single cell.
7. **Tray icon.** The static `Assets\clip.ico` already ships with 8 frames; wiring it in place of the
   117-line runtime ICO encoder is a separate, trivial slice and is not needed to satisfy this spec.
8. **`Chevron`-style icon geometry tuning.** Any sub-pixel shift is a visual-review item, not a code item.

## Further Notes

- **The single biggest constraint is cold open.** The bundle is one HTML file; every library is paid for
  on first paint, which is already 2× over budget. Bucket 3's packages total roughly 50–60 kB. Only the
  icon change clearly pays for itself (it *removes* code). Slice and measure.
- **Do not batch Bucket 2's items.** They touch eight different files with eight different kinds of risk;
  five of them land in files with no test today. One slice, one gate.
- **Honesty about "all".** A regex scan proves a member is unreferenced; it cannot prove a branch is
  unreachable. The compiler settings above are the only way to move from "searched" to "proved". Until
  then, report findings as "verified unreferenced", never "no dead code remains".
- **Follow `AGENTS.md`:** slices ≤5 production files, disjoint file sets, no TODO/FIXME/stubs, no empty
  catch without a reason, 0-warning Release, every checklist row evidence-backed, and never sign a
  visual row as the builder.
- **Report format per slice:** the slice, the gate output, the cold-open delta (Bucket 3 only), and the
  evidence. State what was *not* changed and why, if a planned change was dropped.

### Sizing and recommended order

| Order | Slice | Size | Complexity / risk | Depends on |
|---:|---|---|---|---|
| 0 | Enable `noUnusedLocals` / `noUnusedParameters` | S | Low | — |
| 1 | Link `ClipTags`/`Config`/`CaptureService`/`OcrService` + characterisation tests | S | Low | — |
| 2 | B2-5 filenames, B2-7 JSON context, B2-6 `Intl` | S | Low | 1 |
| 3 | B2-1 declarations consolidation + struct-size assertion | S | Low | — |
| 4 | B2-2 `[GeneratedRegex]` + alternation equivalence test | M | Medium | 1 |
| 5 | B2-4 colours and entities (test first) | S | Medium | 1 |
| 6 | B2-3 bounded OCR channel | M | Medium | 1 |
| 7 | B2-8 point conversion + `Motion.On` | S | Low | — |
| 8 | B3-7 colour tokens, B3-6 table selection CSS | S | Low | — |
| 9 | B3-1 icons | S | Low | — |
| 10 | B3-4 radios, progress, dialog hook | S | Low | — |
| 11 | B3-2 context menu | M | Medium | 8 |
| 12 | B3-3 tab drag (popover and roving-focus separately) | M | Medium | — |
| 13 | B3-5 `clsx` + inline-style cleanup | S | Low | — |

Do not start 11 before 8: an invisible selection behind a new menu is untestable. Do not merge 12's two
halves; the roving-focus workaround has its own regression history.

---

# Appendices — handoff context

Everything below exists so this spec stands alone. The analysis that produced it came from six
parallel codebase audits plus direct reading; those audits are summarised here because the original
working notes are not in the repo.

## Appendix A — Baseline state (measured, not assumed)

| Fact | Value |
|---|---|
| `dotnet build -c Release` | 0 warnings, 0 errors |
| xUnit | 77 passed / 0 failed |
| Playwright | **65 tests in 9 spec files** (`editor-flows` 7, `editor-guards` 8, `excel-fidelity` 7, `keyboard` 30, `multiselect` 2, `rowmenu` 4, `tabcache` 2, `tables` 1, `tsv-table` 4) |
| TypeScript `tsc --noEmit` | clean |
| Built page | one file, ~3,112 kB (1,297 kB gzip) |
| Cold open | **262.7 / 282.4 / 309.9 ms** vs a <150 ms budget (`docs/ACCEPTANCE-v2.md`) |
| Warm open | 49.8–60.6 ms |
| Exe | single-file self-contained, ~208 MB |

**Stale fact to correct, not trust:** `AGENTS.md` says the e2e suite is "16 Playwright tests". It is 65
across 9 specs. If a later agent cites 16, it is reading a stale line.

**Also stale:** `breakMarks.ts` cited `e2e/breakmarks.spec.ts`, a file that has never existed. Bucket 1
repointed it at `keyboard.spec.ts`, which is where that coverage actually lives.

**Source sizes at handoff:** `App.tsx` 1,630 · `styles.css` 2,543 · `SettingsDialog.tsx` 687 ·
`HtmlToMarkdown.Inline.cs` 306 · `ClipTags.cs` 248 · `OcrService.cs` 204 · `RowMenu.tsx` 203 ·
`icons.tsx` 255 · `TrayIcon.cs` 117. Three of these exceed the 400-line budget; that is tracked debt, not
a defect to fix inside this spec.

## Appendix B — Every candidate evaluated, including the rejections

This is the table to read before proposing any package. Each rejection has a reason that would otherwise
be re-discovered the hard way.

### Accepted (Bucket 3)

| Package | Licence | Why it earns its place |
|---|---|---|
| `lucide-react` | ISC (MIT-equivalent) | The only item that *removes* code and bundle; `IconSettings` is literally a lucide path back-fitted to a 16 px grid |
| `@radix-ui/react-context-menu` | MIT | Radix already ships; replaces hand-written focus/collision/outside-click |
| `@radix-ui/react-radio-group` | MIT | Fixes a real a11y bug (9 radios, no arrow keys) |
| `@radix-ui/react-progress` | MIT | Correct `aria-value*` semantics |
| `@radix-ui/react-dropdown-menu` | MIT | Third hand-rolled popover becomes a real menu |
| `@dnd-kit/core` + `@dnd-kit/sortable` | MIT | Only way to get a keyboard reorder path; HTML5 DnD cannot |
| `clsx` | MIT | ~0.3 kB, replaces hand-rolled class concatenation |

### Rejected — do not resurrect without new evidence

| Candidate | Licence | Reason rejected |
|---|---|---|
| **`sonner`** (toasts) | MIT | `.toast` selectors carry **6 assertions across 4 spec files**, the two-toast cap is a documented product decision, and the `hint` field exists for one native `title`. 45 lines saved is not worth 6 assertions. Only revisit if toasts grow action/undo buttons. |
| **Tailwind** | MIT | The stylesheet is already a token layer; the UX checklist certifies 124 contrast pairs against computed values. A port churns all of them for no user-visible gain. The real debt is the 59 inline style objects, fixed by `clsx`. |
| **`postcss` / `css-tree` / `@csstools/css-tokenizer`** for the Excel CSS parser | MIT | Two audits disagreed here. The deciding argument: the hand-written parser **silently skips** malformed CSS, which is what makes real Excel clipboard HTML survivable. The platform CSSOM parser throws. Keep custom; gate on `excel-fidelity`. |
| **`@tanstack/react-query`** | MIT | Rewrites the trickiest state machine, guarded by 3 zero-tolerance specs. Deferred with trigger (Out of Scope §1). |
| **`downshift` / `@react-aria/combobox`** | MIT / Apache-2.0 | The search box completion is a **mid-string token fragment**, not a whole-value query; `tagFrag`/`chooseTag` deliberately reject a second `tag:` and replace only the token. No combobox library models that. `cmdk` is disqualified outright — it owns the input value and binds a document-level keydown that would break `Ctrl+Tab`. |
| **`react-hotkeys-hook` / `tinykeys` / `hotkeys-js` / `mousetrap`** | MIT | They scope hotkeys *to* focus, the inverse of this app's contract ("the window key matrix wins, with per-key carve-outs"). See Appendix C. |
| **`@tanstack/react-virtual` extra options** (`followOnAppend`, `anchorTo`) | MIT | Already installed, and tempting, but the hand-rolled anchor also handles **same-length reorder**, which `followOnAppend` may not. A hard numeric `scrollTop` assertion guards it. Deferred; not in scope. |
| **`NHotkey.Wpf` / `NHotkey`** | MIT | Window-bound by design: to get a visible-window-free hotkey you construct the message-only window yourself anyway, so it saves 2 declarations. Also loses per-binding registration failure reporting (a taken plain-paste chord must not disable the main one) and has no notion of which modifiers a combo uses. |
| **`InputSimulator` / `InputSimulatorPlus` / `WindowsInput` / `GlobalMouseKeyHook`** | MIT | Abandoned (2013–2020) or wrong category (hooks, not injection). None exposes the `IsDown`-gated key-up, the unassigned-key menu-mask tap, or `SendInput`'s return value as a delivery assertion. |
| **`SharpHook`** | MIT | Active and good, but ships a RID-specific native `libuiohook` — a direct conflict with `PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`. |
| **`Vanara.PInvoke.*`** | MIT | Correct and maintained, but 10–15 packages at 200–400 KB each in a 208 MB single exe, for a ~20-line saving. New supply-chain surface per package. |
| **`PInvoke.User32`** | MIT | Approximately 2020, effectively unmaintained. |
| **`Microsoft.Windows.CsWin32`** | MIT | **The one acceptable generator** — source-only, no runtime assembly. Use only if a slice proves the no-runtime-assembly claim; otherwise hand-consolidate. |
| **`MahApps.Metro` / `Wpf.Ui`** | MIT | Would import a full theme system that fights the hand-built design language and the existing theme dictionary swap, to save ~4 DWM declarations. |
| **`Windows.UI.Notifications`** toasts | — | Unpackaged Win32 apps need an AUMID registered through an `IPropertyStore`-tagged shortcut plus a COM activator, and the OS dismisses toasts when the process exits. Also loses the custom grid/font layout. |
| **`securifybv.ShellLink`** | MIT | Replaces a working 2-call COM surface with a new binary-format writer that must stay byte-compatible with Explorer's Startup folder. Higher risk than the COM it removes. |
| **`WScript.Shell` late binding** for shortcuts | — | Loses compile-time safety and `GetPath` fidelity, which `Autostart.IsEnabled()` depends on for an exact path compare. |
| **`Dapper` / EF Core** | Apache-2.0 / MIT | Would flatten an expression index whose literal must stay **byte-identical** to the `substr()` in the query (SQLite only uses an expression index for an identical expression). The code comments this three times. |
| **`Polly`** for the clipboard retry loop | BSD-3 | Enormous for a 5×30 ms retry around a COM call. |
| **`System.Reactive`** for the capture debounce | MIT | ~700 KB to replace a 2-line `DispatcherTimer` restart. |
| **`Lucene.NET`** | Apache-2.0 | A second source of truth that must be rebuilt on every capture, dedupe move and OCR write, for a 200-row default history. |
| **`FuzzySharp` / `SimMetrics.Net`** | MIT / Apache-2.0 | Product research ranks fuzzy search last ("noisy results"); the frozen contract is ordinal case-insensitive substring. |
| **`Tesseract`** | Apache-2.0 + models | Native `leptonica`/`tesseract` DLLs plus a traineddata file, and measured *worse* than Windows OCR on dark UIs and tables. |
| **`ImageSharp`** | **Six Labors Split License** | Not pure OSS — paid above a revenue threshold. Licence alone disqualifies it for a no-cost single exe. |
| **`SkiaSharp`** | MIT | ~9 MB native payload for resampling the WinRT decoder already performs. |
| **`html2rtf`-class converters** (`HtmlToOpenXml`, `MarkupConverter`, `Toxy`, `NReco.*`, `ServiceStack.Text`) | various | Wrong output format (.docx, ~8 MB of OpenXml), .NET Framework only and abandoned, MS-PL abandoned with transitive SharpZipLib, or **GPL-2.0 / commercial** — a licence blocker for a proprietary exe. |
| **`ReverseMarkdown`** (full swap) | MIT | Only viable as a full `HtmlToMarkdown` replacement, which loses nine pinned behaviours. Aligns with the deferred `HtmlAgilityPack` decision: parser-only, never full swap. |
| **`SharpHook`/`GlobalMouseKeyHook`** for observation | MIT | Not injection; irrelevant to paste-back. |
| **`synergy`-style / `Devbas/ClipboardHub`** | — | Node/Electron; no Windows format-enumeration equivalent. |

**Licence screen result.** Safe for this product: MIT, ISC, BSD, Apache-2.0. **Blocked:** anything GPL
(Ditto/CopyQ are GPL-3.0 and are read-only reference — never translate their code), ServiceStack.Text,
NReco commercial terms, and the Six Labors split licence.

## Appendix C — Verified custom, do not "library-ise"

Each of these was examined and the custom code is the correct answer. Reasons are the load-bearing part.

| Area | Why it stays |
|---|---|
| **Clipboard format snapshot/restore** | No library writes raw `HGLOBAL`s per format. WPF's `DataObject` is *measured* to degrade an Excel range paste to **one cell** — it re-registers its own marker, wraps values in OLE private data, and offers an "Embed Source" Excel prefers. The OLE route also cost **1077 ms of Excel's time vs 237 ms** when the OLE plumbing set was skipped. |
| **Paste injection** | `IsDown`-gated modifier release (a key-up for a key never down swallows the chord); the unassigned-key menu-mask tap inside `WM_HOTKEY` before the popup takes focus; `SendInput`'s return value treated as a delivery assertion for elevated targets. Pure ordering and timing — no package exposes it. |
| **`ForegroundApp.Force`** | `AttachThreadInput` to the *foreground* thread (not the target) is what makes `SetForegroundWindow` succeed while another app is active. `Window.Activate()` cannot. |
| **Global hotkey window** | Message-only `HwndSource`; per-binding `Registered` reporting; and the key parser exists specifically because `Keys`' friendly names map `"1"` to a mouse button. |
| **Clipboard change listener** | No BCL clipboard-change event exists. `HwndSource` is already the BCL piece; the debounce is what makes capture see a complete clipboard (apps publish formats in several calls). |
| **CF_HTML byte offsets** | `StartHTML`/`StartFragment` are **UTF-8 byte** offsets, not string indices; slicing the string mangles non-ASCII. Decoded independently on each side (C# bytes, JS decoded string) because each owns a different input. |
| **Keyboard matrix** | 30 tests. Row-index paste (`Ctrl+1..9` = visible row), text-field carve-outs, the IME guard, `Ctrl+T` suppressed only while text is present, and conditional `preventDefault` so a non-action leaves the keystroke intact. |
| **Excel style/allow-list layer** | `SAFE_VALUE` is a security boundary. The parser's silent-skip is what makes malformed Excel CSS survivable. The file's comments record two measured defects it was written to fix (`#FFF` fills dropped; a 90 px cell clipping its last digit under a wider fallback font). |
| **Text grid (`WidthOf`/`IsWide`)** | No BCL or NuGet API exposes East-Asian display width. Padding-only use, pinned by 4 tests. |
| **RTF Latin-1 envelope** | `RtfText` was the byte-exact wrapper for stored RTF. The *class* is deleted (Bucket 1) but **the reasoning matters if it is ever revived**: Latin-1 is the only encoding mapping every byte 0x00–0xFF to one char and back. |
| **Tag classification rules** | Nine language signatures, six shape rules, the preview guard, "an image is a picture whatever its OCR says". The failure preference is stated: a missing tag is acceptable, a wrong one is not. Only the *regex engine usage* changes (B2-2). |
| **Contrast math** | Relative luminance + canvas probe is the only way to resolve keyword and `windowtext` colours. ~25 lines of WCAG spec. |
| **Search model** | Boolean AND filter, ordered by `sort_seq`. **There is no scoring anywhere** — if a later agent assumes "hand-rolled fuzzy ranking", that is a misreading. |
| **Config failure handling** | Corrupt JSON → defaults; `IOException`/`UnauthorizedAccessException` → **keep the file, never overwrite**. Most codebases get this wrong; do not flatten it in B2-7. |
| **`Installer`/`ShortcutLink` design** | The Startup-folder `.lnk` is a deliberate product choice over a registry `Run` value: "a visible file the owner can find, inspect and delete by hand". Do not reverse it. |

## Appendix D — Real defects found during the audit, deliberately **not** fixed here

Recorded so they are not lost, and so a later agent does not mistake them for intentional design.

1. **`var(--highlight)` is written into saved clip bodies.** The highlight is applied as an inline
   `background-color` of `var(--highlight)`, an unresolvable variable outside this app — so a clip
   exported to Word or pasted elsewhere loses its highlight. Fix by resolving to a concrete colour at
   toggle time, or accept `multicolor` fidelity loss. **Worth its own ticket.**
2. **`Motion.On` is read by nobody.** `SystemParameters.ClientAreaAnimation` exists so the toast can
   respect the Windows "Animation effects" toggle, and no call site consults it. B2-8 covers wiring it.
3. **The toast placement uses `SystemParameters.WorkArea`** in the shell (primary monitor only, in DIP)
   while the toast and tray placement correctly use per-monitor `Screen.FromPoint` + DPI scale. On a
   second monitor or scaled setup the shell sizes against the wrong work area.
4. **`ForegroundApp`'s PID→name cache is an unbounded dictionary** with no eviction — a slow leak over a
   long tray session.
5. **`SearchFull`'s silent degradation is gone, but the equivalent remains elsewhere:** a format
   snapshot that fails to open the clipboard returns an empty list, storing an item with zero formats
   that later pastes as plain text with no notice.
6. **Settings nav declares `role="tabpanel"` with no `tablist`/`tab`.** Invalid ARIA today (see B3-4).
7. **Nine settings radios have no arrow-key navigation** (see B3-4).
8. **`prosemirror-tables`' stylesheet is never imported**, so cell selection and the gap cursor are
   functional but invisible (see B3-6).
9. **Five hardcoded hex colours in the editor toolbar** violate the standing rule, and one duplicates
   the accent-text token (see B3-7).
10. **A dead catch-all:** `Motion.On` aside, several empty catches in the OCR/image path carry no reason
    comment, which the standing rules require.

## Appendix E — Where the evidence lives

| Topic | Location |
|---|---|
| Cold/warm open, DPI matrix, memory | `docs/ACCEPTANCE-v2.md` |
| Search performance @1k/@5k, FTS5 deferral decision | `docs/RESEARCH-features-and-scale.md` |
| Clipboard-manager practice survey (Ditto/CopyQ/PowerToys), and the **GPL read-only rule** | `docs/RESEARCH-logic-best-practices.md` |
| Tag design intent (§3.1) | `docs/DESIGN-language.md` |
| Excel fidelity bug history (fills dropped, `####` widths, font substitution) | comments in the Excel style module and `docs/AUDIT-*.md` |
| Tab model decision (single parent, move-not-copy) | `docs/RESEARCH-tabs-pinning.md` |
| Stack decisions and what was rejected before (Syncfusion→TipTap, Tauri/Electron/Avalonia) | `docs/STACK-decision.md`, `docs/AUDIT-tiptap-port.md` |
| Acceptance source of truth | `docs/CHECKLIST-features.md`, `docs/CHECKLIST-uiux.md` |

**Do not edit `docs/AUDIT-*.md` or historical design docs.** They reference files this spec deletes;
that is intentional history, not stale documentation to clean.

## Appendix F — Confidence and what was *not* audited

The six audits covered: React shell/UX, editor and rich text, C# text conversion, Win32 interop and tray,
storage/search/capture/OCR, and a duplicated-utilities inventory. Across them every source file in
`Core`, `Interop`, `Host`, `UI` and `UI/web/src` was read.

**Not audited, so do not assume either way:** the installer/packaging path, CI configuration, the
`build-release.cmd` publish pipeline, accessibility beyond ARIA roles (no screen-reader session was
run), and actual runtime behaviour on a second monitor or an elevated target app.

**On the "all dead code removed" claim.** A reference scan proves a member is unreferenced. It cannot
prove a branch is unreachable, a parameter is unused, or a config field is dead. The compiler settings in
slice 0 are the only route from "searched" to "proved". Report as *verified unreferenced* until then.

