# AUDIT — toast reliability (28 Dec 2026)

Scope: the capture-to-toast path, shell warm-up/show flow, monitor placement, echo/stale
suppression, and the P1/P2/P3 reliability pass through the post-audit fixes. This document records
the final architecture and truthful evidence; unexercised paths are listed under limits.

## Final architecture and fixes

- **DWM cloak + bounded reveal:** the idle toast stays `WS_VISIBLE` and DWM-cloaked
  (`WindowChrome.SetCloaked`) so WPF keeps composing (`_dwmCloakOk`); raw `ShowWindow(SW_HIDE/
  SW_SHOWNOACTIVATE)` is only the fallback when cloak is unavailable. Reveal waits for two
  `CompositionTarget.Rendering` ticks or a bounded 80 ms fallback, reveals at `Loaded` priority,
  verifies `IsWindowVisible`, and logs "on screen" only after success. A DWM uncloak failure is
  never counted as revealed; raw-hidden state (`_rawHidden`) is tracked and recovered or dismissed.
- **Dedicated STA toast thread:** `UI\ToastThread.cs` owns the toast window and its own
  `Dispatcher` on a dedicated STA thread, builds its own theme dictionaries/resources on that
  thread, snapshots notification settings and item fields per call, runs `WarmHidden` as its first
  dispatcher operation ahead of queued work, processes calls FIFO, drops toasts that waited stale in
  the queue (`ToastEcho.IsStale`), rechecks live `Notification.Enabled` before presenting, isolates
  operation exceptions, swaps theme live (`SetTheme`), and shuts down with a bounded 1500 ms join.
- **Direct capture-thread toast dispatch:** `Captured`/`Skipped`/`Partial` handlers in `App.V2.cs`
  invoke `ToastThread.ShowFor`/`ShowMessage` directly from the capture thread — there is no main
  UI dispatcher hop for toasts. Only page notifications still marshal to the UI dispatcher at
  `Background` priority.
- **Failure safety/stale/timer/generation:** failed builds dismiss (`AbortBuild` -> `DismissNow`)
  instead of leaving an untimed card; stale checks drop late work at each presentation stage;
  generation bumps (`_generation`) invalidate pending reveals/ticks; stale dismiss ticks stop;
  hover pause/resume controls the dismiss timer; display/DPI change (`WM_DISPLAYCHANGE`/
  `WM_DPICHANGED`) dismisses the visible toast cleanly (`ClampToDisplay` -> `DismissNow`) and logs
  why instead of re-placing stale content.
- **ToastEcho policy:** monotonic `Stopwatch` timestamps; echo window tied to configured toast
  duration; text/message signatures use length + content hash with `ClipboardItem.TextHash`
  precomputed on the capture thread; images use SHA-256 `ImageHash` with no byte-length fallback
  (unknown image gets a unique token). Toast work never copies/parses a multi-MB body.
- **Image republish policy:** deduped image rows set `ClipboardItem.Republished` so their toast
  bypasses echo and still appears; republished text/rich clips stay silent. OCR is enqueued only
  for a newly inserted image row, never on a dedupe hit/republish.
- **Notifications-enabled policy:** capture/message toasts honour `Notification.Enabled` (checked
  on the capture side and rechecked on the toast thread). Documented exceptions use `force: true`:
  Settings Preview (an explicit preview of the real toast) and hidden-shell paste-failure critical
  feedback.
- **Monitor placement:** physical-pixel monitor descriptors include DPI and device name; the
  source monitor is captured at copy change/start of `Capture()` before the clipboard read and
  stored as a snapshot on the item; placement resolves the snapshot live (`MonitorPlacement.Resolve`)
  with fallback, moves the HWND to the target monitor before writing DIP geometry (two-phase
  move-then-DIP), and applies a safe work-area clamp.
- **System state and hover:** `SHQueryUserNotificationState` suppresses new toasts in QUNS states
  1–4; hit-test stays click-through except the close button; a 120 ms hover poll pauses
  auto-dismiss while the cursor is over the toast and resumes a full duration when it leaves
  (CopyQ style).
