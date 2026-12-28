using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Interop;

namespace Clip.Core
{
    /// <summary>
    /// Clipboard capture. A dedicated STA thread with its own message loop owns the debounce, one raw clipboard session,
    /// Excel's COM guard, PNG/thumbnail/hash work, the store write, OCR and the events: Captured/Skipped then Partial/CorruptionRecovered.
    /// </summary>
    internal sealed partial class CaptureService : IDisposable
    {
        readonly ClipboardStore _store;
        readonly Config _cfg;
        readonly ClipboardListener _listener;
        readonly OcrService _ocr = new OcrService();
        readonly Thread _thread;
        Dispatcher _cap;
        DispatcherTimer _debounce;
        volatile uint _suppressed;
        /// <summary>When the latest clipboard change arrived; the stored line reports copy-to-saved time from it.</summary>
        long _changedAt;
        /// <summary>Bumped by every real clipboard change: a capture that sees it move has been superseded.</summary>
        int _generation;
        /// <summary>Last clipboard sequence number handled; repeated listener notifications for it are one copy.</summary>
        uint _lastSeq;
        volatile bool _stopping;
        /// <summary>One capture deferred for a clipboard writer is re-checked every debounce tick until the write window ends.</summary>
        bool _deferredForWrite;

        /// <summary>A copy was stored. The bitmap (image copies only) is the toast preview, frozen and already at toast size.</summary>
        public event Action<ClipboardItem, BitmapSource> Captured;

        /// <summary>A copy was deliberately not stored; the text says why and always says it was NOT saved.</summary>
        public event Action<string> Skipped;

        /// <summary>A copy was saved, but some formats/text were not kept; raised after Captured/Skipped so the warning card is last.</summary>
        public event Action<string> Partial;

        /// <summary>A mid-session database recovery finished; always raised after Captured/Skipped and Partial for that save.</summary>
        public event Action CorruptionRecovered;

        const int DebounceMs = 100;
        const double BytesPerMb = 1048576.0;

