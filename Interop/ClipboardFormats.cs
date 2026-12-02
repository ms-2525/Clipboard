using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>
    /// Snapshots every HGLOBAL clipboard format so a paste can hand the target app exactly what it
    /// originally got (Excel Biff12, Word RTF/HTML, browser HTML, ...). No per-app special cases.
    /// </summary>
    internal static partial class ClipboardFormats
    {
        // Standard, pre-registered ids that carry real data. Names follow Ditto's format list. The names
        // matter twice: a known id is read, and a budget/read refusal can name what was not kept instead of
        // dropping audio, ink, TIFF or SYLK silently.
        static readonly Dictionary<uint, string> StandardNames = new Dictionary<uint, string>
        {
            [1] = "Text",                       // CF_TEXT
            [4] = "SymbolicLink",               // CF_SYLK
            [5] = "Dif",
            [6] = "Tiff",
            [7] = "OemText",
            [8] = "DeviceIndependentBitmap",    // CF_DIB
            [10] = "PenData",
            [11] = "Riff",
            [12] = "WaveAudio",
            [13] = "UnicodeText",               // CF_UNICODETEXT
            [15] = "FileDrop",                  // CF_HDROP
            [16] = "Locale",                    // CF_LOCALE
            [17] = "DeviceIndependentBitmapV5"  // CF_DIBV5
        };

        // Only true GDI handle types are unreadable as HGLOBAL; CF_DIB/CF_DIBV5 are HGLOBAL-backed and must be stored.
        static readonly uint[] HandleTypes = { 2, 3, 9, 14 }; // CF_BITMAP, CF_METAFILEPICT, CF_PALETTE, CF_ENHMETAFILE

        // Seeded from Config so the two lists cannot drift; Snapshot prefers the caller's live list when given.
        static readonly HashSet<string> Ignored = new HashSet<string>(new Config().IgnoreFormats, StringComparer.OrdinalIgnoreCase);

        internal const string PngFormat = "PNG";

        // The read side (capture snapshot) retries immediately and never sleeps: it runs on the UI thread and
        // falls back to the capture's own debounce retry.
        const int RetryAttempts = 5;

        /// <summary>
        /// The write side's waits between attempts: short first (a competing reader usually lets go within a few
        /// ms), 500 ms in total. Our own capture snapshot can hold the clipboard open while Excel renders, so five
        /// immediate retries (a few microseconds) used to lose a paste that a wait of 100 ms would have saved.
        /// </summary>
        internal static readonly int[] RetryDelaysMs = { 5, 10, 20, 40, 80, 120, 225 };

        /// <summary>
        /// OLE plumbing that no read of ours consumes, and which is expensive to ask for: a producer
        /// renders each of these on demand, on its own UI thread, the moment we call GetClipboardData.
        /// Measured on a plain Excel range copy: The full format pass cost 1077 ms of Excel's time, of
        /// which ShadowWorkbook alone was 706 ms; dropping just this set took the same copy to 237 ms.
        /// The data itself is OLE object/link metadata (native storage, the embed, its descriptor), never
        /// the cell grid: paste fidelity rides on Biff, HTML, RTF and text, which are all still stored.
        /// </summary>
        static readonly HashSet<string> OlePlumbing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DataObject",            // CFSTR_EMBEDDEDOBJECT-style wrapper; OLE asks the owner for the real target
            "ShadowWorkbook",       // Excel's OLE shadow: the single most expensive render (measured 474-706 ms)
            "Embed Source",         // the embedded OLE object (Excel's native workbook stream)
            "Native",
            "Package",
            "Object Descriptor",    // OLE1 object metadata
            "OwnerLink",
            "ObjectLink",
            "Link",
            "Link Source",
            "Link Source Descriptor",
            "Ole Private Data",
        };

        /// <summary>
        /// When the copy carries Biff12 (an Excel range), these are older or picture renderings of the same
        /// cells. Each one is rendered on Excel's UI thread when asked for, so they are never asked for: Excel
        /// pastes back from Biff12, other apps from HTML/RTF/CSV/text, which are all still kept.
        /// </summary>
        static readonly HashSet<string> SheetDuplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Biff8", "Biff5", "SymbolicLink", "Dif", "XML Spreadsheet",
            "DeviceIndependentBitmap", "DeviceIndependentBitmapV5", // synthesized from a bitmap Excel must draw
        };

        /// <summary>
        /// UTF-16 byte size of the current CF_UNICODETEXT without copying it, or -1 when there is
        /// none / the clipboard stayed locked. Lets the capture refuse a 10L-row range BEFORE
        /// Clipboard.GetText allocates a 600 MB string that would hitch the UI and risk an OOM.
        /// Still forces Excel's one delayed render, but avoids the managed copy plus every extra
        /// format render the snapshot would then trigger.
        /// </summary>
        public static long PeekUnicodeTextBytes()
        {
            if (!OpenWithRetry()) return -1; // locked for the whole window: caller falls back to GetText
            try
            {
                IntPtr handle = GetClipboardData(13); // CF_UNICODETEXT
                if (handle == IntPtr.Zero) return -1;
                ulong size = GlobalSize(handle).ToUInt64();
                return size == 0 || size > int.MaxValue ? -1 : (long)size;
            }
            finally { CloseClipboard(); }
        }

        /// <summary>
        /// Every kept format, an empty list when the clipboard opened and nothing was kept, or null when it
        /// stayed locked for the whole retry window. Null is not "plain text": the caller still has the words
        /// and must not treat the miss as an empty format set.
        /// </summary>
        public static List<(string fmt, byte[] bytes)> Snapshot(long maxBytes, List<string> dropped = null, IEnumerable<string> ignored = null)
        {
            if (!OpenWithRetry()) return null; // clipboard stayed locked for the whole window
            try { return SnapshotOpen(maxBytes, dropped, ignored); }
            finally { CloseClipboard(); }
        }

        /// <summary>The snapshot body for a caller that already holds the clipboard open (the capture thread's one session).</summary>
        internal static List<(string fmt, byte[] bytes)> SnapshotOpen(long maxBytes, List<string> dropped, IEnumerable<string> ignored)
        {
            var result = new List<(string fmt, byte[] bytes)>();
            {
                long total = 0;
                var skip = ignored != null
                    ? new HashSet<string>(ignored, StringComparer.OrdinalIgnoreCase)
                    : Ignored;
                bool sheet = IsClipboardFormatAvailable(NativeMethods.RegisterClipboardFormat("Biff12"));
                for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
                {
                    if (IsSkippedType(f)) continue;
                    string name = FormatName(f);
                    if (name == null || skip.Contains(name)) continue;
                    // Before GetClipboardData: that call is what makes the owner render the format.
                    if (OlePlumbing.Contains(name)) continue;
                    if (sheet && SheetDuplicates.Contains(name)) continue;

                    // Size first: a 100 MB audio blob must be refused by the budget, never copied into memory
                    // only to be thrown away.
                    IntPtr handle = GetClipboardData(f);
                    if (handle == IntPtr.Zero) continue;
                    ulong declared = GlobalSize(handle).ToUInt64();
                    if (declared == 0 || declared > int.MaxValue) continue; // not HGLOBAL-backed
                    if (total + (long)declared > maxBytes)
                    {
                        // Budget guard: drop this blob, keep the rest, and let the caller name it.
                        if (dropped != null && !dropped.Contains(name)) dropped.Add(name);
                        continue;
                    }

                    var bytes = ReadGlobal(handle);
                    if (bytes == null || bytes.Length == 0) continue;
                    total += bytes.Length;
                    result.Add((name, bytes));
                }
            }
            return result;
        }

        /// <summary>
        /// Puts the stored format set back on the clipboard as raw HGLOBALs. False when nothing was written
        /// or the write did not land, so a caller can refuse an action instead of using whatever the
        /// clipboard held before.
        ///
        /// The formats are written exactly as captured, with two exceptions that must be translated:
        /// <c>UnicodeText</c> stays a string blob readers ask for by name, and <c>FileDrop</c> is decoded back
        /// to a path list. Nothing else is added — see <see cref="RestoreRaw"/> for why WPF's DataObject is
        /// deliberately not used (it re-introduced OLE offers and degraded Excel grid paste to one cell).
        ///
        /// <see cref="OlePlumbing"/> is never replayed: we can only write a plain memory blob where an OLE
        /// server expects a real compound-file object, and offering one that cannot be parsed is worse than
        /// not offering it at all.
        /// </summary>
        public static bool Restore(List<(string fmt, byte[] bytes)> formats)
        {
            if (formats == null || formats.Count == 0) return false;

            string primary = null;
            foreach (var (fmt, bytes) in formats)
            {
                if (string.IsNullOrEmpty(fmt) || bytes == null || bytes.Length == 0) continue;
                if (OlePlumbing.Contains(fmt)) continue;
                primary ??= fmt; // the first storable format is the one a reader asks for first
            }
            if (primary == null) return false;
            return RestoreRaw(formats, primary);
        }

        /// <summary>
        /// Writes the stored formats as raw HGLOBALs — the only way to put back exactly what we captured.
        ///
        /// WPF's DataObject is not used here on purpose. A DataObject always registers its own "DataObject"
        /// marker, wraps everything in OLE private data, and re-packages each value as a stream; that is how
        /// an "Embed Source" offer appeared on the clipboard even though we never asked to write one. Excel
        /// prefers an offered embedded object over Biff12, could not parse ours, and pasted only the text
        /// plane — one cell instead of the copied range (reproduced on the raw clipboard).
        ///
        /// Returns false when the clipboard could not be taken or nothing was written, so a caller can
        /// refuse the action instead of pasting whatever was there before.
        /// </summary>
        static bool RestoreRaw(List<(string fmt, byte[] bytes)> formats, string expected)
        {
            // Names an app never needs to be told twice, and which we cannot honestly reconstruct.
            if (!WithClipboardRetry(() =>
                {
                    if (!OpenClipboard(ThreadOwner())) throw new COMException("clipboard busy");
                    try
                    {
                        // A fresh clipboard: no leftovers from whatever the previous owner wrote.
                        if (!EmptyClipboard()) throw new COMException("EmptyClipboard failed");
                        // Marker first, as Ditto does: lets Clip recognise (and ignore) its own write.
                        uint marker = NativeMethods.RegisterClipboardFormat("Clipboard Viewer Ignore");
                        if (marker != 0) WriteGlobal(marker, Encoding.ASCII.GetBytes("Ignore"));
                        MarkPrivateOnRawClipboard();
                        foreach (var (fmt, bytes) in formats)
                        {
                            if (string.IsNullOrEmpty(fmt) || bytes == null || bytes.Length == 0) continue;
                            if (OlePlumbing.Contains(fmt)) continue;
                            uint id = FormatId(fmt);
                            if (id == 0) continue;
                            if (!WriteGlobal(id, bytes)) throw new COMException("SetClipboardData failed for " + fmt);
                        }
                    }
                    finally { CloseClipboard(); }
                }))
                return false;

            // Prove the write landed where the caller expects it. No clipboard open and no OLE call: neither can sleep or fail.
            return IsPresent(expected);
        }

        /// <summary>Is the named format on the clipboard right now? A pure availability query: no open, no wait.</summary>
        static bool IsPresent(string fmt)
        {
            uint id = FormatId(fmt);
            return id != 0 && IsClipboardFormatAvailable(id);
        }

        /// <summary>One open/close probe, no waiting: false while another process owns the clipboard.</summary>
        internal static bool IsFree()
        {
            if (!OpenClipboard(ThreadOwner())) return false;
            CloseClipboard();
            return true;
        }

        /// <summary>
        /// One format onto the open clipboard as an HGLOBAL. Ownership of the handle passes to the clipboard
        /// on success, so it must not be freed here (only on failure).
        /// </summary>
        static bool WriteGlobal(uint id, byte[] bytes)
        {
            if (id == 0 || bytes == null) return false;
            // CF_UNICODETEXT / CF_TEXT are NUL-terminated by contract. A capture normally already carries
            // the terminator (a 187-character clip measures 376 bytes), but a blob that does not would have
            // its last character overwritten by the NUL the clipboard adds — observed as a final "\n"
            // arriving as "\0". Guarantee the terminator here instead of relying on the producer.
            if (id == 13 && (bytes.Length < 2 || bytes[bytes.Length - 1] != 0 || bytes[bytes.Length - 2] != 0))
                bytes = Append(bytes, 0, 0);
            else if (id == 1 && (bytes.Length == 0 || bytes[bytes.Length - 1] != 0))
                bytes = Append(bytes, 0);

            IntPtr handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)Math.Max(1, bytes.Length));
            if (handle == IntPtr.Zero) return false;
            try
            {
                IntPtr target = GlobalLock(handle);
                if (target == IntPtr.Zero) { GlobalFree(handle); return false; }
                try { Marshal.Copy(bytes, 0, target, bytes.Length); }
                finally { GlobalUnlock(handle); }

                if (SetClipboardData(id, handle) == IntPtr.Zero) { GlobalFree(handle); return false; }
                return true; // the clipboard owns the handle now
            }
            catch
            {
                GlobalFree(handle);
                return false;
            }
        }

        static byte[] Append(byte[] bytes, params byte[] extra)
        {
            var result = new byte[bytes.Length + extra.Length];
            Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
            Buffer.BlockCopy(extra, 0, result, bytes.Length, extra.Length);
            return result;
        }

        /// <summary>
        /// A stored format name back to the format id to write.
        ///
        /// This must not be a plain RegisterClipboardFormat call: registering "UnicodeText" creates a CUSTOM
        /// format, not CF_UNICODETEXT (13), and a reader that asks for the standard id would find nothing.
        /// The standard names we store therefore map back to their registered ids; everything else (Biff12,
        /// "HTML Format", RTF, Chromium's formats) really is a registered name.
        /// </summary>
        static uint FormatId(string name)
        {
            // Reverse lookup of the capture table, so every standard name read is written back to its own id.
            foreach (var pair in StandardNames)
                if (pair.Value == name) return pair.Key;
            return NativeMethods.RegisterClipboardFormat(name);
        }

        /// <summary>
        /// The one home for the clipboard-busy policy: another process owning the clipboard rejects a write for a few
        /// ms. Waits <see cref="RetryDelaysMs"/> between attempts (500 ms in all) and logs each retry; false after the
        /// window, leaving the previous clipboard content in place. Async callers probe with <see cref="IsFree"/> first.
        /// </summary>
        internal static bool WithClipboardRetry(Action set)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    set();
                    return true;
                }
                catch (COMException ex)
                {
                    if (attempt >= RetryDelaysMs.Length) return false;
                    DiagLog.Write("clipboard", $"write retry {attempt + 1}/{RetryDelaysMs.Length} in {RetryDelaysMs[attempt]} ms: {ex.Message}");
                    System.Threading.Thread.Sleep(RetryDelaysMs[attempt]);
                }
            }
        }

        /// <summary>
        /// Writes, then reads the expected format back: a returned write can still have dropped the data, and
        /// a paste must never inject a chord over the previous clipboard content.
        /// </summary>
        internal static bool Write(Action set, string expectedFormat)
        {
            // One attempt: every caller passes WPF's SetDataObject, which already retries for ~2 s; wrapping it
            // in our own 5x loop could freeze the UI thread for ~10 s while another app holds the clipboard.
            try { set(); }
            catch (COMException) { return false; } // still owned by another process after WPF's own retries
            return IsPresent(expectedFormat);
        }

        // ---- background clipboard writes --------------------------------------------

        /// <summary>
        /// Dedicated STA thread with its own message loop for clipboard WRITES. WPF's SetDataObject requires STA,
        /// and both it and the raw Win32 session can block for ~2 s while another app holds the clipboard, so no
        /// write may run on the UI thread (Ctrl+C froze the popup for up to 500 ms). Callers read the DB on a worker,
        /// await <see cref="OnWriterAsync{T}"/> for the write, and marshal the reply back with OnUi.
        /// </summary>
        static Dispatcher _writer;

        static readonly object WriterGate = new object();

        static Dispatcher Writer
        {
            get
            {
                var ready = Volatile.Read(ref _writer);
                if (ready != null) return ready;
                lock (WriterGate)
                {
                    if (_writer != null) return _writer;
                    using var started = new ManualResetEventSlim(false);
                    Dispatcher disp = null;
                    var thread = new Thread(() =>
                    {
                        disp = Dispatcher.CurrentDispatcher;
                        started.Set();
                        Dispatcher.Run();
                    })
                    { IsBackground = true, Name = "Clip clipboard writes" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    started.Wait(); // the worker never takes WriterGate, so this cannot deadlock
                    return _writer = disp;
                }
            }
        }

        /// <summary>Runs a clipboard write on the writer STA and returns its result; never touches the UI thread.</summary>
        internal static Task<T> OnWriterAsync<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Writer.BeginInvoke(new Action(() =>
                {
                    try { done.SetResult(work()); }
                    catch (Exception ex) { done.SetException(ex); }
                }));
            }
            catch (Exception ex) { done.SetException(ex); } // shutting down: the caller reports the failure
            return done.Task;
        }

        /// <summary>The clipboard's change counter: lets the capture hook prove a write was Clip's own.</summary>
        internal static uint SequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

        /// <summary>
        /// Keeps Clip's own write out of Win+V and the cloud clipboard. Windows reads these two custom
        /// formats as a DWORD; zero opts out. Best-effort: a format the OS ignores costs nothing.
        /// </summary>
        static void MarkPrivateOnRawClipboard()
        {
            WritePrivacyDword("CanIncludeInClipboardHistory");
            WritePrivacyDword("CanUploadToCloudClipboard");
        }

        static void WritePrivacyDword(string name)
        {
            uint id = NativeMethods.RegisterClipboardFormat(name);
            if (id != 0) WriteGlobal(id, new byte[4]);
        }

        /// <summary>Same opt-out markers for a WPF DataObject write (text, rich text, images).</summary>
        internal static void MarkPrivate(System.Windows.DataObject data)
        {
            if (data == null) return;
            data.SetData("Clipboard Viewer Ignore", new MemoryStream(Encoding.ASCII.GetBytes("Ignore")));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        }

        /// <summary>Plain text with the privacy markers; the copy/plain-paste path uses this instead of SetText.</summary>
        internal static bool WriteText(string text)
        {
            var data = new System.Windows.DataObject();
            data.SetData(System.Windows.DataFormats.UnicodeText, text ?? "");
            MarkPrivate(data);
            return Write(() => System.Windows.Clipboard.SetDataObject(data, true), System.Windows.DataFormats.UnicodeText);
        }

        /// <summary>Registered formats start at 0xC000; below that only the known standard ids have names.</summary>
        static string FormatName(uint format)
        {
            if (format < 0xC000) return StandardNames.TryGetValue(format, out var known) ? known : null;
            var sb = new StringBuilder(256);
            int n = GetClipboardFormatName(format, sb, sb.Capacity);
            return n > 0 ? sb.ToString(0, n) : null;
        }

        /// <summary>GDI handle types and the CF_DSP* (display-only rendering) range cannot be read as HGLOBAL.</summary>
        static bool IsSkippedType(uint f) => Array.IndexOf(HandleTypes, f) >= 0 || (f >= 0x81 && f <= 0x8E);

        static byte[] ReadGlobal(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            ulong size = GlobalSize(h).ToUInt64();
            if (size == 0 || size > int.MaxValue) return null; // not HGLOBAL-backed
            var ptr = GlobalLock(h);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[(int)size];
                Marshal.Copy(ptr, bytes, 0, (int)size);
                return bytes;
            }
            finally { GlobalUnlock(h); }
        }

        static bool OpenWithRetry()
        {
            for (int attempt = 0; attempt < RetryAttempts; attempt++)
            {
                if (OpenClipboard(ThreadOwner())) return true;
            }
            return false;
        }

        const uint GMEM_MOVEABLE = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        static extern uint EnumClipboardFormats(uint format);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClipboardFormatName(uint format, StringBuilder lpszFormatName, int cchMaxCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll")]
        static extern UIntPtr GlobalSize(IntPtr hMem);

        [DllImport("kernel32.dll")]
        static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    }
}
