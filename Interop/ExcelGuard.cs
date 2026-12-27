using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>
    /// Fast-path for huge Excel copies: ANY read of the clipboard (even just asking for its byte
    /// size) forces Excel to render the delayed formats on its UI thread, freezing it for 10-15 s
    /// on a multi-million-cell range. The clipboard owner + Excel's own selection cell count tell us
    /// the copy is over budget WITHOUT touching the clipboard, so CaptureService can skip before
    /// the first render. Every failure falls back to the normal peek path (lag, but history kept).
    /// </summary>
    internal static class ExcelGuard
    {
        // A healthy Excel answers in tens of ms; a busy one can hold a COM call for minutes.
        const int AnswerWithinMs = 500;
        const int JoinSliceMs = 25;
        static Thread s_unanswered;
        static long s_unansweredAt;

        /// <summary>
        /// Asks on a throwaway STA thread and waits at most <see cref="AnswerWithinMs"/>: the guard is only an
        /// optimisation, so a busy Excel must never stall capture (it held the capture thread 24 min once). The wait
        /// is sliced so a newer clipboard change cancels it instead of holding capture; while an earlier ask is
        /// still unanswered Excel is not asked again for a cooldown, so stuck threads never pile up forever.
        /// </summary>
        internal static bool ShouldSkip(long maxTextBytes, Func<bool> cancelled = null)
        {
            var prior = s_unanswered;
            if (prior != null && prior.IsAlive)
            {
                long age = (long)Stopwatch.GetElapsedTime(Volatile.Read(ref s_unansweredAt)).TotalMilliseconds;
                if (!ExcelGuardRules.ShouldAsk(true, age)) return false;
            }
            bool skip = false;
            var ask = new Thread(() => skip = Ask(maxTextBytes)) { IsBackground = true, Name = "Clip Excel guard" };
            ask.SetApartmentState(ApartmentState.STA);
            s_unanswered = ask;
            Volatile.Write(ref s_unansweredAt, Stopwatch.GetTimestamp());
            ask.Start();
            for (int waited = 0; waited < AnswerWithinMs; waited += JoinSliceMs)
            {
                if (ask.Join(JoinSliceMs))
                {
                    if (ReferenceEquals(s_unanswered, ask)) s_unanswered = null;
                    return skip;
                }
                if (cancelled?.Invoke() == true)
                {
                    Volatile.Write(ref s_unansweredAt, Stopwatch.GetTimestamp()); // cool down before asking Excel again
                    return false;
                }
            }
            DiagLog.Write("capture", $"Excel did not answer the size check within {AnswerWithinMs} ms: reading the clipboard normally");
            return false;
        }

        static bool Ask(long maxTextBytes)
        {
            try
            {
                uint pid = ExcelPid(GetClipboardOwner());
                if (pid == 0)
                {
                    // OLE clipboard can report a null owner: then the foreground window is the only
                    // signal. A real non-Excel owner means the copy is not Excel's — never consult Excel.
                    if (HasOwner()) return false;
                    pid = ExcelPid(NativeMethods.GetForegroundWindow());
                    if (pid == 0) return false;
                }
                if (!TryGetSelectedCellCount(pid, out long cells)) return false; // COM busy/broken: normal path
                return LargeClipPolicy.IsExcelSelectionTooLarge(cells, maxTextBytes);
            }
            catch { return false; } // never break capture: worst case is today's lag
        }

        static bool HasOwner()
        {
            try { return GetClipboardOwner() != IntPtr.Zero; }
            catch { return true; } // unknown: assume owned, so we do not consult the foreground app
        }

        /// <summary>The Excel process id behind a window, or 0 when it is not Excel's.</summary>
        static uint ExcelPid(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return 0;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return 0;
                if (!ProcessNameCache.TryGet(pid, out string name))
                {
                    try { name = Process.GetProcessById((int)pid).ProcessName; }
                    catch { return 0; } // exited between the change and this read
                    ProcessNameCache.Remember(pid, name);
                }
                return string.Equals(name, "EXCEL", StringComparison.OrdinalIgnoreCase) ? pid : 0;
            }
            catch { return 0; }
        }

        /// <summary>Current Excel selection size via late-bound COM (no interop assembly).</summary>
        static bool TryGetSelectedCellCount(uint pid, out long cells)
        {
            cells = 0;
            object excel = null, sel = null, sheet = null, used = null, cellsUsed = null;
            try
            {
                excel = ApplicationOf(pid);
                if (excel == null) return false;
                sel = excel.GetType().InvokeMember("Selection",
                    BindingFlags.GetProperty, null, excel, null);
                if (sel == null) return false;
                // A whole column or sheet selection is a million+ cells, but Excel renders only its used part:
                // count the selection inside the used range, so clicking a column header and copying is kept.
                sheet = sel.GetType().InvokeMember("Worksheet", BindingFlags.GetProperty, null, sel, null);
                used = sheet.GetType().InvokeMember("UsedRange", BindingFlags.GetProperty, null, sheet, null);
                cellsUsed = excel.GetType().InvokeMember("Intersect", BindingFlags.InvokeMethod, null, excel, new[] { sel, used });
                if (cellsUsed == null) return false; // selection holds no data: the normal path is cheap
                object count;
                try
                {
                    count = cellsUsed.GetType().InvokeMember("CountLarge",
                        BindingFlags.GetProperty, null, cellsUsed, null);
                }
                catch
                {
                    // Pre-2007 Excel, or a selection type without CountLarge (then without Count either).
                    count = cellsUsed.GetType().InvokeMember("Count",
                        BindingFlags.GetProperty, null, cellsUsed, null);
                }
                if (count == null) return false;
                cells = Convert.ToInt64(count);
                return cells > 0;
            }
            catch { return false; } // not running, busy, chart/shape selected, broken typelib
            finally
            {
                foreach (var com in new[] { cellsUsed, used, sheet, sel, excel })
                    if (com != null) try { Marshal.ReleaseComObject(com); } catch { } // already released or not a COM object
            }
        }

        /// <summary>
        /// The Application of the Excel process that made the copy. Asked through its own workbook window:
        /// Excel registers in the running-object table only after its window first loses focus, so a copy
        /// made right after opening Excel was invisible to the guard and froze Excel on a huge range.
        /// The window route also picks the right instance when two Excels are open. ROT stays the fallback.
        /// </summary>
        static object ApplicationOf(uint pid)
        {
            IntPtr book = WorkbookWindow(pid);
            if (book != IntPtr.Zero)
            {
                Guid iid = IID_IDispatch;
                if (AccessibleObjectFromWindow(book, OBJID_NATIVEOM, ref iid, out object window) == 0 && window != null)
                {
                    try { return window.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, window, null); }
                    catch { } // window closing or Excel busy: try the ROT below
                    finally { Marshal.ReleaseComObject(window); }
                }
            }

            // Marshal.GetActiveObject is .NET Framework only: oleaut32's GetActiveObject is the
            // same ROT lookup and never starts Excel (failure = MK_E_UNAVAILABLE, not running).
            if (CLSIDFromProgID("Excel.Application", out Guid clsid) != 0) return null;
            if (GetActiveObject(ref clsid, IntPtr.Zero, out IntPtr unk) != 0 || unk == IntPtr.Zero) return null;
            try { return Marshal.GetObjectForIUnknown(unk); }
            finally { Marshal.Release(unk); }
        }

        /// <summary>XLMAIN → XLDESK → EXCEL7 (a workbook window) of the given Excel process; foreground first.</summary>
        static IntPtr WorkbookWindow(uint pid)
        {
            IntPtr main = IntPtr.Zero;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (IsExcelMain(fg, pid)) main = fg;
            else EnumWindows((h, _) => { if (IsExcelMain(h, pid)) { main = h; return false; } return true; }, IntPtr.Zero);
            if (main == IntPtr.Zero) return IntPtr.Zero;
            IntPtr desk = FindWindowEx(main, IntPtr.Zero, "XLDESK", null);
            return desk == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(desk, IntPtr.Zero, "EXCEL7", null);
        }

        static bool IsExcelMain(IntPtr hwnd, uint pid)
        {
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != pid) return false;
            var cls = new StringBuilder(16);
            return GetClassName(hwnd, cls, cls.Capacity) > 0 && cls.ToString() == "XLMAIN";
        }

        const uint OBJID_NATIVEOM = 0xFFFFFFF0;
        static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("oleacc.dll")]
        static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid riid,
            [MarshalAs(UnmanagedType.IDispatch)] out object ppvObject);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

        [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
        static extern int CLSIDFromProgID(string progId, out Guid clsid);

        [DllImport("oleaut32.dll")]
        static extern int GetActiveObject(ref Guid rclsid, IntPtr pvReserved, out IntPtr ppunk);

        [DllImport("user32.dll")]
        static extern IntPtr GetClipboardOwner();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    }
}
