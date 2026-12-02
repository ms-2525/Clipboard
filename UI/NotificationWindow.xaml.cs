using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        // Image-toast decode cap, in pixels: the 1.8x box is ~756 DIP wide, so 1600 stays sharp to
        // 200 % DPI while a 4K screenshot decodes ~6x fewer pixels. Full-res decode + GPU upload on
        // the UI thread froze the toast (black flash, late dismiss) on every screenshot copy.
        const int ToastImageDecodePx = 1600;

        readonly Config _cfg;
        DispatcherTimer _timer;
        /// <summary>Bumped by every new toast; a stale fade completion must not hide the one now on screen.</summary>
        int _generation;
        /// <summary>Identity of the toast now on screen (or last shown), for burst-echo suppression below.</summary>
        string _lastSignature;
        DateTime _lastSignatureUtc;
        // A burst re-fire of the same copy lands within ~100 ms of the original; a deliberate re-copy of
        // identical text while its toast is still up is vanishingly rare. Inside this window an identical
        // echo is swallowed so it can neither flash nor re-clock the visible toast.
        const int SameToastWindowSecs = 3;

        public NotificationWindow(Config cfg)
        {
            InitializeComponent();
            _cfg = cfg;
            Title = Assembly.GetEntryAssembly().GetName().Name;

            CloseHit.Click += (s, e) => { e.Handled = true; DismissNow(); };

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = NativeMethods.GetWindowLong(h, GWL_EXSTYLE);
                // No WS_EX_TRANSPARENT: clicks reach the window, and the hit-test hook
                // lets everything outside the âœ• fall through to whatever is underneath.
                NativeMethods.SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                WindowChrome.Apply(this);
                HwndSource.FromHwnd(h)?.AddHook(HitTest);
            };
        }

        IntPtr HitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            handled = true;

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
            if (SwallowBurstEcho(SignatureOf(item))) return;
            var n = _cfg.Notification;
            _timer?.Stop();

            AppName.Text = item.AppName;
            AppName.Visibility = n.ShowApp ? Visibility.Visible : Visibility.Collapsed;
            // Stored stamps are invariant Gregorian local time; parse the same way or a Hijri/Persian
            // user calendar would reinterpret the date.
            Time.Text = DateTime.TryParse(item.CapturedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToString(string.IsNullOrEmpty(ClipboardItem.ClockFormat) ? "HH:mm" : ClipboardItem.ClockFormat)
                : "";
            Time.Visibility = n.ShowTime ? Visibility.Visible : Visibility.Collapsed;

            ThumbImg.Source = null;
            ThumbImg.Visibility = Visibility.Collapsed;
            Body.Visibility = Visibility.Visible;
            Body.Foreground = (Brush)FindResource("Fg75");
            // The window instance is reused for every capture, so each body starts on the toast's own
            // face; only the spreadsheet branch below switches to monospace for its padded grid.
            Body.FontFamily = new FontFamily("Segoe UI"); // not Sora: blotchy at toast sizes (see XAML note)
            Body.TextWrapping = TextWrapping.Wrap;
            Foot.Visibility = Visibility.Collapsed;

            bool image = item.Kind == "image";
            // The toast shows the full image, not the 96px list thumbnail, so a screenshot
            // renders sharp at the toast's ~230 DIP height instead of a tiny 96px stamp.
            byte[] bytes = item.Image ?? item.Thumb;
            bool hasThumb = image && ((preview != null) || (bytes != null && bytes.Length > 0));

            if (hasThumb)
            {
                try
                {
                    if (preview != null)
                    {
                        ThumbImg.Source = preview;
                        ThumbImg.Visibility = Visibility.Visible;
                        Body.Visibility = Visibility.Collapsed;
                        Present();
                        return;
                    }
                    var thumb = new BitmapImage();
                    using (var ms = new MemoryStream(bytes))
                    {
                        thumb.BeginInit();
                        thumb.CacheOption = BitmapCacheOption.OnLoad;
                        thumb.DecodePixelWidth = ToastImageDecodePx;
                        thumb.StreamSource = ms;
                        thumb.EndInit();
                    }
                    thumb.Freeze();
                    ThumbImg.Source = thumb;
                    ThumbImg.Visibility = Visibility.Visible;
                    Body.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    // A thumb we cannot decode still has a truthful fallback: say an image was copied.
                    Body.Text = "Image copied";
                    Body.Foreground = (Brush)FindResource("Muted");
                }
            }
            else if (image)
            {
                Body.Text = "Image copied";
                Body.Foreground = (Brush)FindResource("Muted");
            }
            else
            {
                // A spreadsheet copy is cells joined by tabs. WPF's tab stops are fixed 48 px, unrelated
                // to the sheet's columns, so the raw text staggers (measured: header at 48/96/192, data
                // at 48/144/240 on the owner's own capture 51). A padded grid is the only way plain text
                // can line values up under their headers. The test is the payload's own shape
                // (TextGrid.IsTabular), not which app produced it, so Word, Sheets, web tables and a
                // spreadsheet whose Biff blob was over the clip budget all align too — and the same rule
                // gates the list rows and the editor.
                // Large-range guard: ParseRows allocates per cell, so a 50k-row body would hitch the
                // toast for seconds. Detect + format on a 50-line sample only, then name the full shape.
                string body = item.Text ?? "";
                bool large = LargeClipPolicy.IsToastLarge(body);
                var (rows, cols) = large ? LargeClipPolicy.Shape(body) : (0, 0);
                if (large) body = LargeClipPolicy.SampleForToast(body);
                // The height setting alone sizes text: as many whole lines as it holds, footer included.
                int lines = LinesThatFit();
                string grid = TextGrid.Format(body, lines, out int shown, out int parsed);
                string summary = null;
                if (grid != null)
                {
                    if (!large) (rows, cols) = (parsed, LargeClipPolicy.Shape(body).cols);
                    // Hidden rows get named, in the same "R rows × C columns" words as the list row; the
                    // footer takes one of the lines, so the grid gives one row back to make room for it.
                    if (rows > shown && lines >= 2)
                    {
                        grid = TextGrid.Format(body, lines - 1, out _, out _);
                        summary = $"{rows:N0} rows × {cols} columns";
                    }
                }
                else if (large && rows > 1 && lines >= 2) summary = $"{rows:N0} lines";
                else if (!large && body.StartsWith("\"") && TextGrid.ParseRows(body) is { Count: 1 } one && one[0].Count == 1)
                    body = one[0][0]; // one Excel cell holding a line break: show the cell, not Excel's quoting
                if (large && summary != null)
                    summary += $" · {FormatSize(item.SizeBytes)}{(LargeClipPolicy.IsTextOnly(item.Text) ? ", plain text" : "")}";
                int bodyLines = summary != null ? lines - 1 : lines;

                // Padding only aligns in a monospace face; every other body keeps the system face, never Sora.
                Body.FontFamily = grid != null ? (FontFamily)FindResource("MonoFont") : new FontFamily("Segoe UI");
                // A grid row must never wrap: a wrapped row lands under the next one and scrambles every
                // column (the reported table defect). Too wide a row ends in "…" at the toast's edge instead.
                Body.TextWrapping = grid != null ? TextWrapping.NoWrap : TextWrapping.Wrap;
                SetBody(grid ?? Readable(body), bodyLines);
                Foot.Text = summary ?? "";
                Foot.Visibility = summary != null ? Visibility.Visible : Visibility.Collapsed;
            }

            Present();
        }

        /// <summary>
        /// Auto-fit (DESIGN-language): the configured height is the maximum. Sets the full text and
        /// caps visual lines through Body.MaxHeight, so the
        /// body is never cut mid-line. A one-line copy gets a short toast; a long one stops at the height.
        /// </summary>
        void SetBody(string text, int maxLines)
        {
            Body.MaxHeight = LineHeight() * Math.Max(1, maxLines) + 1;
            // Trim the line breaks and spaces around the text, never a grid's leading empty cells' padding.
            string t = (text ?? "").Trim('\r', '\n').TrimEnd();
            Body.Text = t.Length > 4000 ? t.Substring(0, 4000) : t;
        }

        /// <summary>
        /// Whole body lines the configured height holds under the header, measured on the live chrome
        /// (header shown or hidden, current DPI and fonts), so the window edge never slices a line in half.
        /// </summary>
        int LinesThatFit()
        {
            var n = _cfg.Notification;
            Foot.Visibility = Visibility.Collapsed;
            Body.MaxHeight = double.PositiveInfinity;
            Body.Text = "X";
            MeasureRoot(n.Width);
            double spare = n.Height - Math.Ceiling(Root.DesiredSize.Height);
            return Math.Max(1, 1 + (int)Math.Floor(spare / LineHeight()));
        }

        /// <summary>
        /// Plain text as a short toast can show it: blank lines dropped (web/Word copies are full of them and
        /// each one ate a third of the toast), and tabs as a fixed gap. WPF's 48 px tab stops let a single
        /// copied sheet row print "Rent5,000" with no visible space between the cells.
        /// </summary>
        static string Readable(string text)
        {
            var kept = new System.Collections.Generic.List<string>();
            foreach (string line in text.Replace("\r\n", "\n").Split('\n', '\r'))
                if (line.Trim().Length > 0) kept.Add(line.TrimEnd().Replace("\t", "    "));
            return string.Join("\n", kept).TrimStart();
        }

        /// <summary>Toast identity for burst-echo suppression: text by body, an image by payload size.</summary>
        static string SignatureOf(ClipboardItem item)
        {
            if (item == null) return "null";
            if (item.Kind == "image") return "i:" + (item.Image?.Length ?? item.Thumb?.Length ?? 0);
            return "t:" + (item.Text ?? "");
        }

        /// <summary>
        /// True when an identical toast is already up from within the echo window: the caller returns
        /// without touching the timer, so the visible toast keeps its own dismiss clock instead of
        /// restarting it. Records every presented signature; a hidden or different toast presents normally.
        /// </summary>
        bool SwallowBurstEcho(string signature)
        {
            if (IsVisible && signature == _lastSignature &&
                (DateTime.UtcNow - _lastSignatureUtc).TotalSeconds < SameToastWindowSecs)
                return true;
            _lastSignature = signature;
            _lastSignatureUtc = DateTime.UtcNow;
            return false;
        }

        /// <summary>Bytes for the toast suffix, same 1024-based shape as Clip Info ("1.2 KB").</summary>
        static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            double rounded = value >= 100 ? System.Math.Round(value) : System.Math.Round(value * 10) / 10;
            return $"{rounded} {units[unit]}";
        }

        /// <summary>One visual line in DIP: the XAML line height, or 1.32x the font size as fallback.</summary>
        double LineHeight()
        {
            double lh = Body.LineHeight;
            return (!double.IsNaN(lh) && lh > 0) ? lh : Body.FontSize * 1.32;
        }

        /// <summary>
        /// Measures the toast content at <paramref name="width"/>. The half-DIP pass is deliberate: WPF reuses
        /// cached child sizes when the constraint is unchanged, so a text change would otherwise measure stale.
        /// </summary>
        void MeasureRoot(double width)
        {
            Root.InvalidateMeasure();
            Root.Measure(new Size(Math.Max(1, width - 0.5), double.PositiveInfinity));
            Root.Measure(new Size(width, double.PositiveInfinity));
        }

        /// <summary>A plain message (first run, skipped capture, hotkey conflict) in the same reused toast.</summary>
        public void ShowMessage(string message)
        {
            if (SwallowBurstEcho("m:" + (message ?? ""))) return;
            var n = _cfg.Notification;
            _timer?.Stop();
            AppName.Text = Assembly.GetEntryAssembly().GetName().Name;
            AppName.Visibility = n.ShowApp ? Visibility.Visible : Visibility.Collapsed;
            Time.Visibility = Visibility.Collapsed;
            ThumbImg.Source = null;
            ThumbImg.Visibility = Visibility.Collapsed;
            Body.Foreground = (Brush)FindResource("Fg75");
            Body.FontFamily = new FontFamily("Segoe UI"); // not Sora: blotchy at toast sizes (see XAML note) // the toast is reused: never inherit a grid face
            Body.TextWrapping = TextWrapping.Wrap; // the toast is reused: never inherit a grid's no-wrap
            Body.Visibility = Visibility.Visible;
            SetBody(message ?? "", LinesThatFit());
            Present();
        }

        /// <summary>Shared placement + fade + auto-dismiss. The window instance lives for the session (S0 leak fix).</summary>
        void Present()
        {
            // A newer toast owns the window: the previous fade (in or out) must not paint over it.
            int generation = ++_generation;
            // A toast that arrives while one is already up only swaps content and restarts the clock:
            // blanking to 0 + re-Show + fade-in flashed black/white on every burst copy and re-ran the
            // first-composite cost while the UI thread was already busy.
            bool alreadyUp = IsVisible;
            Root.BeginAnimation(OpacityProperty, null);
            if (!alreadyUp)
            {
                // Blank the content before the window is repositioned: a toast that arrives while the previous
                // one is still fading must never flash its predecessor's pixels at the new location.
                Root.Opacity = 0;
            }
            else
            {
                // Cancel a fade-out (or fade-in) in flight: the new content is already the truth on screen.
                Root.Opacity = 1;
            }
            var n = _cfg.Notification;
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
            var target = n.MainMonitorOnly
                ? global::Clip.Interop.MonitorPlacement.Primary()
                : global::Clip.Interop.MonitorPlacement.Active();
            double sc = target.Scale;
            global::Clip.Interop.MonitorPlacement.MoveTo(this, target);

            double capW = Math.Min(n.Width, target.DipWidth - EdgeGap * 2);
            double capH = Math.Min(n.Height, target.DipHeight - EdgeGap * 2);
            // Image toasts get the 1.8x box; the window itself must use the image
            // caps too, or the enlarged MaxWidth/MaxHeight below would be clipped
            // back to the text size by the Height/Width math underneath.
            double boxW = capW, boxH = capH;
            if (ThumbImg.Visibility == Visibility.Visible)
            {
                (boxW, boxH) = ToastLayout.ImageCaps(n.Width, n.Height, target.DipWidth - EdgeGap * 2, target.DipHeight - EdgeGap * 2);
                // Box math lives in Core.ToastLayout and is unit-tested: keep this call,
                // don't re-inline the numbers here.
                var (imgMaxW, imgMaxH) = ToastLayout.ImageBounds(boxW, boxH);
                ThumbImg.MaxWidth = imgMaxW;
                ThumbImg.MaxHeight = imgMaxH;
            }
            MeasureRoot(boxW);
            double width = Math.Min(boxW, Math.Max(ToastMinWidth, Math.Ceiling(Root.DesiredSize.Width)));
            // Whole physical pixels: a fractional edge softens the hairline and corners at 150 %.
            Width = Math.Ceiling(width * sc) / sc;
            MeasureRoot(width);
            Height = Math.Ceiling(Math.Min(boxH, Math.Ceiling(Root.DesiredSize.Height)) * sc) / sc;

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

            Show();

            if (!Motion.On || alreadyUp)
            {
                // Windows "Animation effects" is off: land on the final value with no animation clock
                // held on Opacity, so the subtree renders ClearType for the toast's whole life.
                // Same landing for a content swap on a toast that is already up: no re-fade, no flash.
                Root.Opacity = 1;
            }
            else
            {
                // A held opacity clock keeps the subtree greyscale even at 1.0: clear it the
                // moment the fade lands so ClearType returns for the rest of the toast's life.
                var fadeIn = Motion.Linear(1, 150);
                fadeIn.FillBehavior = FillBehavior.Stop;
                fadeIn.Completed += (s, e) =>
                {
                    if (generation != _generation) return; // a later toast owns the window now
                    Root.BeginAnimation(OpacityProperty, null);
                    Root.Opacity = 1;
                };
                Root.BeginAnimation(OpacityProperty, fadeIn);
            }

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(n.DurationMs) };
            _timer.Tick += (o, e) =>
            {
                _timer.Stop();
                if (!Motion.On)
                {
                    // No animation to wait for: hide immediately, under the same staleness guard
                    // the fade's Completed handler uses.
                    if (generation == _generation) HideAndReset();
                    return;
                }
                var fade = Motion.Linear(0, 150);
                fade.Completed += (a, b) =>
                {
                    if (generation == _generation) HideAndReset();
                };
                Root.BeginAnimation(OpacityProperty, fade);
            };
            _timer.Start();
        }

        void HideAndReset()
        {
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 0;
            if (IsVisible) Hide();
        }

        public void DismissNow()
        {
            _generation++; // a pending fade must not resurrect or re-hide this window
            _timer?.Stop();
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
            Root.Opacity = 0;
            try
            {
                Show();
                UpdateLayout();
            }
            finally
            {
                Hide();
                Root.Opacity = 0;
                Opacity = opacity;
            }
        }
    }
}