        public CaptureService(ClipboardStore store, Config cfg)
        {
            _store = store;
            _cfg = cfg;
            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                _cap = Dispatcher.CurrentDispatcher;
                // Apps publish their formats in several SetClipboardData calls; reading inline can catch a half-populated clipboard.
                _debounce = new DispatcherTimer(DispatcherPriority.Normal, _cap) { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
                _debounce.Tick += (s, e) => { _debounce.Stop(); RunCapture(); };
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "Clip capture" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();
            // The listener window stays on the constructing (UI) thread: it only counts the change and posts to the capture thread.
            _listener = new ClipboardListener();
            _listener.Changed += OnChanged;
        }

        /// <summary>Our own paste produced this sequence number; never capture it back.</summary>
        public void Suppress(uint seq) => _suppressed = seq;

        /// <summary>Clipboard change: count it and (re)start the debounce on the capture thread, so a burst collapses into one read.</summary>
        internal void OnChanged()
        {
            uint seq = NativeMethods.GetClipboardSequenceNumber();
            if (_suppressed != 0 && seq == _suppressed) return;
            // The listener can fire several times for one clipboard update (log: 16 lines for seq 4862 after a
            // freeze). Only a new sequence number is a new copy; repeats must not restart the debounce or supersede it.
            if (!CaptureSequence.IsNew(ref _lastSeq, seq)) return;
            _changedAt = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref _generation);
            DiagLog.Write("capture", $"clipboard changed (seq {seq})");
            try { _cap.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); })); }
            catch (InvalidOperationException) { } // shutting down: nothing left to capture
        }

        bool Superseded(int generation) => _stopping || generation != Volatile.Read(ref _generation);

        /// <summary>Yields to a clipboard write and retries after the next debounce tick; force retries even when it already cleared.</summary>
        bool DeferForWrite(bool force = false)
        {
            if (!force && !ClipboardPriority.WriteWaiting) { _deferredForWrite = false; return false; }
            if (!_deferredForWrite)
            {
                _deferredForWrite = true;
                DiagLog.Write("capture", "deferred: a paste needs the clipboard");
            }
            _debounce.Start();
            return true;
        }

        bool OpenWithBackoff(int generation)
        {
            for (int attempt = 0; ; attempt++)
            {
                // A paste/copy is waiting to write the clipboard: let it go first instead of holding the clipboard open.
                if (DeferForWrite()) return false;
                if (ClipboardFormats.TryOpen()) return true;
                int delay = CaptureRetry.DelayMs(attempt);
                if (delay < 0)
                {
                    DiagLog.Write("capture", "clipboard stayed busy for the whole backoff window");
                    Skipped?.Invoke("This copy was not saved: another app kept the clipboard busy. Copy it again.");
                    return false;
                }
                Thread.Sleep(delay);
                if (Superseded(generation)) return false;
            }
        }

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
            item.SizeBytes = item.ComputeSizeBytes();
            Save(item, image, dropped, plainLoss);
        }

        // Windows' history opt-outs are DWORDs, not markers: 0 = keep out, 1 = explicitly allowed.
        static bool IsDwordOptOut(string format) =>
            format == "CanIncludeInClipboardHistory" || format == "CanUploadToCloudClipboard";

        /// <summary>Clipboard open: true when a configured DWORD opt-out format is present and holds 0.</summary>
        bool OptedOutOpen()
        {
            foreach (var format in _cfg.IgnoreFormats)
            {
                if (!IsDwordOptOut(format)) continue;
                uint id = NativeMethods.RegisterClipboardFormat(format);
                if (!IsClipboardFormatAvailable(id)) continue;
                var value = ClipboardFormats.ReadOpen(id);
                if (value == null || value.Length < 4)
                {
                    DiagLog.Write("capture", $"not saved: {format} present but unreadable, treated as the app's opt-out");
                    return true; // privacy first: an app that set the marker most likely meant "keep out"
                }
                if (BitConverter.ToUInt32(value, 0) == 0) return true;
            }
            return false;
        }

        ClipboardItem NewItem(string kind, string text)
        {
            var (app, title) = ForegroundApp.Get();
            return new ClipboardItem
            {
                Kind = kind,
                Text = text,
                AppName = app,
                WindowTitle = title,
                CapturedAt = ClipboardItem.Stamp(),
                SizeBytes = Encoding.UTF8.GetByteCount(text),
                ToastShape = LargeClipPolicy.IsToastLarge(text) ? LargeClipPolicy.Shape(text) : null
            };
        }

        /// <summary>Write + toast hand-off, all on the capture thread; the store takes its own lock.</summary>
        void Save(ClipboardItem item, BitmapSource toastImage, List<string> dropped, bool plainLoss)
        {
            // Raised after the capture toast so the warning is the last card on screen, not overwritten by it.
            string partialWarning = LargeClipPolicy.PartialWarning(dropped, plainLoss, _cfg.MaxItemBytes);
            bool partial = partialWarning != null;
            var write = DiagLog.Step("capture", "database write", 0);
            bool republished = false;
            bool storedKept = false;
            long recoveriesBefore = _store.RecoveryCount;
            bool recovered;
            try
            {
                // A data page that opens but fails on write recovers once inside the store instead of crash-looping (AUDIT P1).
                _store.WriteWithRecovery(() =>
                {
                    republished = false; // a retry after recovery must not inherit the failed attempt's result
                    storedKept = false;
                    // Exact match already in history: that row takes the fresh snapshot and moves to the top instead of a second copy.
                    // Newest main-history row BEFORE the write: the last copy, or the clip Clip itself just pasted/copied.
                    var top = _store.GetRecent(1);
                    long newest = top.Count > 0 ? top[0].Id : 0;
                    var hashes = _store.HashesOf(item);
                    var result = _store.DedupeMoveToTop(item, keepStoredBody: partial, hashes);
                    storedKept = result == DedupeResult.KeptStoredBody; // suppress the warning only when the stored body really stayed
                    republished = result != DedupeResult.Miss && item.Id == newest;
                    if (result == DedupeResult.Miss) _store.InsertWithFormats(item, hashes);
                    _store.EnforceCap(_cfg.MaxItems);
                });
                recovered = _store.RecoveryCount != recoveriesBefore;
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                DiagLog.Write("capture", "database write FAILED (busy/read-only)");
                Skipped?.Invoke("This copy was not saved: the Clip history file is busy. Copy it again.");
                if (_store.RecoveryCount != recoveriesBefore) CorruptionRecovered?.Invoke();
                return;
            }
            finally { write.Dispose(); }
            if (storedKept) partialWarning = null; // nothing was lost: the complete stored body stayed
            if (republished)
            {
                // Same content as the clip already at the top: Outlook and Office re-publish their copy when the
                // selection changes or on paste (OleFlushClipboard), also after Clip's own Enter-paste or Ctrl+C.
                // The row is refreshed; a second toast would announce nothing new.
                DiagLog.Write("capture", $"id {item.Id} re-published by its source: refreshed silently, no toast");
                if (partialWarning != null) Partial?.Invoke(partialWarning);
                if (recovered) CorruptionRecovered?.Invoke();
                return;
            }
            // Already stored: toast/page never read these blobs (paste loads by id); keeping them held the heap after a burst.
            int formats = item.Formats?.Count ?? 0;
            item.Formats = null;
            item.Html = null;
            item.Rtf = null;
            DiagLog.Write("capture", $"stored id {item.Id} {item.Kind}, {item.SizeBytes:N0} bytes, {formats} formats, " +
                $"{(item.Text?.Length ?? 0):N0} chars | copy-to-saved {DiagLog.Ms(_changedAt)} ms");
            Captured?.Invoke(item, toastImage);
            if (partialWarning != null) Partial?.Invoke(partialWarning);
            if (recovered) CorruptionRecovered?.Invoke();

            // After the commit, never inside it: a slow or failed OCR pass can neither delay the capture nor lose the picture.
            if (item.Kind == "image" && item.Image != null)
                _ocr.Enqueue(item.Id, item.Image, (id, text) =>
                {
                    try { _store.SetOcrText(id, text); }
                    catch (Exception) { } // image stays stored; OCR text is optional enrichment
                });
        }

        static string Megabytes(long bytes) => (bytes / BytesPerMb).ToString("0.#");

        public void Dispose()
        {
            _stopping = true;
            _listener.Changed -= OnChanged;
            _listener.Dispose();
            try { _cap.InvokeShutdown(); } catch (InvalidOperationException) { } // already stopped
            // The caller disposes the store after this returns: join so no write is in flight (a read in a sleep ends within 550 ms).
            _thread.Join(3000);
            _ocr.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        static extern int CountClipboardFormats();
    }
}
