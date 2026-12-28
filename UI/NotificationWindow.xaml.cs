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
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        const int HTTRANSPARENT = -1;
        const int HTCLIENT = 1;
        // Breathing room between a toast and the working area's edge, in DIP.
        const double EdgeGap = 12;
        // The narrowest a short toast can get; content decides between this and the configured cap.
        const double ToastMinWidth = 240;
        // QUNS values from shellapi: 1 locked/away, 2 busy, 3 D3D fullscreen, 4 presentation mode.
        const int QunsMaxSuppressed = 4;
        const int HoverPollMs = 120;

        readonly Config _cfg;
        readonly DispatcherTimer _timer;
        readonly DispatcherTimer _hoverPoll;
        int _generation;
        int _armedGeneration;
        int _durationMs;
        int _hoverGeneration;
        bool _hoverPaused;
        /// <summary>True while the HWND is on screen. WPF IsVisible stays true: Window.Hide waits on the render thread.</summary>
        bool _onScreen;
        /// <summary>Identity of the toast now on screen (or last shown), for burst-echo suppression below.</summary>
        string _lastSignature;
        long _lastSignatureStamp;
        /// <summary>DWM cloak is the idle state: WS_VISIBLE stays true so WPF's render target stays enabled.</summary>
        bool _dwmCloakOk;
        /// <summary>True when the WS_VISIBLE fallback raw-hid the HWND with SW_HIDE (no DWM cloak).</summary>
        bool _rawHidden;
        string _showLabel;
        /// <summary>Source monitor captured with the current capture toast; null for messages and previews.</summary>
        MonitorPlacement.Monitor? _source;
        bool _displayClampQueued;
        bool _clampingDisplay;
        // A burst re-fire of the same copy lands within ~100 ms of the original; a deliberate re-copy of
        // identical text while its toast is still up is vanishingly rare. Inside this window an identical
        // capture echo is swallowed so it can neither flash nor re-clock the visible toast. A repeated plain
        // message (e.g. a second oversized copy) instead keeps the card up and re-arms its dismiss timer.

        public NotificationWindow(Config cfg, ResourceDictionary resources = null)
        {
            // The toast lives on its own STA thread; its resources must be fresh dictionaries built there,
            // never the main Application's thread-affine brushes. Set before BAML resolves StaticResource.
            if (resources != null) Resources = resources;
            InitializeComponent();
            _cfg = cfg;
            Title = Assembly.GetEntryAssembly().GetName().Name;

            CloseHit.Click += (s, e) => { e.Handled = true; DismissNow(); };

            _timer = new DispatcherTimer(DispatcherPriority.Normal);
            _timer.Tick += OnDismissTick;
            // The toast is hit-test transparent, so hover is polled against its HWND rect instead of mouse events.
            _hoverPoll = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(HoverPollMs) };
            _hoverPoll.Tick += OnHoverPollTick;

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = NativeMethods.GetWindowLong(h, GWL_EXSTYLE);
                // No WS_EX_TRANSPARENT: clicks reach the window, and the hit-test hook
                // lets everything outside the âœ• fall through to whatever is underneath.
                NativeMethods.SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                WindowChrome.Apply(this);
                _dwmCloakOk = WindowChrome.SetCloaked(this, true);
                HwndSource.FromHwnd(h)?.AddHook(WindowHook);
            };
        }

        IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DPICHANGED || msg == WM_DISPLAYCHANGE)
            {
                QueueDisplayClamp();
                return IntPtr.Zero;
            }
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

        /// <summary>Handles a display/DPI change while a toast is up, deferred past the hook.</summary>
        void QueueDisplayClamp()
        {
            if (!_onScreen || _displayClampQueued || _clampingDisplay) return;
            _displayClampQueued = true;
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    _displayClampQueued = false;
                    ClampToDisplay();
                }));
            }
            catch (Exception ex)
            {
                _displayClampQueued = false;
                DiagLog.Write("toast", $"display change queue failed for {_showLabel}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void ClampToDisplay()
        {
            if (!_onScreen) return;
            _clampingDisplay = true;
            try
            {
                // DPI/display changes invalidate the fitted text caps and absolute placement; hiding the
                // card cleanly is safer than leaving clipped or misplaced content on an old monitor.
                DiagLog.Write("toast", $"display changed: dismissing {_showLabel} instead of re-placing stale content");
                DismissNow();
            }
            catch (Exception ex)
            {
                DiagLog.Write("toast", $"display change dismiss failed for {_showLabel}: {ex.GetType().Name}: {ex.Message}");
            }
            finally { _clampingDisplay = false; }
        }

        /// <summary>Swaps in a settings snapshot taken on the calling thread (Settings' Preview restores its draft at once).</summary>
        internal void ApplyNotification(Config.NotificationSettings settings) => _cfg.Notification = settings;

        /// <param name="preview">Image copies: a frozen bitmap already at toast size, prepared off the UI thread.</param>
        /// <returns>True when a presentation was actually attempted; false when suppressed, echoed or dropped.</returns>
        public bool ShowFor(ClipboardItem item, BitmapSource preview = null)
        {
            if (SuppressForSystemState()) return false;
            if (SwallowBurstEcho(ToastEcho.Signature(item), item.Republished)) return false;
            long started = Stopwatch.GetTimestamp();
            try
            {
                var n = _cfg.Notification;
                BeginBuild($"id {item.Id} ({item.Kind})");
                _source = SourceOf(item);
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
                    return PresentIfFresh(started, target, capW, capH);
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

                return PresentIfFresh(started, target, capW, capH);
            }
            catch (Exception ex)
            {
                AbortBuild(ex);
                return false;
            }
        }
    }
}
