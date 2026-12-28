using System;
using System.Windows;
using System.Windows.Media;
using Clip.Core;

namespace Clip.UI
{
    /// <summary>The text body of a toast (text, rich and file copies): grid detection, line fitting and the footer.</summary>
    public partial class NotificationWindow
    {
        /// <summary>
        /// Fills Body/Foot for a text-shaped clip. A files copy lands here too: its Text is the newline-joined
        /// path list, so no shell icon, file probe or disk read ever runs on the UI thread for a toast.
        /// </summary>
        void FillText(ClipboardItem item, double capW, double capH)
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
            var (rows, cols) = large ? (item.ToastShape ?? LargeClipPolicy.Shape(body)) : (0, 0);
            if (large) body = LargeClipPolicy.SampleForToast(body);
            // The height setting alone sizes text: as many whole lines as it holds, footer included.
            int lines = LinesThatFit(capW, capH);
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
                summary += $" · {FormatSize(item.SizeBytes)}{(item.ToastPlainText ? ", plain text" : "")}";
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
            if (t.Length > 4000)
            {
                // Never cut between a high and low surrogate: half an emoji renders as a replacement box.
                int cut = 4000;
                if (char.IsHighSurrogate(t[cut - 1])) cut--;
                t = t.Substring(0, cut);
            }
            Body.Text = t;
        }

        /// <summary>
        /// Whole body lines the configured height holds under the header, measured on the live chrome
        /// (header shown or hidden, current DPI and fonts), so the window edge never slices a line in half.
        /// </summary>
        int LinesThatFit(double capW, double capH)
        {
            Foot.Visibility = Visibility.Collapsed;
            Body.MaxHeight = double.PositiveInfinity;
            Body.Text = "X";
            MeasureRoot(capW);
            double spare = capH - Math.Ceiling(Root.DesiredSize.Height);
            return Math.Max(1, 1 + (int)Math.Floor(spare / LineHeight()));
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

        /// <summary>Bytes for the toast suffix, same 1024-based shape as Clip Info ("1.2 KB").</summary>
        static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            // AwayFromZero matches the page's Math.round at .5 midpoints (banker's rounding diverged: 1280 B -> 1.2 vs 1.3 KB).
            double rounded = value >= 100
                ? System.Math.Round(value, MidpointRounding.AwayFromZero)
                : System.Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;
            return $"{rounded} {units[unit]}";
        }

        /// <summary>One visual line in DIP: the XAML line height, or 1.32x the font size as fallback.</summary>
        double LineHeight()
        {
            double lh = Body.LineHeight;
            return (!double.IsNaN(lh) && lh > 0) ? lh : Body.FontSize * 1.32;
        }

        /// <summary>
        /// Runs the real text path once on the hidden toast (a file list, then a tab grid), so the first copy of a
        /// session does not pay the JIT and first text layout of this code on the UI thread. On the owner's i3 the
        /// session's first toast (a files copy) built in 591 ms while later text toasts built in 20-50 ms; the same
        /// first files toast built in 27 ms on a 16-core machine. The step lines in ShowFor name what is left.
        /// </summary>
        void WarmText()
        {
            var face = Body.FontFamily;
            var wrapping = Body.TextWrapping;
            try
            {
                FillText(new ClipboardItem { Kind = "files", Text = @"C:\Users\Public\Documents\report.xlsx" },
                    _cfg.Notification.Width, _cfg.Notification.Height);
                FillText(new ClipboardItem { Kind = "text", Text = "Name\tAmount\nRent\t5,000\n" },
                    _cfg.Notification.Width, _cfg.Notification.Height);
            }
            catch (Exception) { } // a warm-up is only a speed-up: if it fails the first real toast just pays the cost
            finally
            {
                // The grid pass leaves Consolas / NoWrap behind; a first fallback toast must not inherit it.
                Body.FontFamily = face;
                Body.TextWrapping = wrapping;
            }
        }
    }
}
