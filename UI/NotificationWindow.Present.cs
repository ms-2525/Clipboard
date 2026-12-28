using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using Clip.Core;
using Clip.Interop;

namespace Clip.UI
{
    public partial class NotificationWindow
    {
        /// <summary>Stops the old toast's clock and cloaks it before the reused window is mutated.</summary>
        void BeginBuild(string label)
        {
            if (_onScreen) DiagLog.Write("toast", $"superseding visible toast {_showLabel} with {label}");
            _showLabel = label;
            _timer.Stop();
            CloakForBuild();
        }

        /// <summary>Drops a failed build; never leaves the toast visible with no dismiss timer.</summary>
        void AbortBuild(Exception ex)
        {
            DiagLog.Write("toast", $"build failed for {_showLabel}: {ex.GetType().Name}: {ex.Message}");
            DismissNow();
        }

        /// <summary>Drops a stale build cleanly (timer stopped, toast cloaked) and logs what was dropped.</summary>
        void DropStale(string when)
        {
            DiagLog.Write("toast", $"dropped stale {_showLabel} {when}");
            DismissNow();
        }

        /// <summary>Present only if ShowFor's formatting stayed inside the stale window; drop a frozen half-built toast.</summary>
        bool PresentIfFresh(long started, MonitorPlacement.Monitor target, double capW, double capH)
        {
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DropStale("mid-build"); return false; }
            return Present(started, target, capW, capH);
        }

        /// <summary>
        /// True when an identical toast is already up from within the echo window. Callers decide: capture
        /// toasts return so the visible toast keeps its own dismiss clock; ShowMessage keeps the card and
        /// re-arms its timer. Records every presented signature; a hidden or different toast presents normally.
        /// </summary>
        bool SwallowBurstEcho(string signature, bool republished = false)
        {
            // A visible toast's echo window is the duration it was actually armed with, not a later settings draft.
            int echoMs = _onScreen ? _durationMs : _cfg.Notification.DurationMs;
            if (!republished && ToastEcho.SwallowSince(_onScreen, signature, _lastSignature, _lastSignatureStamp, echoMs))
                return true;
            _lastSignature = signature;
            _lastSignatureStamp = Stopwatch.GetTimestamp();
            return false;
        }

        /// <summary>Skips new toasts while the shell says a topmost overlay would be inappropriate.</summary>
        static bool SuppressForSystemState()
        {
            if (NativeMethods.SHQueryUserNotificationState(out int state) < 0) return false;
            if (state < 1 || state > QunsMaxSuppressed) return false;
            DiagLog.Write("toast", $"toast suppressed: user notification state {state}");
            return true;
        }

        /// <summary>A plain message (first run, skipped capture, hotkey conflict) in the same reused toast.</summary>
        public void ShowMessage(string message)
        {
            if (SuppressForSystemState()) return;
            if (SwallowBurstEcho(ToastEcho.MessageSignature(message)))
            {
                // Same message still on screen (e.g. a second oversized copy): a new attempt deserves a full
                // toast, not the few milliseconds left on the first one. Keep the card up and re-clock it.
                // While hover-paused the clock stays stopped; the full duration starts when the cursor leaves.
                int durationMs = _cfg.Notification.DurationMs;
                _durationMs = durationMs;
                _lastSignatureStamp = Stopwatch.GetTimestamp();
                if (_onScreen && _timer != null && !_hoverPaused)
                {
                    if (!ArmDismiss(_generation, durationMs))
                        DiagLog.Write("toast", $"could not re-arm burst echo {_showLabel}");
                }
                return;
            }
            long started = Stopwatch.GetTimestamp();
            try
            {
                var n = _cfg.Notification;
                BeginBuild("message");
                _source = null;
                var target = ResolveTarget();
                var (capW, capH) = ResolveCaps(target);
                AppName.Text = Assembly.GetEntryAssembly().GetName().Name;
                AppName.Visibility = n.ShowApp ? Visibility.Visible : Visibility.Collapsed;
                Time.Visibility = Visibility.Collapsed;
                ThumbImg.Source = null; ThumbImg.Visibility = Visibility.Collapsed;
                Body.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Fg75");
                Body.FontFamily = new FontFamily("Segoe UI"); // not Sora: blotchy at toast sizes (see XAML note) // the toast is reused: never inherit a grid face
                Body.TextWrapping = TextWrapping.Wrap; // the toast is reused: never inherit a grid's no-wrap
                Body.Visibility = Visibility.Visible;
                // The toast is reused: a message must never keep the previous table's "N rows × C columns" footer.
                Foot.Visibility = Visibility.Collapsed;
                Foot.Text = "";
                SetBody(message ?? "", LinesThatFit(capW, capH));
                if (ToastEcho.IsStale(DiagLog.Ms(started))) { DropStale("mid-build"); return; }
                if (!Present(started, target, capW, capH)) return;
                // Length only: messages can carry a copied app's window title or path.
                DiagLog.Write("toast", $"queued message: {message?.Length ?? 0} chars");
            }
            catch (Exception ex)
            {
                AbortBuild(ex);
            }
        }

        static MonitorPlacement.Monitor? SourceOf(ClipboardItem item)
        {
            if (item == null || item.SourceMonitorWidth <= 0 || item.SourceMonitorHeight <= 0 ||
                !(item.SourceMonitorScale > 0) || !double.IsFinite(item.SourceMonitorScale))
                return null;
            return new MonitorPlacement.Monitor(item.SourceMonitorLeft, item.SourceMonitorTop,
                item.SourceMonitorWidth, item.SourceMonitorHeight, item.SourceMonitorScale, item.SourceMonitorDevice);
        }

