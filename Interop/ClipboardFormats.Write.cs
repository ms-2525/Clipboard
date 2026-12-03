using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>The write side: putting a clip back on the clipboard, the writer STA, and the slow-write diagnostics.</summary>
    internal static partial class ClipboardFormats
    {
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
            long begun = Stopwatch.GetTimestamp();
            uint owner = DiagLog.Enabled ? ClipboardOwnerPid() : 0; // before EmptyClipboard hands ownership to us
            long openMs = 0, emptyMs = 0, setMs = 0;
            int attempts = 0;
            uint blocker = 0;
            bool written = WithClipboardRetry(() =>
                {
                    attempts++;
                    long t = Stopwatch.GetTimestamp();
                    bool opened = OpenClipboard(ThreadOwner());
                    openMs += DiagLog.Ms(t);
                    if (!opened)
                    {
                        blocker = WindowPid(GetOpenClipboardWindow());
                        throw new COMException("clipboard busy");
                    }
                    try
                    {
                        // A fresh clipboard: no leftovers from whatever the previous owner wrote. Windows sends the
                        // previous owner WM_DESTROYCLIPBOARD and waits for it here, so a busy owner shows up as "empty".
                        t = Stopwatch.GetTimestamp();
                        bool emptied = EmptyClipboard();
                        emptyMs = DiagLog.Ms(t);
                        if (!emptied) throw new COMException("EmptyClipboard failed");
                        t = Stopwatch.GetTimestamp();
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
                        setMs = DiagLog.Ms(t);
                    }
                    finally { CloseClipboard(); }
                });
            long total = DiagLog.Ms(begun);
            if (total > SlowWriteMs && DiagLog.Enabled)
                DiagLog.Write("clipboard", $"write slow {total} ms: open {openMs} ms ({attempts - 1} retries"
                    + (blocker != 0 ? $", held by {ProcessName(blocker)}" : "")
                    + $"), empty {emptyMs} ms (previous owner {ProcessName(owner)}), set {setMs} ms{(written ? "" : ", NOT written")}");
            if (!written) return false;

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
            long begun = Stopwatch.GetTimestamp();
            uint owner = DiagLog.Enabled ? ClipboardOwnerPid() : 0; // before the write takes ownership
            bool thrown = false;
            try { set(); }
            catch (COMException) { thrown = true; } // still owned by another process after WPF's own retries
            long total = DiagLog.Ms(begun);
            // OleSetClipboard opens, empties (waiting on the previous owner) and sets in one call: only the total is visible.
            if (total > SlowWriteMs && DiagLog.Enabled)
                DiagLog.Write("clipboard", $"write slow {total} ms: SetDataObject (open + empty + set) {total} ms "
                    + $"(previous owner {ProcessName(owner)}){(thrown ? ", NOT written" : "")}");
            return !thrown && IsPresent(expectedFormat);
        }

        /// <summary>A write slower than this is logged with its open / empty / set split and the previous owner.</summary>
        const long SlowWriteMs = 200;

        /// <summary>The process that owns the clipboard now (0 when none): the one EmptyClipboard will have to wait on.</summary>
        static uint ClipboardOwnerPid() => WindowPid(GetClipboardOwner());

        static uint WindowPid(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid;
        }

        /// <summary>Only called for a slow write, so the process lookup cost never lands on a normal paste.</summary>
        static string ProcessName(uint pid)
        {
            if (pid == 0) return "none";
            if (pid == (uint)Environment.ProcessId) return "Clip";
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return p.ProcessName;
            }
            catch (Exception) { return "pid " + pid; } // exited or access denied: the pid still identifies it in the log
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetClipboardOwner();

        [DllImport("user32.dll")]
        static extern IntPtr GetOpenClipboardWindow();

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
    }
}
