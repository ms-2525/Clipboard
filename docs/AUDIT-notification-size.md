# AUDIT — notification size setting vs actual toast (28 Dec 2026)

Scope: every path from the Settings notification controls to the native toast's rendered `Width`/`Height`:
`SettingsDialog.tsx` → `host.ts` / `settings.ts` → `ClipHost` settings + preview → `Config` → `NotificationWindow*.cs` → `Core\ToastLayout.cs` → `MonitorPlacement`.

## Findings fixed

| # | Finding | Fix |
|---|---|---|
| 1 | **Image toasts used 1.8× the configured maximums** (`ToastLayout.ImageScale`), e.g. default `420×160` could render up to `756×288` DIP while Settings said "Maximum width/height". | Image toasts now share the same caps: `ToastLayout.ImageBounds` reserves chrome inside `capH`; `ImageScale`/`ImageCaps` removed. |
| 2 | **Whole-pixel snapping could round above the cap** (e.g. width 250 at 125%: 312.5 → 313 px = 250.4 DIP). | `ToastLayout.Caps` floors each cap to whole physical pixels; `ToastLayout.SnapWithinCap` rounds content up but never past the cap. Both `ShowFor` and `ShowMessage` share `ResolveCaps`. |
| 3 | **Wrapped prose shrank below the max width** to its widest wrapped line (preview paragraph at width 420 rendered 406) while the copy promised it stretches to Maximum width. | In `Present`, wrapped text whose natural width exceeds the cap fills the cap; short text still content-fits (min 240 DIP). |
| 4 | **Image chrome reserve was 50 DIP** against a measured 40 DIP, wasting 10 DIP of allowed image height (stale 24px-button comment). | Reserve is 42 DIP (40 measured + 2 slack); image outer height lands within 2 DIP of the cap, never over. |
| 5 | **Settings Preview ignored the unsaved Position draft** (only width/height/duration/mainMonitorOnly were sent). | `NotificationPreviewDraft` is the single contract (`settings.ts`/`host.ts`), includes `position`; dialog sends it. |
| 6 | **Live tray "Notifications" toggle could be reverted by Save**: `getConfig` returned `enabled` but the dialog's open re-read only applied start-on-login/diagnostics. | The open re-read applies `notification.enabled` to the switch and its dirty baseline. Preview save/restore also restores `Enabled`. |
| 7 | **Dead `MaxLines` config field** survived in Config, Host and the page while toast lines were height-driven only. | Removed from `Config`, `ClipHost.Settings`, `ClipHost.SaveConfig`, `ClipHost` preview and `settings.ts`; old JSON keys are ignored by deserialization. |

## Verification

- **Layout harness** (`%TEMP%\opencode\toast-measure`, references the real `Clip.csproj` and `NotificationWindow`):
  widths `{240,420,900}` × heights `{60,100,160,400,700}` × `{short text, long preview paragraph, 10-row tab grid, 1600×1000 image, 800×1400 image, 200×100 image, plain message}` = **105 cases at 150% DPI (144 DPI, work area 1280×752 DIP)**.
  Result: **0 cases over the configured max, 0 clipped roots, 0 errors**. Long wrapped prose fills the set max width where it wraps (`420×160` → `420×156`), short text stays narrow (`240×54`), image toasts stay inside both caps (e.g. default cap `420×160` with a 1600×1000 image → `240×159.33`, height ≤ 160).
  The width is now measured from the natural (unwrapped) text width, so a single-line toast cannot inherit a narrow cached/wrapped width after the warm-up or a grid toast.
- **Startup hint** (`"Clip is running. Press Alt+V to open the list."`, after `WarmHidden()`, config `420×160`):
  natural width **250.67 DIP**, toast **251.33×54 DIP** at 150% DPI, body height **16.7 DIP** (one line). At Maximum width 240 it wraps to two lines because 250.67 > 240, which is the configured cap doing its job.
- **Unit tests:** `dotnet test tests\Clip.Tests -c Release` → **662 passed** (includes new `ToastLayoutTests` for `Caps`, `SnapWithinCap`, `ImageBounds` never exceeding caps and fractional-DPI rounding; first full run had an unrelated allocation-threshold flake in `ToastEchoTests.Signature_TextIsLengthAndHash...` with 6752 B; isolated rerun and full rerun both passed).
- **Build:** `dotnet build -c Release` → **0 warnings, 0 errors**.
- **Page:** `tsc --noEmit` → 0; `vite build` → built; Playwright e2e → **120 passed, 2 skipped** (2 perf tests skipped unless `PERF=1`).
- **Graph:** `code-review-graph build` → 185 files, 2439 nodes, 24254 edges.

## Not checked / limits

- Only 150% DPI was rendered live in this session; 100/125/175% sizing is pinned by pure `Caps`/`SnapWithinCap` tests, not a live WPF render.
- No fresh visual screenshot pass for the shrunk default image toast; the image toast is visually smaller than before (by design — it now matches the setting).
- Actual physical multi-monitor placement and 200% image sharpness were not re-run.
