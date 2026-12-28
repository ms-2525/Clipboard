using System;
using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;

namespace Clip.UI
{
    public partial class NotificationWindow
    {
        /// <summary>Replaces a live toast off screen: cloak before content or position changes, then reveal whole.</summary>
        void CloakForBuild()
        {
            StopHoverPoll();
            if (!_onScreen) return;
            if (!_dwmCloakOk || !WindowChrome.SetCloaked(this, true))
            {
                _dwmCloakOk = false;
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(hwnd, SwHide);
                    _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                }
                DiagLog.Write("toast", $"cloak unavailable for {_showLabel}: raw-hidden before rebuild");
            }
            else
            {
                _rawHidden = false;
            }
            _onScreen = false;
        }

        /// <summary>
        /// WPF only renders a window it considers visible. Normally the warm HWND stays WS_VISIBLE and DWM
        /// cloaked so its render target never stops; only a DWM-less fallback raw-hides it.
        /// </summary>
        void EnsureHiddenRenderable()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (IsVisible && hwnd != IntPtr.Zero)
            {
                if (_onScreen) return;
                if (_rawHidden)
                {
                    // Try to restore the cloaked WS_VISIBLE idle state so the rebuilt frame renders hidden;
                    // if DWM still refuses, stay raw-hidden and let RevealToast raw-show and verify.
                    if (WindowChrome.SetCloaked(this, true))
                    {
                        NativeMethods.ShowWindow(hwnd, SwShowNoActivate);
                        _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                        _dwmCloakOk = !_rawHidden;
                    }
                    else
                    {
                        _dwmCloakOk = false;
                    }
                    return;
                }
                if (!_dwmCloakOk || !WindowChrome.SetCloaked(this, true))
                {
                    _dwmCloakOk = false;
                    NativeMethods.ShowWindow(hwnd, SwHide);
                    _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                    DiagLog.Write("toast", $"cloak unavailable for {_showLabel}: raw-hidden before render");
                }
                return;
            }
            double opacity = Opacity;
            try
            {
                Opacity = 0.004;
                Show();
                hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    if (_dwmCloakOk && WindowChrome.SetCloaked(this, true))
                    {
                        _rawHidden = false;
                    }
                    else
                    {
                        _dwmCloakOk = false;
                        NativeMethods.ShowWindow(hwnd, SwHide);
                        _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                    }
                }
            }
            finally
            {
                // A failed Show must not leave the reused toast stuck at 0.4 % alpha.
                Opacity = opacity;
            }
        }

        /// <summary>
        /// Reveals the cloaked HWND after two render ticks, or after a bounded 80 ms cap if rendering stalls:
        /// a toast must never wait for some unrelated action to wake the render loop. The dismiss clock
        /// starts only when the window is actually uncloaked.
        /// </summary>
        void WaitForRenderThenShow(int generation, long started, int durationMs)
        {
            int frames = 0;
            bool finished = false;
            DispatcherTimer fallback = null;
            EventHandler onRendering = null;
            void Finish()
            {
                if (finished) return;
                finished = true;
                CompositionTarget.Rendering -= onRendering;
                fallback?.Stop();
                if (generation != _generation) return;
                // Loaded runs after Render priority has drained, so the frame is committed before uncloaking.
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    new Action(() => RevealToast(generation, started, durationMs)));
            }
            onRendering = (s, e) =>
            {
                if (generation != _generation) { Finish(); return; }
                if (++frames < 2) return;
                Finish();
            };
            CompositionTarget.Rendering += onRendering;
            fallback = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(80) };
            fallback.Tick += (s, e) =>
            {
                fallback.Stop();
                Finish();
            };
            fallback.Start();
        }

        void RevealToast(int generation, long started, int durationMs)
        {
            if (generation != _generation) return;
            try
            {
                if (ToastEcho.IsStale(DiagLog.Ms(started))) { DropStale("before showing"); return; }
                var hwnd = new WindowInteropHelper(this).Handle;
                bool revealed = false;
                string failReason = hwnd == IntPtr.Zero ? "no hwnd" : null;
                using (DiagLog.Step("toast", "reveal window", 30))
                {
                    if (hwnd != IntPtr.Zero)
                    {
                        if (_dwmCloakOk)
                        {
                            // A cloaked HWND stays Win32-visible, so a failed uncloak never counts as revealed.
                            if (WindowChrome.SetCloaked(this, false))
                            {
                                _rawHidden = false;
                                revealed = NativeMethods.IsWindowVisible(hwnd);
                                if (!revealed) failReason = "window not visible";
                            }
                            else
                            {
                                failReason = "dwm uncloak failed";
                            }
                        }
                        else
                        {
                            // A failed cloak call may have left an earlier cloak in place; lift it before trusting visibility.
                            if (!WindowChrome.SetCloaked(this, false))
                            {
                                failReason = "dwm uncloak failed";
                            }
                            else
                            {
                                // ShowWindow's bool is previous visibility (false for our hidden window), not success; verify state below.
                                NativeMethods.ShowWindow(hwnd, SwShowNoActivate);
                                _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                                revealed = !_rawHidden;
                                if (!revealed) failReason = "window not visible";
                            }
                        }
                        // Keep the toast in the top band without activating it or touching its size/position.
                        if (revealed) WindowChrome.Raise(this);
                    }
                }
                if (generation != _generation)
                {
                    DiagLog.Write("toast", $"dropped stale {_showLabel} after reveal (generation changed)");
                    HideAndReset();
                    return;
                }
                if (!revealed)
                {
                    DiagLog.Write("toast", $"could not reveal {_showLabel}: {failReason ?? "window not visible"}");
                    DismissNow();
                    return;
                }
                if (ToastEcho.IsStale(DiagLog.Ms(started))) { DropStale("after showing"); return; }
                if (!ArmDismiss(generation, durationMs))
                {
                    DiagLog.Write("toast", $"could not arm dismiss for {_showLabel}: hiding");
                    HideAndReset();
                    return;
                }
                _onScreen = true;
                StartHoverPoll(generation);
                DiagLog.Write("toast", $"{_showLabel} on screen after {DiagLog.Ms(started)} ms");
            }
            catch (Exception ex)
            {
                AbortBuild(ex);
            }
        }

        /// <summary>
        /// Pays the process-wide first-show cost once, on this small window and off screen: the WPF
        /// render thread + D3D device are created when the first window is composited, which cost the
        /// popup ~430 ms on its first Alt+V. Invisible (0.4 % alpha) and never activated.
        /// </summary>
        public void WarmHidden()
        {
            if (IsVisible) return;
            long started = Stopwatch.GetTimestamp();
            double opacity = Opacity;
            try
            {
                Opacity = 0.004;
                Left = -32000;
                Top = -32000;
                Width = _cfg.Notification.Width;
                Height = _cfg.Notification.Height;
                WarmText();
                Show();
                UpdateLayout();
            }
            catch (Exception ex)
            {
                // Warm-up only pays the first-show cost; a failure must be logged, never crash startup.
                DiagLog.Write("toast", $"warm hidden failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                // Raw-hide, not WPF Hide: the window stays WPF-visible so its frames keep composing while
                // hidden, which is what lets Present put a rendered toast on screen in one step.
                try { HideAndReset(); }
                catch (Exception ex)
                {
                    DiagLog.Write("toast", $"warm hidden hide failed: {ex.GetType().Name}: {ex.Message}");
                    try
                    {
                        var hwnd = new WindowInteropHelper(this).Handle;
                        if (hwnd != IntPtr.Zero)
                        {
                            _dwmCloakOk = false;
                            NativeMethods.ShowWindow(hwnd, SwHide);
                            _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
                        }
                    }
                    catch (Exception hideEx)
                    {
                        DiagLog.Write("toast", $"warm hidden fallback hide failed: {hideEx.GetType().Name}: {hideEx.Message}");
                    }
                }
                try { Opacity = opacity; }
                catch (Exception ex)
                {
                    DiagLog.Write("toast", $"warm hidden opacity restore failed: {ex.GetType().Name}: {ex.Message}");
                }
                DiagLog.Write("toast", $"warm hidden in {DiagLog.Ms(started)} ms");
            }
        }
    }
}
