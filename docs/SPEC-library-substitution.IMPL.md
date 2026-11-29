# Implementation log — SPEC-library-substitution.md

Running record of slices completed. Written so state survives a chat compaction: if you are a
later agent, read this to learn what is already done and what the measured deltas are.

**Do not commit anything without the owner's approval.** The tree also carries pre-existing
uncommitted work that is not part of this spec.

## Gates

| Gate | Command | Baseline at start | Now |
|---|---|---|---|
| Build | `dotnet build -c Release` | 0 warn / 0 err | **0 / 0** |
| xUnit | `dotnet test tests\Clip.Tests\Clip.Tests.csproj -c Release` | 77 passed | **357 passed** |
| Typecheck | `cd UI\web; npm.cmd run typecheck` | clean | **clean** |
| e2e | `cd UI\web; npm.cmd run e2e` | 65 passed | **65 passed** |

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

## Next slice

**B2-1** (consolidate 11 duplicated P/Invoke declarations). Notes from the spec:
- `GetClipboardSequenceNumber`, `GetForegroundWindow`, `GetWindowThreadProcessId` are each declared 3×.
- `ClipHost.Actions.cs:360-393` is a verbatim duplicate of `ForegroundApp.cs:44-70` while `:251`
  already calls `ForegroundApp.Force` — the file imports the same API twice.
- Do NOT widen the accepted `Core ↔ Interop` deviation. `CaptureService`'s three clipboard calls
  should move behind the existing Interop surface.
- Do NOT adopt `Vanara.PInvoke.*` (10–15 packages). `Microsoft.Windows.CsWin32` only if it proves
  to add no runtime assembly.
- Add one assertion that `Marshal.SizeOf<INPUT>()` is 40 bytes on x64 — the current `InputUnion`
  comment says the size is load-bearing and nothing verifies it.

Then: B2-4 (colours/entities, test first), B2-3 (bounded OCR channel), B2-8, then Bucket 3.

## Standing constraints for any agent picking this up

- One slice at a time. Builds and e2e share `dist/`, `obj/`, `bin/` and `node_modules/`, so
  **concurrent** sub-agents corrupt each other's output. Worktrees do not help: they branch from
  `4dce899`, which lacks all the uncommitted work.
- Never leave a red gate. Never commit without approval. Never `git stash`/`checkout --`/`clean`.
- Report per slice: files changed, verbatim gate output, measured delta, what was not changed.
