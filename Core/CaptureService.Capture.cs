using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using Clip.Interop;

namespace Clip.Core
{
    internal sealed partial class CaptureService
    {
        /// <summary>Reads the clipboard once and stores what it holds. Runs only on the capture thread.</summary>
        void RunCapture()
        {
            try { Capture(); }
            catch (Exception ex)
            {
                // Nothing may kill the capture thread, and a copy must never vanish silently.
                DiagLog.Write("capture", "capture FAILED " + ex.GetType().Name + ": " + ex.Message);
                Skipped?.Invoke("This copy was not saved: it could not be read. Copy it again.");
            }
        }

        void Capture()
        {
            int generation = Volatile.Read(ref _generation);
            // Snapshot the source monitor before reading the clipboard or decoding: the foreground can move during the read.
            IntPtr source = _sourceHwnd;
            _sourceMonitor = MonitorPlacement.FromWindow(NativeMethods.IsWindow(source) ? source : IntPtr.Zero);
            using var step = DiagLog.Step("capture", "read clipboard on capture thread");
            // Re-checked at fire time: a change the debounce already queued may have been our own paste.
            if (_suppressed != 0 && NativeMethods.GetClipboardSequenceNumber() == _suppressed) return; // intentional: own paste never toasts
            if (DeferForWrite()) return;
            // Excel empties the clipboard when its copy is cancelled (Esc, typing): nothing to read, and asking busy Excel
            // about it below blocked this thread for up to 24 min on the owner's laptop, losing every copy meanwhile.
            if (CountClipboardFormats() == 0) { DiagLog.Write("capture", "nothing stored: the clipboard is empty"); return; }

            foreach (var format in _cfg.IgnoreFormats)
                if (!IsDwordOptOut(format) && IsClipboardFormatAvailable(NativeMethods.RegisterClipboardFormat(format))) return; // intentional: password-manager opt-out, no history row

            // Excel fast-path first: even asking for the byte size forces Excel to render the delayed formats
            // (10-15 s freeze on a 3M+ cell range), so an over-budget selection skips before the clipboard is touched.
            if (ExcelGuard.ShouldSkip(_cfg.MaxTextBytes, () => Superseded(generation)))
            {
                if (Superseded(generation)) return; // a newer copy arrived while Excel was asked: it owns the clipboard now
                Skipped?.Invoke("This copy was not saved: the Excel selection is too large to capture safely. It is still on the clipboard, so Ctrl+V still pastes it.");
                return;
            }
            if (Superseded(generation)) return;

            // Allocated before open; names only, since a second size query would make Excel render each format again.
            var seen = DiagLog.Enabled ? new List<FormatSize>() : null;
            if (!OpenWithBackoff(generation)) return;
            ClipboardItem item = null;
            BitmapSource image = null;
            byte[] rawImage = null;
            List<string> dropped = null;
            bool plainLoss = false;
            long opened = Stopwatch.GetTimestamp();
            try
            {
                if (seen != null) ClipboardFormats.ListNames(seen);
                if (DeferForWrite()) return;
                if (OptedOutOpen()) return; // intentional: the copying app said 0 = keep out of clipboard history
                string text = ClipboardFormats.ReadTextOpen(_cfg.MaxTextBytes, out bool textTooLarge, out bool textUnreadable);
                if (text != null) ClipboardFormats.Note(seen, "UnicodeText", Encoding.Unicode.GetByteCount(text));
                if (textTooLarge) { Skipped?.Invoke(LargeClipPolicy.TextTooLargeWarning(_cfg.MaxTextBytes)); return; }
                if (textUnreadable) { Skipped?.Invoke("This copy was not saved: its text could not be read. Copy it again."); return; }
                // Length checks run BEFORE Trim: Trim copies a 5 MB range just to test emptiness.
                // Whitespace-only (e.g. a blank Excel cell, which also carries a cell picture) is not a text row,
                // but its image/files payload must still be captured instead of dropping the whole copy.
                bool blankText = !string.IsNullOrEmpty(text) && string.IsNullOrWhiteSpace(text);
                // Text below MinTextLength counts as no text, so a file list or image copied with it is still captured.
                bool hasText = !string.IsNullOrEmpty(text) && !blankText && !(text.Length < 1000 && text.Trim().Length < _cfg.MinTextLength);

                // Two tries narrow the yield race; if a write-wait still aborts without a newer copy, defer to the
                // next debounce tick instead of silently losing the copy.
                List<(string fmt, byte[] bytes)> TakeSnapshot(List<string> dropList, bool textPresent, Func<string, bool> allow = null)
                {
                    for (int tries = 0; tries < 2; tries++)
                    {
                        var snap = ClipboardFormats.SnapshotOpen(_cfg.MaxItemBytes, dropList, _cfg.IgnoreFormats, seen,
                            () => ClipboardPriority.WriteWaiting || Superseded(generation), textPresent, allow);
                        if (snap != null) return snap;
                        if (Superseded(generation)) { DiagLog.Write("capture", "dropped: a newer copy arrived during the read"); return null; }
                        if (ClipboardPriority.WriteWaiting) break;
                    }
                    DeferForWrite(force: true);
                    return null;
                }

                if (hasText)
                {
                    item = NewItem("text", text);
                    if (LargeClipPolicy.IsTextOnly(text))
                    {
                        if (ClipboardFormats.HasNativeSheetFormat())
                        {
                            dropped = new List<string>();
                            item.Formats = TakeSnapshot(dropped, textPresent: true, allow: ClipboardFormats.IsNativeSheetFormat);
                            if (item.Formats == null) return;
                            if (item.Formats.Count == 0)
                            { item.Kind = "sheet"; plainLoss = dropped.Count == 0; } // native existed but none fit: keep sheet identity
                        }
                        else
                        {
                            item.Formats = new List<(string fmt, byte[] bytes)>(); // marker: the store keeps this empty set
                            plainLoss = ClipboardFormats.AnyFormatAvailable("HTML Format", "Rich Text Format");
                        }
                    }
                    else
                    {
                        dropped = new List<string>();
                        // One pass: HTML and RTF come out of the same snapshot instead of a second render.
                        item.Formats = TakeSnapshot(dropped, textPresent: true);
                        if (item.Formats == null) return;
                        item.Rtf = ClipboardFormats.BlobText(item.Formats, "Rich Text Format", Encoding.ASCII);
                        item.Html = HtmlInlineImages.Inline(ClipboardFormats.BlobText(item.Formats, "HTML Format", Encoding.UTF8));
                    }
                    item.ToastPlainText = LargeClipPolicy.IsTextOnly(text) && (item.Formats == null || item.Formats.Count == 0);
                }
                else
                {
                    // A file copy has no text, so it is checked before the image path. The path list doubles as searchable text.
                    var files = ClipboardFormats.ReadFilesOpen();
                    if (files != null)
                    {
                        string list = string.Join(Environment.NewLine, files);
                        // The path list rides in every list row (uris): a 100k-file copy must obey the text budget too.
                        if (LargeClipPolicy.IsTooLarge(list, _cfg.MaxTextBytes)) { Skipped?.Invoke(LargeClipPolicy.TextTooLargeWarning(_cfg.MaxTextBytes)); return; }
                        item = NewItem("files", list);
                        item.Uris = list;
                        // Snapshot the file payload too (CF_HDROP + Explorer's formats) so paste puts files back on the
                        // clipboard, not just their paths. The text branch already does the same one-pass snapshot.
                        dropped = new List<string>();
                        item.Formats = TakeSnapshot(dropped, textPresent: false);
                        if (item.Formats == null) return;
                    }
                    else if ((rawImage = ReadImageBytes(seen)) == null)
                    {
                        DiagLog.Write("capture", $"nothing stored: no text, files or image (text {(text == null ? "absent" : text.Length + " chars")})");
                        return;
                    }
                }
            }
            finally
            {
                ClipboardFormats.Close();
                if (seen != null && seen.Count > 0)
                    DiagLog.Write("capture", "formats " + FormatSizes.Line(seen));
                DiagLog.Write("capture", $"clipboard session {DiagLog.Ms(opened)} ms");
            }
            if (rawImage != null && (item = BuildImage(rawImage, out image)) == null) return;
            if (item == null) return;
            if (Superseded(generation)) { DiagLog.Write("capture", "dropped: a newer copy arrived during the read"); return; }
            // Shape and size are CPU over the whole body: run them after the clipboard is closed so other apps
            // are never blocked behind a multi-MB text analysis.
            if (item.Kind != "image" && item.Text != null && LargeClipPolicy.IsToastLarge(item.Text))
                item.ToastShape = LargeClipPolicy.Shape(item.Text);
            item.SizeBytes = item.ComputeSizeBytes();
            Save(item, image, dropped, plainLoss);
        }
    }
}
