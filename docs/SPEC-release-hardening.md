# Clip — release hardening and codebase gaps (agent spec)

**Status:** ready for an implementation agent. Baseline: Release build 0 warnings / 0 errors, xUnit
67/67, Playwright 61/61, typecheck clean. The published artifact is unsigned; Smart App Control is off
on the owner's PC; a local certificate authority was tried and **does not bypass SAC** (it was removed).

**How to read the sizing:** Size is S/M/L and complexity/risk is Low/Medium/High. These are effort
classes, not calendar promises. Dependencies and the recommended order are in §A–J and the table near
the end. Work in small slices (≤5 production files), keep every gate green, and never sign off a
visual row as a builder.

---

## Problem Statement

Clip works for its owner on one PC, but it is not yet a product a customer can buy, install, trust
and keep updated. A fresh PC with Smart App Control on cannot run the unsigned build at all; a local
signature was proven insufficient. History — including anything a password manager or a customer
pastes — is stored in plaintext in the user profile. The app's behaviour at the advertised scale
(1,000 items, large Excel sheets), under a busy clipboard, and after a crash is not proven on the
release artifact. The host bridge and lifecycle have no tests, several modules are too large to
maintain safely, and there is no CI, installer, licence or privacy statement. The owner cannot
honestly sell this today, and a support engineer could not diagnose a customer's failure from what
the app records.

## Solution

Make Clip release-ready and maintainable without rewriting its core:

1. **Distribution:** a signed per-user installer, an uninstall entry, a signed update path, one
   version source, and CI that produces the signed artifact and its release record.
2. **Trust:** encrypt history at rest with a per-user key; add private-capture controls and a
   diagnostics export that never includes clip content.
3. **Proof:** measure cold/warm open, scroll, search, memory and large-sheet behaviour on the release
   artifact, with thresholds; fix the known UI-thread stalls.
4. **Reliability:** host-bridge tests, stale-read protection, backup/restore, corruption recovery
   from a backup.
5. **Maintainability:** Core/Interop one-way dependencies, no reflection for hotkeys, feature-sized
   modules, one home for duplicated serialization/style logic.
6. **Polish and truth:** close mock/host gaps, finish the agreed UX decisions, generate the release
   record, add README/licence/privacy, and keep the checklists evidence-backed.

The core clipboard engine, the page, and the store stay; this is hardening, not a redesign.

## User Stories

1. As a customer, I want to download a signed installer, so that Windows Smart App Control does not
   block Clip and I do not have to change a Windows security setting.
2. As a customer, I want a per-user install with a Start-menu shortcut and an uninstall entry, so that
   I can install without an administrator and remove it normally.
3. As a customer, I want to choose whether my history survives an uninstall, so that removing the app
   never silently destroys my clips.
4. As a customer, I want Clip to check for updates, verify the update's signature, install it, and
   roll back if it fails, so that I stay current without trust in an unsigned download.
5. As a customer, I want to see the installed version and build in About, so that support can identify
   what I run.
6. As a customer, I want my history encrypted on disk, so that another local user, a backup tool or a
   synced folder cannot read my copied passwords and documents.
7. As a customer, I want a private-capture mode and a per-app exclusion list, so that sensitive apps
   never enter history.
8. As a customer, I want a "sensitive" clip flag that masks or expires a clip, so that a one-off
   password is not kept indefinitely.
9. As a customer, I want one-click backup and restore of my whole history, so that a reinstall or a
   damaged database does not lose everything.
10. As a customer, I want a damaged database to recover from the last backup instead of silently
    starting empty, so that I understand what happened and can get my clips back.
11. As a customer, I want all clips exportable in a readable archive (text, rich text, images, file
    lists), so that I am not locked in.
12. As a customer, I want the list to scroll smoothly with 1,000 mixed-height clips, so that the
    history feels instant as advertised.
13. As a customer, I want search to stay under a stated latency at 1,000 clips, so that typing never
    lags.
14. As a customer, I want memory use to be measured and bounded, so that a tray utility does not
    consume a browser's worth of RAM without warning.
