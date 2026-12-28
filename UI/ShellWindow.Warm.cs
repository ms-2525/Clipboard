using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;
using Microsoft.Web.WebView2.Core;

namespace Clip.UI
{
    /// <summary>
    /// Warm startup, the hidden-time reset and low-memory timers, EndWarm, and the DEBUG show probe.
    /// </summary>
    public partial class ShellWindow
    {
#if DEBUG
        readonly string _timingPath = Environment.GetEnvironmentVariable("CLIP_V2_TIMING");
#endif
        bool _warming = true;
        /// <summary>WebView2 is built only on first demand (hotkey, tray, settings or plain paste), not at startup.</summary>
        bool _warmStarted;
        bool _showAfterWarm;
        bool _pendingPlainPaste;
        /// <summary>Who owned the foreground before the invisible warm window showed; EndWarm hands it back if the warm surface stole it.</summary>
        IntPtr _foregroundBeforeWarm;
        /// <summary>Last time the shell hid; a hidden-&gt;shown gap beyond <see cref="ResetIdleSeconds"/> resets the page to the 1st row.</summary>
        DateTime _lastHideUtc;
        const double ResetIdleSeconds = 5;
        /// <summary>
        /// Fires <see cref="ResetIdleSeconds"/> after a hide while the shell is still hidden, so the page is already on
        /// Inbox row 1 when it is shown again. Resetting at show time painted the old tab first, then jumped.
        /// </summary>
        DispatcherTimer _resetWhileHidden;
        bool _resetSentWhileHidden;

        /// <summary>Called on every hide: arms the hidden-time reset.</summary>
        void ArmHiddenReset()
        {
            _resetSentWhileHidden = false;
            if (_resetWhileHidden == null)
            {
                _resetWhileHidden = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ResetIdleSeconds) };
                _resetWhileHidden.Tick += (s, e) =>
                {
                    _resetWhileHidden.Stop();
                    if (_shown || _warming || !_pageReady) return;
                    _resetSentWhileHidden = true;
                    DiagLog.Write("shell", $"hidden {ResetIdleSeconds:0} s: reset to Inbox sent while hidden");
                    Emit("reset", new { });
                };
            }
            _resetWhileHidden.Stop();
            _resetWhileHidden.Start();
            ArmLowMemory();
        }

        // A tray app is hidden almost all day: after a minute hidden the browser drops its caches and graphics
        // memory (WebView2's documented "Low" target), and goes back to "Normal" on the next open.
        const double LowMemoryAfterSeconds = 60;
        DispatcherTimer _lowMemoryWhileHidden;

        void ArmLowMemory()
        {
            if (_lowMemoryWhileHidden == null)
            {
                _lowMemoryWhileHidden = new DispatcherTimer { Interval = TimeSpan.FromSeconds(LowMemoryAfterSeconds) };
                _lowMemoryWhileHidden.Tick += (s, e) =>
                {
                    _lowMemoryWhileHidden.Stop();
                    if (_shown || _warming || Web.CoreWebView2 == null) return;
                    // No forced compacting GC here: it blocked the UI dispatcher (up to 247 ms in the log);
                    // the runtime reclaims the large-object heap on its own once the browser lets go.
                    long workingSet = Environment.WorkingSet;
                    int webProcess = (int)Web.CoreWebView2.BrowserProcessId;
                    using (DiagLog.Step("shell", "low memory: browser target set to low", 0))
                        Web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    DiagLog.Write("shell", $"hidden {LowMemoryAfterSeconds:0} s: .NET heap {GC.GetTotalMemory(false) >> 20} MB, " +
                        $"working set {workingSet >> 20} MB, browser {BrowserWorkingSet(webProcess)}");
                };
            }
            _lowMemoryWhileHidden.Stop();
            _lowMemoryWhileHidden.Start();
        }

        void RestoreNormalMemory()
        {
            _lowMemoryWhileHidden?.Stop();
            var web = Web.CoreWebView2;
            if (web != null && web.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Normal)
            {
                using (DiagLog.Step("shell", "browser memory target back to normal", 30))
                    web.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                // Reading another process's counters took 28-60 ms on the UI thread under load; log it off the show path.
                int pid = (int)web.BrowserProcessId;
                _ = Task.Run(() => DiagLog.Write("shell", $"browser working set {BrowserWorkingSet(pid)} while the window was hidden"));
            }
        }

        /// <summary>The browser is its own process. Clip's working set does not include it.</summary>
        static string BrowserWorkingSet(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return (process.WorkingSet64 >> 20) + " MB";
            }
            catch (ArgumentException) { return "gone"; } // the browser process exited between the id and the read
            catch (InvalidOperationException) { return "gone"; } // same, raced with exit
        }

        /// <summary>
        /// The transparent, taskbar-less warm surface is created on first demand (ShowShell/Warm()), never at startup,
        /// so the WebView2 and the page are built once when the user first asks for the shell;
        /// <see cref="EndWarm"/> hides it again after the first painted frame. A demand show never reloads.
        /// </summary>
        public void Warm()
        {
            if (_warmStarted || _closed) return;
            _warmStarted = true;
            _desiredWidth = Width;
            _desiredHeight = Height;
            ShowActivated = false;
            ShowInTaskbar = false;
            Opacity = 0;
            // Park offscreen BEFORE the first Show: a hosted HWND ignores Opacity, so the surface is built
            // where the user cannot see it. The real per-monitor position is chosen on each demand show.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            _foregroundBeforeWarm = NativeMethods.GetForegroundWindow();
            Show();
        }

        /// <summary>Hides the transparent warm window and restores the real show settings. Runs once.
        /// The shell stays out of the taskbar and Alt+Tab like the old popup (tool window).</summary>
        void EndWarm()
        {
            if (!_warming || _closed) return;
            // The warm window is invisible and was never demanded: raw-hide it while still in the warm state
            // (HideShell uses that state to run), then restore the real show settings.
            IntPtr before = _foregroundBeforeWarm;
            _foregroundBeforeWarm = IntPtr.Zero;
            HideShell();
            _warming = false;
            Opacity = 1;
            ShowActivated = true;
            if (before != IntPtr.Zero && before != _shellHwnd &&
                NativeMethods.GetForegroundWindow() == _shellHwnd && NativeMethods.IsWindow(before))
                ForegroundApp.TryActivate(before);
            if (_showAfterWarm)
            {
                _showAfterWarm = false;
                ShowShell();
            }
            if (_pendingPlainPaste)
            {
                _pendingPlainPaste = false;
                if (_pageReady) _host?.PasteLatestPlain();
                else _notify?.Invoke("Nothing was pasted: Clip could not start its window.");
            }
        }

        async Task<double> FirstFrameAsync()
        {
            var watch = Stopwatch.StartNew();
            await Web.CoreWebView2.ExecuteScriptAsync("new Promise(r => requestAnimationFrame(() => r(1)))");
            return watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// Dev-only acceptance probe: with CLIP_V2_TIMING=&lt;file&gt; set it opens and hides the warm shell 20
        /// times and writes each real Show()→first-frame time. DEBUG only; absent from a Release build.
        /// </summary>
#if DEBUG
        async Task RunShowProbeAsync()
        {
            var lines = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                var watch = Stopwatch.StartNew();
                ShowShell();
                await FirstFrameAsync();
                HideShell();
                lines.Add($"{watch.Elapsed.TotalMilliseconds:0.0}");
                await Task.Delay(150);
            }
            File.WriteAllLines(_timingPath, lines);
        }
#endif
    }
}