        /// <summary>
        /// Shared placement + auto-dismiss. The window instance lives for the session (S0 leak fix).
        /// No WPF fade: an animation clock makes the UI thread wait on every presented frame, and on the
        /// owner's laptop that wait stalled 3-7 s (once 16 min) at the fade-out, leaving a blank overlay
        /// up and the whole app frozen. The window is shown only after WPF has rendered a frame with this
        /// toast's own content, so a frozen render thread can never leave an empty rectangle on screen.
        /// </summary>
        MonitorPlacement.Monitor ResolveTarget() =>
            _cfg.Notification.MainMonitorOnly ? MonitorPlacement.Primary()
            : _source is MonitorPlacement.Monitor source ? MonitorPlacement.Resolve(source)
            : MonitorPlacement.Active();

        (double CapW, double CapH) ResolveCaps(MonitorPlacement.Monitor target)
        {
            var n = _cfg.Notification;
            double availW = Math.Max(0, target.DipWidth - EdgeGap * 2);
            double availH = Math.Max(0, target.DipHeight - EdgeGap * 2);
            return ToastLayout.Caps(n.Width, n.Height, availW, availH, target.Scale);
        }

        bool Present(long started, MonitorPlacement.Monitor target, double capW, double capH)
        {
            var n = _cfg.Notification;
            // Duration is snapshotted now: Settings' Preview restores its draft as soon as this method
            // returns, while the dismissal timer is armed later on the next rendered frame. Width and
            // height are only read synchronously below, before that return.
            int durationMs = n.DurationMs;
            _durationMs = durationMs;
            // Â§3.2: content decides both dimensions, the configured values cap them. A one-word copy
            // gets a narrow toast; a long paragraph stops at the maximum width and wraps until the
            // maximum height, never a fixed box with dead space.
            // "Clip" alone binds to Window.Clip (Geometry), so qualify globally.
            // Where the toast appears is a setting. Default: the screen the capture came from — the monitor
            // of the app the user copied from (a toast takes no focus, so the foreground window is still
            // that app). "Main monitor only": always the primary display the user set in Windows. Either
            // way the HWND is moved to the chosen monitor FIRST, so the DIP Left/Top written below are
            // interpreted at that monitor's scale; the old cursor-screen DIP math used another monitor's
            // scale and straddled the seam on a mixed-DPI setup.
            using (DiagLog.Step("toast", "move to monitor", 30))
                MonitorPlacement.MoveTo(this, target);
            double sc = target.Scale;
            using (DiagLog.Step("toast", "measure", 30))
            {
                // Every toast kind shares the same configured caps; box math lives in Core.ToastLayout
                // and is unit-tested: keep these calls, don't re-inline the numbers here.
                double boxW = capW, boxH = capH;
                if (ThumbImg.Visibility == Visibility.Visible)
                {
                    var (imgMaxW, imgMaxH) = ToastLayout.ImageBounds(boxW, boxH);
                    ThumbImg.MaxWidth = imgMaxW;
                    ThumbImg.MaxHeight = imgMaxH;
                }
                // Natural (unwrapped) width decides the toast width: a single-line hint keeps its full
                // width even after a warm-up/grid layout, short text stays narrow (min 240), and text
                // wider than the cap fills the cap and wraps there. Measuring only under the box cap
                // let wrapped TextBlock desired widths (or a stale cached measure) collapse it narrow.
                MeasureRoot(double.PositiveInfinity);
                double natural = Root.DesiredSize.Width;
                double width = Math.Min(boxW, Math.Max(ToastMinWidth, Math.Ceiling(natural)));
                // Whole physical pixels: a fractional edge softens the hairline and corners, and the
                // snap must never round past the cap (ToastLayout.Caps already floored the cap).
                width = ToastLayout.SnapWithinCap(width, boxW, sc);
                Width = width;
                MeasureRoot(width);
                double height = Math.Min(boxH, Math.Ceiling(Root.DesiredSize.Height));
                Height = ToastLayout.SnapWithinCap(height, boxH, sc);

                string pos = (n.Position ?? "").ToLowerInvariant();

                double dipRight = target.DipLeft + target.DipWidth;
                double dipBottom = target.DipTop + target.DipHeight;

                // Offsets are DIP so the 16 DIP gap stays a gap at every display scale.
                Left = pos switch
                {
                    "top-right" or "bottom-right" => dipRight - n.OffsetX - Width,
                    "center" => target.DipLeft + (target.DipWidth - Width) / 2,
                    _ => target.DipLeft + n.OffsetX,
                };

                Top = pos switch
                {
                    "bottom-left" or "bottom-right" => dipBottom - n.OffsetY - Height,
                    "center" => target.DipTop + (target.DipHeight - Height) / 2,
                    _ => target.DipTop + n.OffsetY,
                };

                // Breathing room: an extreme offset can never pin the toast to (or past) a screen edge.
                // A tiny work area can invert min/max; keep the near edge as the floor in that case.
                double minLeft = target.DipLeft + EdgeGap;
                double minTop = target.DipTop + EdgeGap;
                Left = Math.Min(Math.Max(Left, minLeft), Math.Max(minLeft, dipRight - Width - EdgeGap));
                Top = Math.Min(Math.Max(Top, minTop), Math.Max(minTop, dipBottom - Height - EdgeGap));

                // Same pixel snap as the popup: a fractional DIP origin blurs the whole toast.
                Left = Math.Round(Left * sc) / sc;
                Top = Math.Round(Top * sc) / sc;
            }

            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DropStale("after layout"); return false; }
            int generation = ++_generation;
            _timer.Stop();
            EnsureHiddenRenderable();
            UpdateLayout();
            WaitForRenderThenShow(generation, started, durationMs);
            return true;
        }
    }
}