15. As a customer, I want a large Excel sheet to open with a clear limit and a warning before saving,
    so that I never lose an edit to an undisclosed 2 MB cap.
16. As a customer, I want a failed paste to say why and never claim success, so that I can retry with
    confidence.
17. As a customer, I want a missing WebView2 runtime to explain itself with a download link, so that a
    Windows 10 machine is not a dead end.
18. As a customer, I want the installer to clean up the Startup shortcut on uninstall, so that Windows
    does not try to launch a missing app.
19. As a customer, I want a privacy statement that says exactly what is stored, where, and that there
    is no telemetry, so that I can trust a clipboard tool.
20. As a customer, I want the English/Hindi/Chinese/Japanese IME path to work (Esc cancels a
    composition, Enter commits it, neither pastes), so that the keyboard contract holds for my
    language.
21. As a customer, I want a real Office/Chrome/Paint paste matrix verified, so that "paste exactly
    what I copied" is not only true for text.
22. As a customer on a second monitor or at 125–150 % zoom, I want the popup, toast, editor and dialogs
    on screen, so that DPI does not break the app.
23. As the owner, I want a diagnostics export that contains versions, settings, DB statistics and
    redacted logs but never clip content, so that I can support a customer without breaching privacy.
24. As the owner, I want a signed release record generated from the artifact (hash, size, stamp,
    signature, test counts), so that the docs cannot drift from what shipped.
25. As the owner, I want CI to prove build, tests, typecheck, e2e, publish, stamp and signature on
    every change, so that a stale or broken exe cannot ship again.
26. As the owner, I want a public code-signing setup that keeps the private key out of the repo and
    documents SAC behaviour, so that distribution is repeatable and safe.
27. As the owner, I want a bad release to roll back, so that an update emergency is recoverable.
28. As the owner, I want backup/restore verified before encryption is enabled, so that a migration
    cannot lose the history.
29. As a support engineer, I want one backup format and a restore that verifies integrity, so that
    recovery is predictable.
30. As a support engineer, I want storage limits enforced with an eviction notice, so that "storage
    full" does not silently stop captures.
31. As a developer, I want a host-bridge test seam that does not need WebView2, so that every bridge
    method and error path is testable in CI.
32. As a developer, I want stale list reads to be dropped or versioned, so that a slow read cannot
    resurrect a row the user just deleted.
33. As a developer, I want Core to depend on interfaces rather than Interop, so that domain logic is
    testable without Win32 or WPF.
34. As a developer, I want hotkey rebinding through an interface, not reflection, so that a rename
    cannot silently disable it.
35. As a developer, I want modules split by feature under the 400-line budget, so that a change does
    not require reading a 2,500-line stylesheet or a 1,600-line component.
36. As a developer, I want one home for CSV/TSV serialization and Excel style parsing, so that the
    list, editor and export cannot drift.
37. As a developer, I want a CI gate that blocks a red build and a 0-warning policy, so that quality
    is enforced rather than remembered.
38. As a developer, I want deterministic tests for every behaviour, with a tagged suite for the live
    clipboard/Office/IME cases, so that CI is fast and trustworthy.
39. As a developer, I want a performance harness that writes a baseline JSON and fails on regression,
    so that scale claims are evidence, not prose.
40. As a developer, I want encryption migration, wrong-key and corruption tests, so that the scariest
    change is the best tested.
41. As a developer, I want automated accessibility checks (axe) plus a real IME pass, so that the
    keyboard-first claim includes assistive technology.
42. As a developer, I want mock and host to share the parser/behaviour, so that a green e2e cannot
    hide a live difference.
43. As a security auditor, I want a short threat model for data-at-rest, signing keys, update
    integrity and logs, so that the design can be reviewed.
44. As a security auditor, I want a reproducible artifact (hash, stamp, signature) and no telemetry,
    so that the build can be verified independently.
45. As the owner, I want the release checklist to cite the generated record, so that no row claims a
    pass without evidence.

## Implementation Decisions

### A1. CI, versioning and the release record — M / Medium; first

