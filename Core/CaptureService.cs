using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Interop;

namespace Clip.Core
{
    internal sealed class CaptureService : IDisposable
    {
        readonly ClipboardStore _store;
        readonly Config _cfg;
        readonly ClipboardListener _listener;
        readonly DispatcherTimer _debounce;
        // OCR runs after the capture commits, on one below-normal worker; its result lands back on this thread
        // because the store has a single writer connection (AUDIT-db-logic "never open a second writer").
        readonly OcrService _ocr = new OcrService();
        readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        uint _suppressed;
        int _retries;

        public event Action<ClipboardItem> Captured;

        /// <summary>An image was deliberately not stored (too large); App turns the reason into a toast.</summary>
        public event Action<string> Skipped;

        // Research: reject before decoding anything a bomb could allocate. Format name lives with
        // the clipboard code that reads and writes it (ClipboardFormats.PngFormat).
        const long MaxPixels = 50_000_000;
        const int MaxDimension = 16384;
        const int DebounceMs = 100;
        const int MaxRetries = 2;
        const int ThumbMaxPx = 96;
        const double BytesPerMb = 1048576.0;

        public CaptureService(ClipboardStore store, Config cfg)
        {
            _store = store;
            _cfg = cfg;
            _listener = new ClipboardListener();
            _listener.Changed += OnChanged;
            // Apps publish their formats in several SetClipboardData calls; reading inline can catch a half-populated clipboard.
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Capture(); };
        }

        /// <summary>Our own paste produced this sequence number; never capture it back.</summary>
        public void Suppress(uint seq) => _suppressed = seq;

