using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;
using WF = System.Windows.Forms;

namespace Clip.UI
{
    public partial class NotificationWindow : Window
    {
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int WM_NCHITTEST = 0x0084;
        const int HTTRANSPARENT = -1;
        const int HTCLIENT = 1;
        // Breathing room between a toast and the working area's edge, in DIP.
        const double EdgeGap = 12;
        // The narrowest a short toast can get; content decides between this and the configured cap.
        const double ToastMinWidth = 240;

        readonly Config _cfg;
        readonly DispatcherTimer _timer;
        int _generation;
        int _armedGeneration;
        /// <summary>True while the HWND is on screen. WPF IsVisible stays true: Window.Hide waits on the render thread.</summary>
        bool _onScreen;
        /// <summary>Identity of the toast now on screen (or last shown), for burst-echo suppression below.</summary>
        string _lastSignature;
        DateTime _lastSignatureUtc;
        /// <summary>DWM cloak is the idle state: WS_VISIBLE stays true so WPF's render target stays enabled.</summary>
        bool _dwmCloakOk;
        string _showLabel;
        // A burst re-fire of the same copy lands within ~100 ms of the original; a deliberate re-copy of
        // identical text while its toast is still up is vanishingly rare. Inside this window an identical
        // capture echo is swallowed so it can neither flash nor re-clock the visible toast. A repeated plain
        // message (e.g. a second oversized copy) instead keeps the card up and re-arms its dismiss timer.

        public NotificationWindow(Config cfg)
        {
            InitializeComponent();
            _cfg = cfg;
            Title = Assembly.GetEntryAssembly().GetName().Name;

            CloseHit.Click += (s, e) => { e.Handled = true; DismissNow(); };

            _timer = new DispatcherTimer(DispatcherPriority.Normal);
            _timer.Tick += OnDismissTick;

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = NativeMethods.GetWindowLong(h, GWL_EXSTYLE);
                // No WS_EX_TRANSPARENT: clicks reach the window, and the hit-test hook
                // lets everything outside the âœ• fall through to whatever is underneath.
                NativeMethods.SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                WindowChrome.Apply(this);
                _dwmCloakOk = WindowChrome.SetCloaked(this, true);
                HwndSource.FromHwnd(h)?.AddHook(HitTest);
            };
        }

        IntPtr HitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            handled = true;
            if (!_onScreen) return (IntPtr)HTTRANSPARENT;

