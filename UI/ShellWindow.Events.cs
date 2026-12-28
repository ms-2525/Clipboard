using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Clip.Core;
using Clip.Host;
using Clip.Interop;
using Microsoft.Web.WebView2.Core;

namespace Clip.UI
{
    /// <summary>
    /// The shell as a real tray app: warm creation, demand show/hide, the process-close guard and the
    /// host→page events. Window chrome, the bridge host and paste plumbing stay in ShellWindow.xaml.cs.
    /// </summary>
    public partial class ShellWindow
    {
        bool _pageReady;
        bool _pendingSettingsClick;
        bool _allowClose;
        /// <summary>True while ShowShell activates: a transient Deactivated during Show must not hide the popup.</summary>
        bool _showing;
        // The window's designed DIP size, captured from XAML before any per-monitor clamp overwrites Width/Height.
        double _desiredWidth;
        double _desiredHeight;
        readonly List<string> _hotkeyFailures = new List<string>();

        internal void Toggle()
        {
            DiagLog.Write("shell", $"open hotkey/tray: {(_shown && !_warming ? "close" : "open")}");
            // While warming, the window is already "visible" at zero opacity: hiding it would look like a
            // dead hotkey. A demand show always ends the warm state first.
            if (_warming) { ShowShell(); return; }
            if (_shown) HideShell();
            else ShowShell();
        }

        internal void ShowShell() => ShowShell(allowReset: true);

        /// <summary>Global Ctrl+Shift+V: paste the newest row as plain text, never showing the shell.</summary>
        internal void PasteLatestPlain()
        {
            if (_pageReady) { _host?.PasteLatestPlain(); return; }
            _pendingPlainPaste = true;
            Warm();
        }

        void ShowShell(bool allowReset = true)
        {
            _showing = true;
            try
            {
                ShowShellCore(allowReset);
            }
            finally
            {
                _showing = false;
            }
        }

        void ShowShellCore(bool allowReset)
        {
            using var step = DiagLog.Step("shell", "show", 0);
            long shown = Stopwatch.GetTimestamp();
            // Only a real hidden->shown transition can reset; re-showing while already
            // visible must keep the list exactly where it is.
            // A parked warm window reports visible while sitting offscreen: a demand show
            // during warming is a real hidden->shown transition, not a no-op.
            bool wasHidden = !_shown || _warming;
            using (DiagLog.Step("shell", "show: restore memory", 30)) RestoreNormalMemory();
            if (_warming)
            {
                // First demand starts WebView2 offscreen; EndWarm opens the shell once the first frame lands.
                if (!_warmStarted) Warm();
                _showAfterWarm = true;
                return;
            }
            // Warm() turned activation off; a later Show() would inherit that and never take the keyboard.
            ShowActivated = true;
            // A fresh open lands centered on the monitor of the window the user is working in — not the
            // monitor the cursor happens to be on, and never straddling two DIP scales. Placed while hidden
            // so no frame flashes at the previous position.
            if (wasHidden) using (DiagLog.Step("shell", "show: place", 30)) PlaceOnActiveMonitor();
            if (wasHidden) using (DiagLog.Step("shell", "show: show window", 30)) ShowShellNative();
            // Show() already activates when Windows allows it; an extra Activate() only duplicated that call.
            // ForegroundApp.Force is refused while another app owns the foreground, and the page then never
            // sees a key. The explicit attach is what makes the first arrow, letter or Enter land. One
            // immediate second try: a first attach that races the old app's own activation is the miss that
            // left the first keys going to the old app.
            bool owned;
            using (DiagLog.Step("shell", "show: take foreground", 30)) owned = ForegroundApp.Force(_shellHwnd) || ForegroundApp.Force(_shellHwnd);
            // A window activation does not hand the keyboard to the WebView; without this, the page's
            // key matrix (Enter to paste, typing to search) is dead until the user clicks inside.
            // WPF restores the last focused control on some activations, so skip the cross-process call
            // only when WebView2 already reports keyboard focus itself.
            using (DiagLog.Step("shell", "show: web focus", 30)) { if (!Web.IsKeyboardFocused) Web.Focus(); }
            DiagLog.Write("shell", $"keyboard owned={owned} {DiagLog.Ms(shown)} ms after the show began");

            // A slow reopen lands back on the 1st row. The shell times this, not the page:
            // hiding the window does not reliably blur the page, so DOM focus timing misses hides.
            _resetWhileHidden?.Stop();
            // Fallback only: the hidden-time timer normally did this already, before the window was shown.
            if (allowReset && wasHidden && _pageReady && !_resetSentWhileHidden && _lastHideUtc != default &&
                (DateTime.UtcNow - _lastHideUtc).TotalSeconds > ResetIdleSeconds)
            {
                DiagLog.Write("shell", $"reopen after {(DateTime.UtcNow - _lastHideUtc).TotalSeconds:0.0} s hidden: reset to Inbox sent");
                Emit("reset", new { });
            }

            // Every open path lands here, so the advisory storage check has one home. The page shows the
            // dialog once per run; while it is ignored this only re-emits an event the page already muted.
            long storage = DbBytes(_dbPath);
            if (storage > _cfg.MaxStorageBytes) NotifyStorage(storage, _cfg.MaxStorageBytes);
        }

