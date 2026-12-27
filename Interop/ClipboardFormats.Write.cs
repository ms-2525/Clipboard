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
        /// <summary>Set on the writer STA while a call runs: true once the caller abandoned that STA.</summary>
        [ThreadStatic] static Func<bool> _writeCancelled;

        static bool Cancelled() => _writeCancelled?.Invoke() == true;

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
        public static ClipboardWriteState Restore(List<(string fmt, byte[] bytes)> formats)
        {
            if (formats == null || formats.Count == 0) return ClipboardWriteState.Failed;

            string primary = null;
            foreach (var (fmt, bytes) in formats)
            {
                if (string.IsNullOrEmpty(fmt) || bytes == null || bytes.Length == 0) continue;
                if (OlePlumbing.Contains(fmt)) continue;
                primary ??= fmt; // the first storable format is the one a reader asks for first
            }
            if (primary == null) return ClipboardWriteState.Failed;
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
        /// Busy means another app held the clipboard (OpenClipboard failed): the caller retries the same
        /// formats instead of downgrading them. Failed means the clipboard was taken but the write did not
        /// land, so a caller may try a simpler format before refusing the action.
        /// </summary>
        static ClipboardWriteState RestoreRaw(List<(string fmt, byte[] bytes)> formats, string expected, bool markPrivate = true, string alsoExpected = null, uint expectedSeq = 0)
        {
            if (Cancelled()) return ClipboardWriteState.Failed; // an abandoned writer must not land a stale clip later
            long begun = Stopwatch.GetTimestamp();
            // Prepare every HGLOBAL before opening the clipboard (ShareX/PowerToys pattern): the clipboard stays
            // open only for EmptyClipboard + SetClipboardData, so copying a 15 MB blob never lengthens its lock.
            var entries = new List<(uint id, string name, byte[] bytes)>();
            if (markPrivate)
            {
                // Marker first, as Ditto does, plus Windows 11's documented history/cloud/monitor opt-outs.
                AddRaw(entries, "Clipboard Viewer Ignore", Encoding.ASCII.GetBytes("Ignore"));
                AddRaw(entries, "CanIncludeInClipboardHistory", new byte[4]);
                AddRaw(entries, "CanUploadToCloudClipboard", new byte[4]);
                AddRaw(entries, "ExcludeClipboardContentFromMonitorProcessing", new byte[4]);
            }
            foreach (var (fmt, bytes) in formats) AddRaw(entries, fmt, bytes);
            var prepared = new List<(uint id, IntPtr handle, string name)>();
            foreach (var (id, name, bytes) in entries)
            {
                IntPtr handle = AllocGlobal(id, bytes);
                if (handle == IntPtr.Zero) { FreeAll(prepared); return ClipboardWriteState.Failed; }
                prepared.Add((id, handle, name));
            }
            uint owner = DiagLog.Enabled ? ClipboardOwnerPid() : 0; // before EmptyClipboard hands ownership to us
            long openMs = 0, emptyMs = 0, setMs = 0;
            uint blocker = 0;
            bool written = false;
            var state = ClipboardWriteState.Failed;
            long t = Stopwatch.GetTimestamp();
            bool opened = OpenClipboard(ThreadOwner());
            openMs = DiagLog.Ms(t);
            if (!opened)
            {
                blocker = WindowPid(GetOpenClipboardWindow());
                state = ClipboardWriteState.Busy;
                FreeAll(prepared);
            }
            else
            {
                try
                {
                    // Timed-out writer: if OpenClipboard unblocked after the caller gave up, close without emptying.
                    if (Cancelled()) return ClipboardWriteState.Failed;
                    // A guarded write (plain hotkey) must not overwrite a newer copy that landed since its read.
                    if (expectedSeq != 0 && !ClipboardWriteRule.SequenceStillMatches(expectedSeq, SequenceNumber()))
                        throw new ClipboardChangedException();
                    // A fresh clipboard: no leftovers from whatever the previous owner wrote. Windows sends the
                    // previous owner WM_DESTROYCLIPBOARD and waits for it here, so a busy owner shows up as "empty".
                    t = Stopwatch.GetTimestamp();
                    bool emptied = EmptyClipboard();
                    emptyMs = DiagLog.Ms(t);
                    if (!emptied) throw new COMException("EmptyClipboard failed");
                    t = Stopwatch.GetTimestamp();
                    bool partial = false;
                    for (int i = 0; i < prepared.Count; i++)
                    {
                        // The caller gave up while we own the clipboard: clear anything already set rather than
                        // leave a partial or stale clip behind for the next paste to find.
                        if (Cancelled()) { partial = true; break; }
                        var (id, handle, name) = prepared[i];
                        if (SetClipboardData(id, handle) == IntPtr.Zero) throw new COMException("SetClipboardData failed for " + name);
                        prepared[i] = (id, IntPtr.Zero, name); // the clipboard owns the handle now
                    }
                    if (!partial) { setMs = DiagLog.Ms(t); partial = Cancelled(); }
                    if (partial) EmptyClipboard(); // still open here, so no other app can have written meanwhile
                    else written = true;
                }
                catch (COMException)
                {
                    written = false;
                }
                finally
                {
                    CloseClipboard();
                    FreeAll(prepared);
                }
            }
            long total = DiagLog.Ms(begun);
            if (total > SlowWriteMs && DiagLog.Enabled)
                DiagLog.Write("clipboard", $"write slow {total} ms: open {openMs} ms"
                    + (blocker != 0 ? $" (held by {ProcessName(blocker)})" : "")
                    + $", empty {emptyMs} ms (previous owner {ProcessName(owner)}), set {setMs} ms{(written ? "" : ", NOT written")}");
            if (!written) return state;

            // Prove the write landed where the caller expects it. No clipboard open and no OLE call: neither can sleep or fail.
            return IsPresent(expected) && (alsoExpected == null || IsPresent(alsoExpected))
                ? ClipboardWriteState.Written : ClipboardWriteState.Failed;
        }

        static void AddRaw(List<(uint id, string name, byte[] bytes)> entries, string fmt, byte[] bytes)
        {
            if (string.IsNullOrEmpty(fmt) || bytes == null || bytes.Length == 0) return;
            if (OlePlumbing.Contains(fmt)) return;
            uint id = FormatId(fmt);
            if (id == 0 || entries.Exists(e => e.id == id)) return;
            entries.Add((id, fmt, bytes));
        }

        /// <summary>An HGLOBAL filled before the clipboard opens; ownership passes on a successful SetClipboardData.</summary>
        static IntPtr AllocGlobal(uint id, byte[] bytes)
        {
            // CF_UNICODETEXT / CF_TEXT are NUL-terminated by contract. A capture normally already carries
            // the terminator (a 187-character clip measures 376 bytes), but a blob that does not would have
            // its last character overwritten by the NUL the clipboard adds — observed as a final "\n"
            // arriving as "\0". Guarantee the terminator here instead of relying on the producer.
            if (id == 13 && (bytes.Length < 2 || bytes[bytes.Length - 1] != 0 || bytes[bytes.Length - 2] != 0))
                bytes = Append(bytes, 0, 0);
            else if (id == 1 && bytes[bytes.Length - 1] != 0)
                bytes = Append(bytes, 0);

            IntPtr handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)Math.Max(1, bytes.Length));
            if (handle == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                IntPtr target = GlobalLock(handle);
                if (target == IntPtr.Zero) { GlobalFree(handle); return IntPtr.Zero; }
                try { Marshal.Copy(bytes, 0, target, bytes.Length); }
                finally { GlobalUnlock(handle); }
                return handle;
            }
            catch
            {
                GlobalFree(handle);
                return IntPtr.Zero;
            }
        }

        static void FreeAll(List<(uint id, IntPtr handle, string name)> prepared)
        {
            for (int i = 0; i < prepared.Count; i++)
            {
                if (prepared[i].handle != IntPtr.Zero) GlobalFree(prepared[i].handle);
                prepared[i] = (prepared[i].id, IntPtr.Zero, prepared[i].name);
            }
        }

        /// <summary>Is the named format on the clipboard right now? A pure availability query: no open, no wait.</summary>
        static bool IsPresent(string fmt)
        {
            uint id = FormatId(fmt);
            return id != 0 && IsClipboardFormatAvailable(id);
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
        /// Dedicated STA thread with its own message loop for clipboard WRITES. Raw Win32 clipboard calls and the
        /// old WPF SetDataObject path can block while another app holds the clipboard, so no write may run on the UI
        /// thread (Ctrl+C froze the popup for up to 500 ms). Callers read the DB on a worker, await
        /// <see cref="OnWriterAsync{T}"/> for the write, and marshal the reply back with OnUi.
        /// </summary>
        sealed class WriterHost
        {
            internal readonly Dispatcher Dispatcher;
            internal int Abandoned;

            internal WriterHost(Dispatcher dispatcher) { Dispatcher = dispatcher; }
        }

        static WriterHost _writer;

        static readonly object WriterGate = new object();

        static WriterHost Writer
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
                    return _writer = new WriterHost(disp);
                }
            }
        }

        /// <summary>Cap for one call on the writer STA: a hostile clipboard owner must not wedge the app forever.</summary>
        internal const int WriterCallTimeoutMs = 8000;

        /// <summary>
        /// Runs a clipboard write on the writer STA and returns its result; never touches the UI thread. A call
        /// that exceeds <paramref name="timeoutMs"/> is reported as a timeout and its STA is abandoned so later
        /// writes start on a fresh thread instead of queueing behind a hung Win32 clipboard call forever. Any call
        /// still queued on that abandoned STA is failed without running its work, so it cannot land a stale write.
        /// </summary>
        internal static async Task<T> OnWriterAsync<T>(Func<T> work, int timeoutMs = WriterCallTimeoutMs)
        {
            var host = Writer;
            var disp = host.Dispatcher;
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new object();
            bool finished = false, abandoned = false;
            try
            {
                _ = disp.BeginInvoke(new Action(() =>
                {
                    if (Volatile.Read(ref host.Abandoned) != 0)
                    {
                        lock (gate) { finished = true; }
                        done.TrySetException(new TimeoutException("The clipboard writer was abandoned."));
                        return;
                    }
                    T result = default;
                    Exception error = null;
                    var previousCancel = _writeCancelled;
                    _writeCancelled = () => Volatile.Read(ref host.Abandoned) != 0;
                    try { result = work(); }
                    catch (Exception ex) { error = ex; }
                    finally { _writeCancelled = previousCancel; }
                    bool shutDown;
                    lock (gate)
                    {
                        finished = true;
                        shutDown = abandoned;
                    }
                    if (error != null) done.TrySetException(error);
                    else done.TrySetResult(result);
                    if (shutDown)
                    {
                        DiagLog.Write("clipboard", "abandoned clipboard writer returned; its STA is shutting down");
                        disp.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }));
            }
            catch (Exception ex) { done.TrySetException(ex); return await done.Task.ConfigureAwait(false); } // shutting down: the caller reports the failure
            var first = await Task.WhenAny(done.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (first == done.Task) return await done.Task.ConfigureAwait(false);
            bool takeOver;
            lock (gate)
            {
                takeOver = !finished;
                if (takeOver) abandoned = true;
            }
            if (!takeOver) return await done.Task.ConfigureAwait(false); // work finished just as the timeout fired
            // shortcut: a stuck Win32 call cannot be cancelled; only this STA is abandoned (rare hung clipboard owner).
            Volatile.Write(ref host.Abandoned, 1);
            lock (WriterGate) { if (ReferenceEquals(_writer, host)) _writer = null; }
            DiagLog.Write("clipboard", $"writer call timed out after {timeoutMs} ms: starting a fresh clipboard writer");
            throw new TimeoutException("The clipboard did not answer in time.");
        }

        /// <summary>The clipboard's change counter: lets the capture hook prove a write was Clip's own.</summary>
        internal static uint SequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

        /// <summary>
        /// Plain text as a committed CF_UNICODETEXT HGLOBAL (Windows synthesizes CF_TEXT/CF_OEMTEXT), with the
        /// privacy/replay markers. Raw Win32 avoids WPF/OLE's DataObject marker and its built-in sleeping retry.
        /// </summary>
        internal static ClipboardWriteState WriteText(string text, uint expectedSeq = 0)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(text ?? "");
            if (bytes.Length == 0) bytes = new byte[2]; // NUL-only UTF-16 terminator for an empty string
            return RestoreRaw(new List<(string fmt, byte[] bytes)> { ("UnicodeText", bytes) }, "UnicodeText", expectedSeq: expectedSeq);
        }

        /// <summary>
        /// Image as committed "PNG" then CF_DIB HGLOBALs (PNG first as Chromium does; Windows synthesizes the
        /// alpha/DDB variants). Both formats are verified present before reporting success.
        /// </summary>
        internal static ClipboardWriteState WriteImage(byte[] png, byte[] dib, bool markPrivate = true)
        {
            var formats = new List<(string fmt, byte[] bytes)> { (PngFormat, png) };
            bool withDib = dib != null && dib.Length > 0;
            if (withDib) formats.Add(("DeviceIndependentBitmap", dib));
            return RestoreRaw(formats, PngFormat, markPrivate, withDib ? "DeviceIndependentBitmap" : null);
        }
    }
}