- **Lazy shell WebView2:** startup has no `_shell.Warm()` / `_shell?.Warm()` call (`App.xaml.cs` and
  `App.V2.cs` checked). The transparent taskbar-less surface is created on first demand
  (`ShellWindow.ShowShell`/`Warm()`, hotkey/tray/settings/plain paste), with `_warmStarted`/
  `_closed` guards; `EndWarm` raw-hides it and restores real show settings. The stale "created at
  startup" comment was corrected.
- **File splits:** `App.V2.cs`, `App.Tray.cs`, `App.Preview.cs`, `App.Lifecycle.cs`;
  `Core\CaptureService.cs`, `Core\CaptureService.Capture.cs`, `Core\CaptureService.Save.cs`;
  `UI\NotificationWindow.xaml.cs`, `UI\NotificationWindow.Present.cs`,
  `UI\NotificationWindow.Reveal.cs`, `UI\NotificationWindow.Dismiss.cs`,
  `UI\NotificationWindow.Text.cs`; `UI\ToastThread.cs`; `UI\ShellWindow.Web.cs`,
  `UI\ShellWindow.Warm.cs`, `UI\ShellWindow.Events.cs`.

## Verification evidence

- **Build (after audit fixes):** `dotnet build -c Release` → 0 errors, 0 warnings.
- **Unit tests (current):** 839/839 passing after the audit fixes.
- **Final proof (after G1/G2/G3 fixes):**
  - Final build: `dotnet build -c Release` → 0 warnings, 0 errors; tests 839/839 passed;
    `build-release.cmd` exit 0, publish succeeded for `dist` and `dist-fd`, embedded page build
    1798454035483.
  - Final `dist\Clip.exe`: 85,379,575 bytes, timestamp 2026-12-28 16:04:27 (+05:30), SHA256
    `D1E9E5F8E717BF129689574E370F712754D1B3B2E2F69EF77B2DE0FD7EE76801`.
  - No startup `Warm()` call in any `App*.cs` (comment-only mentions).
  - Isolated fresh launch (`--data %TEMP%\opencode\clip-live-proof4`): lazy startup confirmed, zero
    `[shell] webview environment ready` / `webview controller ready` / `[page]` lines at startup;
    toast `warm hidden in 343 ms`; startup hint `message on screen after 81 ms`; startup
    `[FREEZE]` 478 ms on main UI thread native message loop (not WebView2); no crash.log.
  - Capture timings: text toast queued→on screen **47 ms**, image **46 ms**, identical image
    republish toast **29 ms** (still toast, not silent); stored copy-to-saved 28–209 ms; duplicate
    non-image self-refresh still silent.
  - First-demand open via second-launch signal: only then `webview environment ready in 93 ms`,
    `show took 176 ms`, `webview controller ready in 657 ms`, page bridge init 295 ms / painted
    78 ms, window visible `title='Clip' rect=190,26,1090,726`. Hotkey-open path and hover were not
    re-tested in this final run (hover pause/resume was proven in the prior live-proof run).
  - Normal profile relaunch: PID 45896 running `dist\Clip.exe`, `[app] start ... maxItems 500`,
    startup hint on screen 104 ms, zero webview/page/shell lines at startup, user data untouched,
    pre-existing crash.log old/unmodified.
  - Prior live-proof artifacts (`%TEMP%\opencode\clip-live-proof-live-text-1.png`,
    `clip-live-proof-live-image-2.png`, `clip-live-proof-hover-held.png`) remain the screenshot and
    hover evidence referenced above.

## Remaining known limits

- Capture debounce floor is still 100 ms.
- System-state (QUNS 1–4) suppression was not force-tested in a live session.
- Mixed-DPI / multi-monitor placement was not hardware-tested (only same-DPI live proof).
- Behaviour under heavy machine load/memory pressure was not stress-tested.
- Startup main-UI-thread native message-loop block of ~478–513 ms still logs `[FREEZE]` (not
  WebView2; lazy startup, shell is not warmed at startup).
- Hotkey-open path and hover were not re-tested in the final proof run (hover pause/resume was
  proven in the prior live-proof run).
- Settings Preview while Notifications is off (the `force: true` preview exception) still needs
  manual exercise.
- No blanket "all notifications" claim is made: notification-off behaviour has the two documented
  `force: true` exceptions above (Settings Preview and hidden-shell paste-failure critical
  feedback).
- Final proof ran on a machine under concurrent load (other agents/tests), so timings reflect that
  environment.