        /// <summary>clip.db only; 0 when the file cannot be read, because the notice is advisory.</summary>
        static long DbBytes(string dbPath) => ClipHost.DbBytes(dbPath);

        /// <summary>Tray Settings: the page owns that surface and has no route yet, so its own button is clicked.</summary>
        internal void ShowForSettings()
        {
            // An explicit jump to Settings must not reset the list underneath it.
            ShowShell(allowReset: false);
            if (_pageReady && Web.CoreWebView2 != null) RunSettingsClick();
            else _pendingSettingsClick = true; // warm-up still loading: click once the page is ready
        }

        void RunSettingsClick()
        {
            if (_closed || !_pageReady) return;
            try
            {
                var task = Web.CoreWebView2?.ExecuteScriptAsync(
                    "document.querySelector('button[aria-label=\"Settings\"]')?.click()");
                if (task != null)
                    _ = task.ContinueWith(t => DiagLog.Write("shell", "settings click script FAILED: " + t.Exception?.GetBaseException().Message),
                        TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex) { DiagLog.Write("shell", "settings click script FAILED: " + ex.Message); }
        }

        /// <summary>
        /// Centers the shell on the active window's monitor at that monitor's own DPI. Runs before Show so
        /// the two-phase move-then-DIP placement in <see cref="MonitorPlacement"/> never flashes a frame.
        /// </summary>
        void PlaceOnActiveMonitor()
        {
            double width = _desiredWidth > 0 ? _desiredWidth : Width;
            double height = _desiredHeight > 0 ? _desiredHeight : Height;
            MonitorPlacement.CenterOnActiveMonitor(this, width, height);
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (_allowClose) return;
            e.Cancel = true; // the shell hides; only the tray's Exit ends the process
            HideShell();
        }

        internal void AllowClose() => _allowClose = true;

        // ---- bridge events ---------------------------------------------------

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        /// <summary>The page's live "captured" feed; the DTO is read back exactly like a list row.</summary>
        public void NotifyCaptured(ClipboardItem item) => _host?.EmitCaptured(item);

        public void NotifySkipped(string reason) => Emit("skipped", new { reason });

        /// <summary>
        /// Advisory only: clip.db (+ WAL) crossed <see cref="Config.MaxStorageBytes"/>. The page asks once
        /// per run; capture keeps saving regardless, so no copy is ever lost to the limit.
        /// </summary>
        public void NotifyStorage(long bytes, long limit) => Emit("storage", new { bytes, limit });

        public void NotifyHotkeyFailed(string combo)
        {
            _hotkeyFailures.Add(combo);
            if (_pageReady) Emit("hotkeyFailed", new { combo });
        }

        internal void ClearHotkeyFailures() => _hotkeyFailures.Clear();

        public void NotifyThemeChanged(string theme)
        {
            RefreshWebBackground();
            Emit("themeChanged", new { theme });
        }

        void Emit(string name, object data)
        {
            string json = "{\"event\":" + JsonSerializer.Serialize(name, Json) +
                          ",\"data\":" + JsonSerializer.Serialize(data, Json) + "}";
            try { Web.CoreWebView2?.PostWebMessageAsJson(json); }
            catch (InvalidOperationException)
            {
                // The browser is shutting down; an event with no reader is not worth a crash.
            }
        }

        void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_closed) return;
            if (!e.IsSuccess)
            {
                // A failed main-frame navigation shows Chromium's error page, not our UI: never mark it ready
                // or claim the startup hint is fine; show the same notice as a startup failure.
                DiagLog.Write("shell", $"navigation failed: {e.WebErrorStatus}");
                LoadFailed = true;
                Notice.Text = StartFailureNotice;
                Notice.Visibility = Visibility.Visible;
                EndWarm();
                return;
            }
            _ = OnPageLoadedAsync();
        }

        bool _browserWatched;

        async Task OnPageLoadedAsync()
        {
            if (_closed) return;
            _pageReady = true;
            if (_pendingSettingsClick)
            {
                _pendingSettingsClick = false;
                RunSettingsClick();
            }
            // Diagnostics: freeze lines say whether the browser's window still pumps, and a browser crash is logged.
            var web = Web.CoreWebView2;
            if (web != null)
            {
                FreezeProbe.WatchBrowser(_shellHwnd, (int)web.BrowserProcessId);
                if (!_browserWatched)
                {
                    _browserWatched = true;
                    web.ProcessFailed += (s, a) => DiagLog.Write("webview",
                        $"process failed: {a.ProcessFailedKind}, reason {a.Reason}, exit code {a.ExitCode}, {a.ProcessDescription}");
                }
            }
            // A failed hotkey is still true after a reload, so a fresh page is told again instead of losing it.
            foreach (var combo in _hotkeyFailures) Emit("hotkeyFailed", new { combo });
            if (!_warming) return;

            // A page that never paints a frame must not hold the warm window invisible forever.
            try { await FirstFrameAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception) { } // the runtime can disappear mid-load or the frame can stall; the surface still ends
            if (_closed) return;
            EndWarm();
#if DEBUG
            if (!string.IsNullOrEmpty(_timingPath)) await RunShowProbeAsync();
#endif
        }
    }
}