            try
            {
                // Full 32-bit physical screen pixels: no 16-bit packing, so a monitor left of or above
                // the primary (negative coordinates) is never truncated. PointFromScreen converts
                // screen space into this window's DIP space, including the DPI transform.
                var cursor = WF.Cursor.Position;
                var p = PointFromScreen(new Point(cursor.X, cursor.Y));

                var origin = CloseHit.TransformToAncestor(this).Transform(new Point(0, 0));
                var closeBox = new Rect(origin.X, origin.Y, CloseHit.ActualWidth, CloseHit.ActualHeight);
                return (IntPtr)(closeBox.Contains(p) ? HTCLIENT : HTTRANSPARENT);
            }
            catch
            {
                // No usable geometry yet (not connected to a presentation source): stay click-through
                // rather than swallow a click aimed at the app underneath.
                return (IntPtr)HTTRANSPARENT;
            }
        }

        /// <param name="preview">Image copies: a frozen bitmap already at toast size, prepared off the UI thread.</param>
        public void ShowFor(ClipboardItem item, BitmapSource preview = null)
        {
            if (SwallowBurstEcho(ToastEcho.Signature(item))) return;
            _showLabel = $"id {item.Id} ({item.Kind})";
            long started = Stopwatch.GetTimestamp();
            var n = _cfg.Notification;
            _timer?.Stop();
            CloakForBuild();
            var target = ResolveTarget();
            var (capW, capH) = ResolveCaps(target);

            AppName.Text = item.AppName;
            AppName.Visibility = n.ShowApp ? Visibility.Visible : Visibility.Collapsed;
            // Stored stamps are invariant Gregorian local time; parse the same way or a Hijri/Persian
            // user calendar would reinterpret the date.
            Time.Text = DateTime.TryParse(item.CapturedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToString(string.IsNullOrEmpty(ClipboardItem.ClockFormat) ? "HH:mm" : ClipboardItem.ClockFormat)
                : "";
            Time.Visibility = n.ShowTime ? Visibility.Visible : Visibility.Collapsed;

            ThumbImg.Source = null; ThumbImg.Visibility = Visibility.Collapsed;
            Body.Visibility = Visibility.Visible;
            // A resource reference, not a resolved brush: a theme swap while the toast is up must re-colour it.
            Body.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Fg75");
            // The window instance is reused for every capture, so each body starts on the toast's own
            // face; only the spreadsheet branch below switches to monospace for its padded grid.
            Body.FontFamily = new FontFamily("Segoe UI"); // not Sora: blotchy at toast sizes (see XAML note)
            Body.TextWrapping = TextWrapping.Wrap;
            Foot.Visibility = Visibility.Collapsed;
            Foot.Text = "";

            bool image = item.Kind == "image";
            // The preview is decoded and frozen off the UI thread at toast size; never decode a stored
            // multi-MB PNG here (full-res decode + GPU upload on the UI thread froze the old toast).
            if (image && preview != null)
            {
                ThumbImg.Source = preview;
                ThumbImg.Visibility = Visibility.Visible;
                Body.Visibility = Visibility.Collapsed;
                PresentIfFresh(started, target, capW, capH);
                return;
            }
            if (image)
            {
                Body.Text = "Image copied";
                Body.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Muted");
            }
            else
            {
                using var step = DiagLog.Step("toast", "body text", 30);
                FillText(item, capW, capH);
            }

            PresentIfFresh(started, target, capW, capH);
        }

        /// <summary>Present only if ShowFor's formatting stayed inside the stale window; drop a frozen half-built toast.</summary>
        void PresentIfFresh(long started, MonitorPlacement.Monitor target, double capW, double capH)
        {
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DiagLog.Write("toast", "dropped stale toast mid-build"); DismissNow(); return; }
            Present(started, target, capW, capH);
        }

        /// <summary>
        /// True when an identical toast is already up from within the echo window. Callers decide: capture
        /// toasts return so the visible toast keeps its own dismiss clock; ShowMessage keeps the card and
        /// re-arms its timer. Records every presented signature; a hidden or different toast presents normally.
        /// </summary>
        bool SwallowBurstEcho(string signature)
        {
            if (ToastEcho.Swallow(_onScreen, signature, _lastSignature,
                    (DateTime.UtcNow - _lastSignatureUtc).TotalSeconds))
                return true;
            _lastSignature = signature;
            _lastSignatureUtc = DateTime.UtcNow;
            return false;
        }

        /// <summary>A plain message (first run, skipped capture, hotkey conflict) in the same reused toast.</summary>
        public void ShowMessage(string message)
        {
            if (SwallowBurstEcho(ToastEcho.MessageSignature(message)))
            {
                // Same message still on screen (e.g. a second oversized copy): a new attempt deserves a full
                // toast, not the few milliseconds left on the first one. Keep the card up and re-clock it.
                if (_onScreen && _timer != null)
                {
                    _lastSignatureUtc = DateTime.UtcNow;
                    _timer.Stop();
                    _timer.Interval = TimeSpan.FromMilliseconds(_cfg.Notification.DurationMs);
                    _timer.Start();
                }
                return;
            }
            _showLabel = "message";
            long started = Stopwatch.GetTimestamp();
            var n = _cfg.Notification;
            _timer?.Stop();
            CloakForBuild();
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
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DiagLog.Write("toast", "dropped stale message toast mid-build"); DismissNow(); return; }
            Present(started, target, capW, capH);
            string shown = (message ?? "").Replace("\r", "").Replace("\n", " ");
            DiagLog.Write("toast", "queued message: " + (shown.Length > 200 ? shown.Substring(0, 200) : shown));
        }

        /// <summary>
        /// Shared placement + auto-dismiss. The window instance lives for the session (S0 leak fix).
        /// No WPF fade: an animation clock makes the UI thread wait on every presented frame, and on the
        /// owner's laptop that wait stalled 3-7 s (once 16 min) at the fade-out, leaving a blank overlay
        /// up and the whole app frozen. The window is shown only after WPF has rendered a frame with this
        /// toast's own content, so a frozen render thread can never leave an empty rectangle on screen.
        /// </summary>
        static MonitorPlacement.Monitor ResolveTarget(Config cfg) =>
            cfg.Notification.MainMonitorOnly ? MonitorPlacement.Primary() : MonitorPlacement.Active();

        MonitorPlacement.Monitor ResolveTarget() => ResolveTarget(_cfg);

        (double CapW, double CapH) ResolveCaps(MonitorPlacement.Monitor target)
        {
            var n = _cfg.Notification;
            return ToastLayout.Caps(n.Width, n.Height, target.DipWidth - EdgeGap * 2, target.DipHeight - EdgeGap * 2, target.Scale);
        }

        void Present(long started, MonitorPlacement.Monitor target, double capW, double capH)
        {
            var n = _cfg.Notification;
            // Duration is snapshotted now: Settings' Preview restores its draft as soon as this method
            // returns, while the dismissal timer is armed later on the next rendered frame. Width and
            // height are only read synchronously below, before that return.
            int durationMs = n.DurationMs;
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
                Left = Math.Min(Math.Max(Left, target.DipLeft + EdgeGap), dipRight - Width - EdgeGap);
                Top = Math.Min(Math.Max(Top, target.DipTop + EdgeGap), dipBottom - Height - EdgeGap);

                // Same pixel snap as the popup: a fractional DIP origin blurs the whole toast.
                Left = Math.Round(Left * sc) / sc;
                Top = Math.Round(Top * sc) / sc;
            }

            int generation = ++_generation;
            _timer.Stop();
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DiagLog.Write("toast", "dropped stale toast after layout"); DismissNow(); return; }
            EnsureHiddenRenderable();
            UpdateLayout();
            WaitForRenderThenShow(generation, started, durationMs);
        }

        /// <summary>Replaces a live toast off screen: cloak before content or position changes, then reveal whole.</summary>
        void CloakForBuild()
        {
            if (!_onScreen || !_dwmCloakOk) return;
            WindowChrome.SetCloaked(this, true);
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
                if (!_onScreen && _dwmCloakOk) WindowChrome.SetCloaked(this, true);
                return;
            }
            double opacity = Opacity;
            Opacity = 0.004;
            Show();
            hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && !_dwmCloakOk) NativeMethods.ShowWindow(hwnd, SwHide);
            Opacity = opacity;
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
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DiagLog.Write("toast", $"dropped stale toast before showing {_showLabel}"); DismissNow(); return; }
            var hwnd = new WindowInteropHelper(this).Handle;
            using (DiagLog.Step("toast", "reveal window", 30))
                if (hwnd != IntPtr.Zero)
                {
                    if (!(_dwmCloakOk && WindowChrome.SetCloaked(this, false)))
                        NativeMethods.ShowWindow(hwnd, SwShowNoActivate);
                    // Keep the toast in the top band without activating it or touching its size/position.
                    WindowChrome.Raise(this);
                }
            if (generation != _generation) return;
            if (ToastEcho.IsStale(DiagLog.Ms(started))) { DiagLog.Write("toast", "dropped stale toast after showing"); DismissNow(); return; }
            _timer.Interval = TimeSpan.FromMilliseconds(durationMs);
            _armedGeneration = generation;
            _onScreen = true;
            _timer.Start();
            DiagLog.Write("toast", $"{_showLabel} on screen after {DiagLog.Ms(started)} ms");
        }

        void OnDismissTick(object sender, EventArgs e)
        {
            if (ToastEcho.StaleDismiss(_armedGeneration, _generation))
            {
                _timer.Stop(); // a stale tick must not keep firing; the pending presentation re-arms it after rendering
                return;
            }
            DismissNow();
        }

        const int SwShowNoActivate = 4;
        const int SwHide = 0;

        void HideAndReset()
        {
            _onScreen = false;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            // Cloak keeps the HWND WS_VISIBLE, so WPF keeps composing and the next toast reveals in one flip.
            if (!(_dwmCloakOk && WindowChrome.SetCloaked(this, true)))
                NativeMethods.ShowWindow(hwnd, SwHide);
        }

        /// <summary>Re-asserts the toast above the topmost shell (and every other topmost window) while it is on screen.</summary>
        internal void RaiseIfOnScreen()
        {
            if (_onScreen) WindowChrome.Raise(this);
        }

        public void DismissNow()
        {
            _timer.Stop();
            _generation++; // a pending frame-gated show or queued tick must not resurrect the window
            HideAndReset();
        }

        /// <summary>
        /// Pays the process-wide first-show cost once, on this small window and off screen: the WPF
        /// render thread + D3D device are created when the first window is composited, which cost the
        /// popup ~430 ms on its first Alt+V. Invisible (0.4 % alpha) and never activated.
        /// </summary>
        public void WarmHidden()
        {
            if (IsVisible) return;
            double opacity = Opacity;
            Opacity = 0.004;
            Left = -32000;
            Top = -32000;
            Width = _cfg.Notification.Width;
            Height = _cfg.Notification.Height;
            try
            {
                WarmText();
                Show();
                UpdateLayout();
            }
            finally
            {
                // Raw-hide, not WPF Hide: the window stays WPF-visible so its frames keep composing while
                // hidden, which is what lets Present put a rendered toast on screen in one step.
                HideAndReset();
                Opacity = opacity;
            }
        }
    }
}