- Add a Windows CI workflow (GitHub Actions, current GitHub remote). Jobs: restore; build Release with
  warnings as errors (keep the 0-warning bar); xUnit; TypeScript typecheck; Playwright on the built
  page; publish the self-contained exe; stamp the page; sign when signing secrets exist; compute hash
  and size; upload the artifact; run the installer smoke job on a clean runner/VM; run the perf harness
  nightly.
- Required checks on the main branch; a red gate blocks merge. No skipped/commented stages.
- One version source (MSBuild property, e.g. SemVer + git SHA in InformationalVersion); surface in
  About and in the installer. File/product/assembly versions derive from it. Do not hand-edit hashes or
  counts.
- Generate the release record from CI output (artifact name, size, SHA-256, page stamp, signature,
  test counts, known limits). The record is an output, not a parallel hand-written document.
- Keep the existing page build stamp and its guard; the guard must fail when the exe does not contain
  the exact current page.
- Acceptance: a pull request with a failing test or a stale page cannot merge; a successful run
  produces a downloadable exe and a record whose numbers match the artifact.

### A2. Installer, public signing and updates — L / High; after A1

- Installer: a signed per-user installer (WiX or Inno Setup; choose one) that installs under the user's
  local programs folder with no admin, creates the Start-menu entry, registers an uninstaller, and
  offers "keep my history" on uninstall. Include the WebView2 Evergreen bootstrapper and a clear
  message if it cannot install. Keep the portable exe as a secondary download if desired. Do not rely
  on a local certificate authority: SAC requires a certificate with public reputation.
- Signing: a purchased OV/EV code-signing certificate or a managed signing service (HSM/Azure Trusted
  Signing). Sign the exe, the installer and the update manifest with SHA-256 and a timestamp; verify
  in CI with `signtool verify`. The private key never enters the repo or the build log. Document
  SmartScreen/SAC reputation and the first-run experience.
- Updates: a signed manifest over HTTPS (version, URL, SHA-256, minimum OS, notes). Check on a user
  setting; download to a temp path; verify the signature/hash; close the shell cleanly; replace
  atomically; roll back on failure. No telemetry. Preserve history and settings. A bad update must be
  recoverable without a reinstall.
- Acceptance: on a clean Windows 11 VM with SAC on, the signed installer installs and Clip runs; the
  uninstaller removes the app, its Startup shortcut and its WebView2 profile, and the data-retention
  prompt behaves as chosen; an update moves a previous version forward and a tampered update is
  rejected with a clear message.

### B. Encryption at rest and private capture — L / High; after F (backup)