        /// <summary>Clipboard change: (re)start the debounce so a burst collapses into one read of the final state.</summary>
        internal void OnChanged()
        {
            if (_suppressed != 0 && NativeMethods.GetClipboardSequenceNumber() == _suppressed) return;
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>Reads the clipboard once and stores what it holds.</summary>
        internal void Capture()
        {
            // Re-checked at fire time: a change the debounce already queued may have been our own paste.
            if (_suppressed != 0 && NativeMethods.GetClipboardSequenceNumber() == _suppressed) { _retries = 0; return; } // intentional: own paste never toasts

            foreach (var format in _cfg.IgnoreFormats)
                if (IsClipboardFormatAvailable(NativeMethods.RegisterClipboardFormat(format))) { _retries = 0; return; } // intentional: password-manager opt-out, no history row

            // Gigantic-range guard BEFORE the managed copy: a 10Lx50 Excel range is ~600 MB UTF-16
            // and GetText alone would hitch the UI + risk an OOM. The clipboard keeps the data, so
            // refusing history here still leaves the user's direct paste intact.
            try
            {
                // Excel fast-path first: even asking for the byte size forces Excel to render the
                // delayed formats (10-15 s freeze on a 3M+ cell range), so an over-budget selection
                // skips before the clipboard is touched at all. Any COM hiccup falls through to peek.
                if (ExcelGuard.ShouldSkip(_cfg.MaxTextBytes))
                {
                    _retries = 0;
                    Skipped?.Invoke($"This copy was not saved: too large (over the {Megabytes(_cfg.MaxTextBytes)} MB text limit). Paste directly from the clipboard.");
                    return;
                }
                long peek = ClipboardFormats.PeekUnicodeTextBytes();
                if (LargeClipPolicy.IsTooLargePeek(peek, _cfg.MaxTextBytes))
                {
                    _retries = 0;
                    Skipped?.Invoke($"This copy was not saved: too large (over the {Megabytes(_cfg.MaxTextBytes)} MB text limit). Paste directly from the clipboard.");
                    return;
                }
            }
            catch { } // peek is advisory only; the length checks below still guard

            string text;
            try { text = System.Windows.Clipboard.GetText(); }
            catch { RetryLocked(); return; } // transient lock: re-arm debounce for one bounded retry

            // Length checks run BEFORE Trim: Trim copies a 5 MB range just to test emptiness.
            if (!string.IsNullOrEmpty(text) && LargeClipPolicy.IsTooLarge(text, _cfg.MaxTextBytes))
            {
                _retries = 0;
                Skipped?.Invoke($"This copy was not saved: too large (over the {Megabytes(_cfg.MaxTextBytes)} MB text limit). Paste directly from the clipboard.");
                return;
            }
            // Whitespace-only (e.g. a blank Excel cell, which also carries a cell picture): no history row at all.
            if (!string.IsNullOrEmpty(text) && text.Length < 1000 && text.Trim().Length == 0) { _retries = 0; return; }
            // Text below MinTextLength counts as no text, so a file list or image copied with it is still captured.
            bool hasText = !string.IsNullOrEmpty(text) && !(text.Length < 1000 && text.Trim().Length < _cfg.MinTextLength);

            if (hasText)
            {
                var (app, title) = ForegroundApp.Get();
                var item = new ClipboardItem
                {
                    Kind = "text",
                    Text = text,
                    AppName = app,
                    WindowTitle = title,
                    CapturedAt = ClipboardItem.Stamp(),
                    SizeBytes = Encoding.UTF8.GetByteCount(text)
                };
                if (LargeClipPolicy.IsTextOnly(text))
                {
                    // Large Excel range: text-only, no RTF/HTML read and no format snapshot. Each extra
                    // format forces Excel to render it on its UI thread, which is what froze Excel for
                    // seconds on 50k rows. TSV text still pastes back as a grid. shortcut: row/col shape
                    // is not stored; the toast recomputes it from the body.
                    item.Formats = new System.Collections.Generic.List<(string fmt, byte[] bytes)>(); // marker: Store keeps this empty set, never snapshots
                    StoreTextOnly(item);
                }
                else
                {
                    ReadRichText(item);
                    Store(item);
                }
            }
            else
            {
                // A file copy has no text, so it is checked before the image path. The path list doubles as searchable text.
                var files = TryGetFileList(out bool filesLocked);
                if (filesLocked) { RetryLocked(); return; } // transient lock: re-arm debounce for one bounded retry
                if (files != null)
                {
                    var list = string.Join(Environment.NewLine, files);
                    var (app, title) = ForegroundApp.Get();
                    Store(new ClipboardItem
                    {
                        Kind = "files",
                        Text = list,
                        Uris = list,
                        AppName = app,
                        WindowTitle = title,
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = Encoding.UTF8.GetByteCount(list)
                    });
                    return;
                }

                CaptureImage(); // schedules its own store: decode and hashing run off this thread
            }
        }

        /// <summary>Clipboard file list (CF_HDROP), or null when it holds none.</summary>
        static string[] TryGetFileList(out bool locked)
        {
            locked = false;
            try
            {
                if (!System.Windows.Clipboard.ContainsFileDropList()) return null;
                var paths = System.Windows.Clipboard.GetFileDropList();
                if (paths == null || paths.Count == 0) return null;
                var list = new string[paths.Count];
                paths.CopyTo(list, 0);
                return list;
            }
            catch { locked = true; return null; } // clipboard locked mid-read: caller retries
        }

        /// <summary>Clipboard was locked mid-read: re-arm the debounce once, up to MaxRetries, then drop.</summary>
        void RetryLocked()
        {
            if (_retries < MaxRetries) { _retries++; _debounce.Stop(); _debounce.Start(); }
            else _retries = 0;
        }

        void Store(ClipboardItem item)
        {
            _retries = 0; // a committed read succeeded: the next capture gets a fresh retry budget
            // An image is its own payload. Snapshotting every format again stored the PNG twice and counted
            // Excel's/Windows' huge DIB against MaxItemBytes, which raised a false "not saved" toast on an
            // ordinary screenshot copy. Paste already restores images from the image blob.
            // Null means the clipboard stayed locked. An empty list means it opened and nothing was kept.
            bool formatsUnread = false;
            if (item.Kind != "image")
            {
                // Every original format rides along when it fits the budget: Excel gets Biff12 back, Word RTF/HTML, browsers HTML.
                var dropped = new List<string>();
                var formats = ClipboardFormats.Snapshot(_cfg.MaxItemBytes, dropped, _cfg.IgnoreFormats);
                formatsUnread = formats == null;
                item.Formats = formats ?? new List<(string fmt, byte[] bytes)>();
                if (formatsUnread)
                    Skipped?.Invoke("This copy's original formats were not saved: the clipboard stayed busy.");
                else if (dropped.Count > 0)
                    Skipped?.Invoke($"Part of the copy was not saved: {string.Join(", ", dropped)} over the {Megabytes(_cfg.MaxItemBytes)} MB clip limit");
            }
            try
            {
                // A data page that opens but fails on write recovers once inside the store instead of crash-looping (AUDIT P1).
                _store.WriteWithRecovery(() =>
                {
                    // Exact match already in history: that row takes the fresh snapshot and moves to the top instead of a second copy.
                    // A locked clipboard must not replace a good earlier copy's formats with nothing.
                    if (!_store.TryDedupeMoveToTop(item, keepStoredBody: formatsUnread))
                        _store.InsertWithFormats(item);
                    _store.EnforceCap(_cfg.MaxItems);
                });
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                // A busy or read-only database must never take the shell down (the provider would block for its
                // command timeout, then escape the dispatcher). The copy is simply skipped and the user is told.
                Skipped?.Invoke("This clip was not saved: the database is busy. Try copying it again.");
                return;
            }
            Captured?.Invoke(item);

            // After the transaction, never inside it: a skipped capture never reaches Store, and a slow or failed
            // OCR pass can neither delay the capture nor lose the picture. Dedupe returns the existing row, whose
            // text is simply rewritten with the same result.
            if (item.Kind == "image" && item.Image != null)
                _ocr.Enqueue(item.Id, item.Image, (id, text) => WriteOcr(id, text));
        }

        /// <summary>
        /// Large-range write: the Formats list is already the empty marker, so no snapshot runs and no
        /// dropped-formats toast fires. Dedupe still moves an exact re-copy to the top.
        /// </summary>
        void StoreTextOnly(ClipboardItem item)
        {
            _retries = 0;
            try
            {
                _store.WriteWithRecovery(() =>
                {
                    if (!_store.TryDedupeMoveToTop(item))
                        _store.InsertWithFormats(item);
                    _store.EnforceCap(_cfg.MaxItems);
                });
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                Skipped?.Invoke("This clip was not saved: the database is busy. Try copying it again.");
                return;
            }
            Captured?.Invoke(item);
        }

        /// <summary>Marshals an OCR result to the UI thread, the store's one writer; an optional write never throws.</summary>
        void WriteOcr(long id, string text)
        {
            try
            {
                _ui.BeginInvoke(new Action(() =>
                {
                    try { _store.SetOcrText(id, text); }
                    catch (Exception) { } // image stays stored; OCR text is optional enrichment
                }));
            }
            catch (InvalidOperationException) { } // app shutting down: the capture itself is already committed
        }

        /// <summary>CF_HTML carries its Version:/StartHTML header; stored verbatim so paste-back round-trips.</summary>
        static void ReadRichText(ClipboardItem item)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsData(System.Windows.DataFormats.Rtf))
                    item.Rtf = System.Windows.Clipboard.GetData(System.Windows.DataFormats.Rtf) as string;
                if (System.Windows.Clipboard.ContainsData(System.Windows.DataFormats.Html))
                    item.Html = System.Windows.Clipboard.GetData(System.Windows.DataFormats.Html) as string;
            }
            catch { } // locked mid-read; the plain text is still worth keeping
        }

        /// <summary>
        /// Image-only capture. The clipboard is read here (it needs this thread); decode, thumbnail,
        /// DIB re-encode and SHA-256 run on a worker so a 5 MB screenshot cannot freeze an open popup.
        /// </summary>
        void CaptureImage()
        {
            byte[] png = null;
            BitmapSource src = null;

            try
            {
                if (System.Windows.Clipboard.ContainsData(ClipboardFormats.PngFormat))
                    png = (System.Windows.Clipboard.GetData(ClipboardFormats.PngFormat) as MemoryStream)?.ToArray();
            }
            catch { } // locked mid-read; the DIB fallback below may still work
            if (png != null && !HasPngSignature(png)) png = null;

            if (png != null)
            {
                if (png.Length > _cfg.MaxImageBytes)
                {
                    _retries = 0;
                    Skipped?.Invoke($"Image skipped: {Megabytes(png.Length)} MB over the {Megabytes(_cfg.MaxImageBytes)} MB limit");
                    return;
                }
                // Header-only dimension read: a 30000x30000 PNG is rejected before a single pixel is decoded.
                if (HeaderTooLarge(png, out var reason))
                {
                    _retries = 0;
                    Skipped?.Invoke(reason);
                    return;
                }
            }
            else
            {
                try
                {
                    if (!System.Windows.Clipboard.ContainsImage()) { _retries = 0; return; } // intentional: empty clipboard holds no image
                    src = System.Windows.Clipboard.GetImage();
                }
                catch { RetryLocked(); return; } // transient lock: re-arm debounce for one bounded retry
                if (src == null) { RetryLocked(); return; } // null after ContainsImage true: lock race, retry

                if (src.PixelWidth > MaxDimension || src.PixelHeight > MaxDimension ||
                    (long)src.PixelWidth * src.PixelHeight > MaxPixels)
                {
                    _retries = 0;
                    Skipped?.Invoke("Image skipped: too large");
                    return;
                }
                if (src.CanFreeze) src.Freeze(); // a frozen bitmap is safe to read on the worker
            }

            var (app, title) = ForegroundApp.Get();
            string at = ClipboardItem.Stamp();
            long limit = _cfg.MaxImageBytes;
            byte[] source = png;
            BitmapSource bitmap = src;
            Task.Run(() => BuildImage(source, bitmap, app, title, at, limit)).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion || task.Result == null) return;
                var item = task.Result;
                // Both this continuation's Store and the store's Dispose run on the UI thread, so a queued
                // write either lands before the close or is dropped by the dispatcher; it cannot interleave.
                try { _ui.BeginInvoke(new Action(() => Store(item))); }
                catch (InvalidOperationException) { } // app shutting down: the capture is simply not stored
            }, TaskScheduler.Default);
        }

        /// <summary>Worker half of an image capture: decode, thumbnail, DIB encode and hash.</summary>
        ClipboardItem BuildImage(byte[] png, BitmapSource src, string app, string title, string at, long limit)
        {
            // GetImage gives a bitmap, not a PNG: the encode (and its size check) is the worker's job.
            if (png == null)
            {
                png = EncodePng(src);
                if (!WithinLimit(png, limit))
                {
                    RaiseSkipped($"Image skipped: {Megabytes(png?.Length ?? 0)} MB over the {Megabytes(limit)} MB limit");
                    return null;
                }
            }

            if (src == null)
            {
                src = DecodePng(png);
                if (src == null) return null;
            }

            var thumb = EncodePng(Thumbnail(src, ThumbMaxPx)) ?? png;
            return new ClipboardItem
            {
                Kind = "image",
                Image = png,
                Thumb = thumb,
                ImageHash = Convert.ToHexString(SHA256.HashData(png)),
                AppName = app,
                WindowTitle = title,
                CapturedAt = at,
                SizeBytes = png.Length
            };
        }

        /// <summary>A skip noticed on the worker still toasts on the UI thread.</summary>
        void RaiseSkipped(string reason)
        {
            try { _ui.BeginInvoke(new Action(() => Skipped?.Invoke(reason))); }
            catch (InvalidOperationException) { } // app shutting down
        }

        internal static bool WithinLimit(byte[] png, long maxBytes) => png != null && png.Length <= maxBytes;

        /// <summary>Header check only: BitmapDecoder with no caching reads the frame size without decoding pixels.</summary>
        internal static bool HeaderTooLarge(byte[] png, out string reason)
        {
            reason = null;
            try
            {
                using var ms = new MemoryStream(png);
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var frame = decoder.Frames[0];
                if (frame.PixelWidth > MaxDimension || frame.PixelHeight > MaxDimension ||
                    (long)frame.PixelWidth * frame.PixelHeight > MaxPixels)
                {
                    reason = "Image skipped: too large";
                    return true;
                }
            }
            catch
            {
                reason = "Image skipped: unreadable image";
                return true;
            }
            return false;
        }

        static bool HasPngSignature(byte[] bytes) =>
            bytes != null && bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

        static string Megabytes(long bytes) => (bytes / BytesPerMb).ToString("0.#");

        static BitmapSource DecodePng(byte[] png)
        {
            try
            {
                using var ms = new MemoryStream(png);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; } // not a decodable PNG; the caller treats it as "no image"
        }

        internal static byte[] EncodePng(BitmapSource src)
        {
            if (src == null) return null;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        /// <summary>Aspect-preserving downscale so the LARGER dimension fits max; never upscales.</summary>
        internal static BitmapSource Thumbnail(BitmapSource src, int max)
        {
            if (src == null || src.PixelWidth <= 0 || src.PixelHeight <= 0) return null;
            if (src.CanFreeze) src.Freeze();
            int larger = Math.Max(src.PixelWidth, src.PixelHeight);
            if (larger <= max) return src;
            double scale = (double)max / larger;
            var scaled = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            scaled.Freeze();
            return scaled;
        }

        public void Dispose()
        {
            _debounce.Stop();
            _listener.Changed -= OnChanged;
            _listener.Dispose();
            _ocr.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsClipboardFormatAvailable(uint format);
    }
}
