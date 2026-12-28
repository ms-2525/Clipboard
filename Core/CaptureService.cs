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
    /// Clipboard capture. A dedicated STA thread with its own message loop owns ALL of it: the debounce, the one raw
    /// clipboard session, Excel's COM guard, PNG/thumbnail/hash work, the store write and the OCR hand-off. The UI
    /// thread only hears <see cref="Captured"/> / <see cref="Skipped"/> (raised on the capture thread; the subscriber
    /// marshals) and shows the toast. Captures run one at a time and a newer change supersedes the one in flight.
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

        /// <summary>A mid-session database recovery finished; always raised after Captured/Skipped for that save.</summary>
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

        /// <summary>Opens the clipboard, waiting out another app's hold with the bounded backoff; false when superseded or refused.</summary>
        /// <summary>
        /// A paste/copy is writing the clipboard: yield now and re-check after the next debounce tick instead of
        /// dropping the copy, so a write that never lands still leaves the owner's copy captured.
        /// </summary>
        bool DeferForWrite()
        {
            if (!ClipboardPriority.WriteWaiting) { _deferredForWrite = false; return false; }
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

        string TooLarge() =>
            $"This copy was not saved: it is over the {Megabytes(_cfg.MaxTextBytes)} MB text limit. It is still on the clipboard, so Ctrl+V still pastes it.";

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
                Skipped?.Invoke(TooLarge());
                return;
            }
            if (Superseded(generation)) return;

            // Allocated before the open so a failure here cannot leave the clipboard held open by this thread.
            // Names only: sizes are filled from reads below; a second size query would make Excel render each format again.
            var seen = DiagLog.Enabled ? new List<FormatSize>() : null;
            if (!OpenWithBackoff(generation)) return;
            ClipboardItem item = null;
            BitmapSource image = null;
            byte[] rawImage = null;
            List<string> dropped = null;
            long opened = Stopwatch.GetTimestamp();
            try
            {
                if (seen != null) ClipboardFormats.ListNames(seen);
                if (DeferForWrite()) return;
                if (OptedOutOpen()) return; // intentional: the copying app said 0 = keep out of clipboard history
                if (LargeClipPolicy.IsTooLargePeek(ClipboardFormats.SizeOpen(13), _cfg.MaxTextBytes)) { Skipped?.Invoke(TooLarge()); return; }
                string text = ClipboardFormats.ReadTextOpen();
                if (text != null) ClipboardFormats.Note(seen, "UnicodeText", Encoding.Unicode.GetByteCount(text));
                // Length checks run BEFORE Trim: Trim copies a 5 MB range just to test emptiness.
                if (!string.IsNullOrEmpty(text) && LargeClipPolicy.IsTooLarge(text, _cfg.MaxTextBytes)) { Skipped?.Invoke(TooLarge()); return; }
                // Whitespace-only (e.g. a blank Excel cell, which also carries a cell picture) is not a text row,
                // but its image/files payload must still be captured instead of dropping the whole copy.
                bool blankText = !string.IsNullOrEmpty(text) && string.IsNullOrWhiteSpace(text);
                // Text below MinTextLength counts as no text, so a file list or image copied with it is still captured.
                bool hasText = !string.IsNullOrEmpty(text) && !blankText && !(text.Length < 1000 && text.Trim().Length < _cfg.MinTextLength);

                // One retry narrows the yield race: SnapshotOpen can abort because WriteWaiting briefly turned true
                // and cleared before DeferForWrite re-checked, while we still hold the clipboard open.
                List<(string fmt, byte[] bytes)> SnapshotWithRetry(List<string> dropList)
                {
                    for (int tries = 0; tries < 2; tries++)
                    {
                        var snap = ClipboardFormats.SnapshotOpen(_cfg.MaxItemBytes, dropList, _cfg.IgnoreFormats, seen,
                            () => ClipboardPriority.WriteWaiting || Superseded(generation));
                        if (snap != null) return snap;
                        if (Superseded(generation) || ClipboardPriority.WriteWaiting) return null;
                    }
                    return null;
                }

                if (hasText)
                {
                    item = NewItem("text", text);
                    if (LargeClipPolicy.IsTextOnly(text))
                    {
                        // Large Excel range: text-only. Each extra format forces Excel to render it on its UI thread.
                        // shortcut: row/col shape is not stored; the toast recomputes it from the body.
                        item.Formats = new List<(string fmt, byte[] bytes)>(); // marker: the store keeps this empty set
                    }
                    else
                    {
                        dropped = new List<string>();
                        // One pass: HTML and RTF come out of the same snapshot instead of a second render.
                        // Null means a paste started waiting: yield the clipboard now rather than finish for seconds.
                        item.Formats = SnapshotWithRetry(dropped);
                        if (item.Formats == null)
                        {
                            if (DeferForWrite()) return;
                            DiagLog.Write("capture", "dropped: a newer copy arrived during the read");
                            return;
                        }
                        item.Rtf = ClipboardFormats.BlobText(item.Formats, "Rich Text Format", Encoding.ASCII);
                        item.Html = HtmlInlineImages.Inline(ClipboardFormats.BlobText(item.Formats, "HTML Format", Encoding.UTF8));
                    }
                }
                else
                {
                    // A file copy has no text, so it is checked before the image path. The path list doubles as searchable text.
                    var files = ClipboardFormats.ReadFilesOpen();
                    if (files != null)
                    {
                        string list = string.Join(Environment.NewLine, files);
                        // The path list rides in every list row (uris): a 100k-file copy must obey the text budget too.
                        if (LargeClipPolicy.IsTooLarge(list, _cfg.MaxTextBytes)) { Skipped?.Invoke(TooLarge()); return; }
                        item = NewItem("files", list);
                        item.Uris = list;
                        // Snapshot the file payload too (CF_HDROP + Explorer's formats) so paste puts files back on the
                        // clipboard, not just their paths. The text branch already does the same one-pass snapshot.
                        dropped = new List<string>();
                        item.Formats = SnapshotWithRetry(dropped);
                        if (item.Formats == null)
                        {
                            if (DeferForWrite()) return;
                            DiagLog.Write("capture", "dropped: a newer copy arrived during the file read");
                            return;
                        }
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
            // A newer copy landed while this one was read: it owns the clipboard now and its debounce already runs.
            if (Superseded(generation)) { DiagLog.Write("capture", "dropped: a newer copy arrived during the read"); return; }
            Save(item, image, dropped);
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
                SizeBytes = Encoding.UTF8.GetByteCount(text)
            };
        }

        /// <summary>Write + toast hand-off, all on the capture thread; the store takes its own lock.</summary>
        void Save(ClipboardItem item, BitmapSource toastImage, List<string> dropped)
        {
            // Raised after the capture toast so the warning is the last card on screen, not overwritten by it.
            string partialWarning = dropped != null && dropped.Count > 0
                ? $"Part of this copy was not saved: some of its formats were over the {Megabytes(_cfg.MaxItemBytes)} MB limit, so pasting it may lose formatting."
                : null;
            var write = DiagLog.Step("capture", "database write", 0);
            bool republished = false;
            long recoveriesBefore = _store.RecoveryCount;
            bool recovered;
            try
            {
                // A data page that opens but fails on write recovers once inside the store instead of crash-looping (AUDIT P1).
                _store.WriteWithRecovery(() =>
                {
                    republished = false; // a retry after recovery must not inherit the failed attempt's result
                    // Exact match already in history: that row takes the fresh snapshot and moves to the top instead of a second copy.
                    // Newest main-history row BEFORE the write: the last copy, or the clip Clip itself just pasted/copied.
                    var top = _store.GetRecent(1);
                    long newest = top.Count > 0 ? top[0].Id : 0;
                    if (_store.TryDedupeMoveToTop(item)) republished = item.Id == newest;
                    else _store.InsertWithFormats(item);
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
            if (republished)
            {
                // Same content as the clip already at the top: Outlook and Office re-publish their copy when the
                // selection changes or on paste (OleFlushClipboard), also after Clip's own Enter-paste or Ctrl+C.
                // The row is refreshed; a second toast would announce nothing new.
                DiagLog.Write("capture", $"id {item.Id} re-published by its source: refreshed silently, no toast");
                if (partialWarning != null) Skipped?.Invoke(partialWarning);
                if (recovered) CorruptionRecovered?.Invoke();
                return;
            }
            // Already in the database. The toast and the page keep this object and never read these blobs;
            // paste loads them by id. Leaving them here held the heap after a burst of formatted copies.
            int formats = item.Formats?.Count ?? 0;
            item.Formats = null;
            item.Html = null;
            item.Rtf = null;
            DiagLog.Write("capture", $"stored id {item.Id} {item.Kind}, {item.SizeBytes:N0} bytes, {formats} formats, " +
                $"{(item.Text?.Length ?? 0):N0} chars | copy-to-saved {DiagLog.Ms(_changedAt)} ms");
            Captured?.Invoke(item, toastImage);
            if (partialWarning != null) Skipped?.Invoke(partialWarning);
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