- Encrypt the history database with SQLCipher (SQLitePCLRaw's SQLCipher bundle) using a random 32-byte
  key wrapped by DPAPI for the current user, stored with a per-user ACL. Set the key before any schema
  or query. Validate the key on open; a wrong/lost key fails with a clear, non-destructive message and
  never creates a fresh database over the encrypted one.
- Migration: create a verified backup first; create the encrypted database; copy all rows and blobs;
  run an integrity check and compare row/blob digests; swap atomically; keep the plaintext file aside
  for one release and then delete it securely. Zero temporary key material. Document that a lost
  Windows profile/key means unrecoverable history (or define an explicit recovery-key option; owner
  decision).
- Measure SQLCipher overhead on list, search and capture; keep the WAL and secure-delete settings;
  ensure `Clear` still shrinks the file.
- Private capture: a pause-capture toggle (tray and page), a per-app exclusion list, and a sensitive
  flag that masks the body and can expire the clip. These are capture/store rules, not UI-only.
- Redact clip content from crash logs and diagnostics; never log bodies, titles or paths by default.
- Acceptance: a raw string scan of the database and its journal finds no sentinel clip text; an
  existing plaintext database migrates losslessly and search still works; wrong key is refused
  without data loss; backup/restore works encrypted; the private controls are covered by tests.

### C. Scale and performance proof, and UI-thread stalls — M / Medium

- Build a synthetic-history generator (1,000 and 5,000 items; text, rich HTML/RTF, images, tabs,
  pinned) and a measurement harness that records: cold launch → hotkey visible, warm show, scroll long
  tasks and frame budget, search p50/p95, list query, memory (host private/working set plus WebView2
  processes), database/WAL size, Clear time, and a 10,000-cell Excel parse/render/save. Write a JSON
  baseline and a short Markdown summary; run nightly and on release.
- Move remaining UI-thread work off the dispatcher: the multi-format clipboard snapshot for text/rich
  copies (use a dedicated STA clipboard thread with a hidden window/message pump, or copy HGLOBALs on
  the UI thread and process them on a worker; prove Excel no longer stalls), and the DIB encode at
  paste time. Cache image payloads (LRU, invalidated by edit) instead of re-serialising base64 on every
  request.
- Address the large-sheet path: cap cells/styles with a clear notice, stream the parse, render the
  table lazily, and either raise or compress the editor save limit so a user is warned before typing
  rather than refused after.
- Virtualiser: prove mixed-height 1,000-row scroll, selection stability across filters, capture-while-
  open insertion, and no reflow on selection.
- Set thresholds with the owner (for example search p95 < 50 ms at 1,000; warm show < 150 ms; no long
  task > 100 ms; an agreed memory ceiling) and fail the nightly harness on regression.
- Acceptance: the release record contains the measured table from the shipped artifact; no claim
  without a number on that artifact.

### D. Host bridge seam, tests and stale-read protection — M / Medium; first

- Extract the bridge's transport and platform actions behind interfaces: a message transport
  (receive/send), a clipboard gateway (copy/paste/restore), a modal gate, and a show/hide surface. The
  real implementation uses WebView2; a test implementation captures replies and events in memory.
  Keep the JSON contract: `{id, method, params}` → `{id, ok, result|error}`, events for captures,
  edits, deletes, clears, storage, theme, hotkey failures and corruption.
- Test every method and error path: malformed JSON, non-object, unknown method, missing/typed params,
  exactly one reply, typed errors without stacks; config clamps and rollback; hotkey rebind; save/
  editor guards; delete/restore/undo; tabs; export dialog/save/cancel/failure; paste target, elevation,
  blocked chord; clear; storage; OCR success/refusal/worker failure; dispose during shutdown.
- Add a monotonic mutation generation. A queued read captures it; on completion, a stale result is
  discarded (or returned with a stale marker the page ignores) instead of overwriting a newer list.
  Test the interleaving: list read in flight + delete + reply arrives after the delete.
- Give OCR and paste explicit cancellation/timeout paths and exactly one reply on every branch.
- Acceptance: the host suite runs in CI without a display or WebView2; the stale-read test fails on
  the current code and passes after the fix.

### E. Architecture and module hygiene — M / Medium

- Core must not import Interop. Define small Core interfaces for the clipboard reader/writer, foreground
  app, OCR and hotkey registration; implement them in Interop; wire them in the composition root.
  PasteInjector may keep consuming Core models. Remove the reverse dependency where practical.
- Replace the reflection-based hotkey rebind with an internal App method or a hotkey service
  interface; add a test that a rebind failure restores the previous binding.
- Split modules by feature, not layer: the page shell/list/editor/settings; the stylesheet into tokens,
  rows, dialogs and editor; the store into items/tabs/migrations/compaction; the bridge into
  actions/queries/settings. Enforce the 400-line budget.
- One home for duplicated logic: CSV/TSV serialization (export and grid), Excel style/table parsing
  (list and editor), format-name tables, image hash/dedupe, tag classification. Delete dead code and
  annotate every intentional empty catch with its reason.
- Acceptance: no Core→Interop import; no reflection on private app members; the line budget passes; a
  12-line duplication scan is clean or documented.

### F. Backup, restore, retention and corruption — M / Medium; before encryption

- Add `VACUUM INTO`-based backups: a manual "Back up now", a pre-migration backup, a pre-restore
  safety backup, and a policy to keep the last N with timestamps. Validate with an integrity check and
  a row/blob digest before declaring success. Restore creates a safety copy, verifies, swaps and
  reloads the page.
- Export-all: a readable archive (JSON + text/HTML per clip, images as PNG, file lists as paths) with a
  manifest and version; no secrets beyond the clip content the user chose to export.
- Corruption: keep the damaged file, offer the latest verified backup, and name what happened. Never
  silently start an empty history when a backup exists.
- Enforce the storage ceiling (or explicitly change it to advisory in the guide): evict oldest
  unpinned clips, never pinned/tab clips, and raise a once-per-run notice. A capture must not be
  refused by the advisory limit.
- Decide tab-delete undo vs a confirm that offers "keep clips"; document the choice.
- Acceptance: backup → restore round-trip is lossless; a tampered/corrupt backup is refused without
  touching live data; a storage-full run evicts and notifies; migration has a verified backup.

### G. Clipboard fidelity and the live matrix — M / Medium

- Record unnamed registered formats: check `GlobalSize` before reading, and either store or add a
  generic "an unnamed clipboard format" notice so nothing is silently lost. Keep the named standard
  set (SYLK/DIF/TIFF/OEM/pen/RIFF/WAVE), the OLE-plumbing skip and the byte budget.
- Capture rich-only clips: when text is empty but HTML/RTF exists, derive searchable text and store the
  rich body instead of skipping the copy.
- Images: one payload (image + thumb), DIB conversion on a worker, CF_DIBV5/ICC decision documented.
- Run and record the live matrix: Excel→Excel columns/rows, Word RTF, Chrome HTML, Paint/Photos,
  a real IME, 125/150 % DPI and a second monitor. Automate what can be automated; mark the rest as a
  manual release step with named evidence.
- Acceptance: the over-budget and unnamed-format paths produce truthful notices; a rich-only clipboard
  produces a row; the matrix evidence is attached to the release record.

### H. UX decisions and parity — S/M / Low–Medium

- Export: decide between an accessible format menu (remember last format) and the current quick-save;
  align the guide, checklist and tests with the decision.
- Delete: decide between a confirm and immediate delete with an Undo action in the toast; keep the
  range behaviour coherent.
- Settings: auto-height up to the work area (remove the 150–290 px dead space), keep every section
  reachable at 430, and preserve the scroll cue.
- Toasts: queue with a cap of two at 430; never cover the selected row.
- Appearance: the theme cards must reflect a topbar toggle (or the toggle must be clearly session-only).
- Mock parity: share the real search/tag parser with the mock (or use golden fixtures), escape preview
  text, revoke blob URLs, and add tests that fail when mock and host diverge.
- Accessibility: axe-core on list, dialogs and editor; a real IME pass; focus order and labels.
- Acceptance: each decision is recorded in the guide/checklist; new e2e covers the chosen behaviour.

### I. Documentation, licence and privacy — S / Low

- Root README: what Clip is, install/uninstall, data location, Smart App Control guidance, portable
  vs installed, update policy, support.
- LICENCE/EULA (owner choice) and a privacy statement: local-only, no telemetry, what is stored
  (clip bodies, titles, paths, OCR text), encryption at rest, retention, backup, deletion, crash logs.
- Security notes: signing key custody, update integrity, threat model, SAC/ SmartScreen behaviour.
- One source for known limits; the release record is generated (A1); checklist rows cite artifacts.
- Acceptance: a new user can install, use, back up, uninstall and understand data handling from the
  docs alone.

### J. Diagnostics without telemetry — S / Low

- A user-initiated diagnostics export: versions (app, .NET, WebView2, Windows), process/DB statistics,
  configured limits with secrets removed, recent redacted logs. Never include clip bodies/titles/paths
  unless the user explicitly opts in to include a sample.
- Rotate/redact the crash log; no unbounded growth; no network.
- Acceptance: the export opens in a text editor, contains no clip content by default, and is enough to
  diagnose startup, DB, WebView2 and hotkey failures.

### Sizing and recommended order

| Order | Workstream | Size | Complexity / risk | Depends on |
|---:|---|---|---|---|
| 0 | Commit/review the parallel Excel/TextGrid work; re-run all gates | S | Low | — |
| 1 | A1 CI, versioning, generated release record | M | Medium | repo remote |
| 2 | D Host bridge seam, tests, stale-read protection | M | Medium | — |
| 3 | F Backup/restore/retention/corruption | M | Medium | — |
| 4 | B Encryption at rest + private capture | L | High | F |
| 5 | A2 Installer, public signing, updates | L | High | A1, certificate choice |
| 6 | C Scale/perf proof + UI-thread fixes | M | Medium | A1 harness |
| 7 | E Architecture/reflection/module splits | M | Medium | D |
| 8 | G Fidelity + live matrix | M | Medium | — |
| 9 | H UX decisions/parity/a11y | S/M | Low–Medium | product decisions |
| 10 | I Docs/licence/privacy | S | Low | A1, A2, B |
| 11 | J Diagnostics | S | Low | B |

Do not begin B before F: the backup is the safety net for the encryption migration. Do not buy the
certificate before A1 and the installer choice; signing is the last link in the distribution chain.

## Testing Decisions

### Seams (confirm these before implementation)

1. **Core seam (existing, highest for data):** xUnit against the real store/export/search files on a
   temporary SQLite database, as the current clear/update/export tests do. Extend it for encryption,
   migration, backup/restore, retention and search.
2. **Page seam (existing):** Playwright on the built single-file page with the mock host (`?mock=`),
   as the 61 current tests do. Extend for the chosen export/delete semantics, mock parity and axe.
3. **Host seam (new, highest possible for the bridge):** an in-memory transport plus fake clipboard/
   modal/show surfaces around the bridge's dispatch. Assert JSON replies and events without WebView2,
   a display, or the real clipboard. This is the one new seam worth adding.
4. **Artifact seam (new):** run publish → stamp → sign → verify → install → launch → uninstall on a
   clean VM/runner. Assert the stamp, signature, Desktop/Start-menu entries, Startup cleanup and data
   retention.
5. **Performance seam (new):** the synthetic-history harness with a JSON baseline and thresholds;
   nightly, not on every PR.
6. **Accessibility seam:** axe-core in the page suite plus a real IME manual pass.

Good tests assert external behaviour and the user-visible contract, one behaviour per test, with
literal expected values (no tautologies). No test should need the real clipboard, Office or a live
window unless it is tagged as the integration/manual suite. Prior art: the clear-history test (real
database + file-size assertion), the editor post-save race test, the keyboard contract spec, the
Excel round-trip spec, and the HTML fragment torture tests.

## Out of Scope

- Cloud sync, accounts, AI transformation, cross-device history, telemetry/analytics.
- Mobile/macOS clients, a shared multi-user history, a different UI framework, a product rename.
- Automating Office/IME in CI beyond a documented manual matrix (the integration suite may grow later).
- The parallel Excel/TextGrid feature itself: commit and review it first; it is not part of this spec.
- Buying the certificate, the EULA choice, pricing and store listing (owner decisions; this spec
  provides the hooks).
- Reworking the clipboard engine's core design; the spec only moves work off the UI thread and closes
  the fidelity gaps.

## Further Notes

- **Smart App Control lesson:** a Valid signature from a user-trusted local CA is still blocked; a
  signed DLL through the `dotnet` host is blocked too (`0x800711C7`). Do not build another local-CA
  workaround. SAC needs a public-reputation certificate, a signed installer, or SAC off on that PC.
  Keep this in the support docs.
- **Current baseline:** 0 warnings, 67 xUnit, 61 Playwright, typecheck clean; the published exe is
  unsigned and runs only because SAC is off on this PC. Re-run all gates after the parallel work is
  committed.
- **Data-safety rule:** every destructive migration ships behind a verified backup and a restore test.
- **Docs drift:** the release record, test counts, hashes and known limits must be generated, not
  hand-maintained. The buyer audit is the reference for the fixed defects; this spec covers what is
  left.
- **Agent conduct:** follow the project's AGENTS.md (small slices, disjoint files, no TODO/FIXME/stubs,
  no empty catch without a reason, 0-warning Release, evidence for every checklist row, never sign a
  visual row as a builder). Update the user guide in plain language with click-by-click acceptance.
- **Sizing:** S/M/L and complexity/risk are the contract; do not promise calendar durations. Report
  the slice, the gate output and the evidence for each item.
- **Risks to watch:** encryption key loss (document and test), signing-key custody, installer trust,
  update tampering, SQLCipher performance, UI-thread regressions, and stale docs.
