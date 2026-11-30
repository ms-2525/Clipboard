using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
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
        internal static bool ShouldSkip(long maxTextBytes)
        {
            try
            {
                bool fromExcel = OwnerIsExcel();
                if (!fromExcel)
                {
                    // OLE clipboard can report a null owner: then the foreground window is the only
                    // signal. A real non-Excel owner means the copy is not Excel's — never consult Excel.
                    if (HasOwner()) return false;
                    var (app, _) = ForegroundApp.Get();
                    if (!string.Equals(app, "EXCEL", StringComparison.OrdinalIgnoreCase)) return false;
                }
                if (!TryGetSelectedCellCount(out long cells)) return false; // COM busy/broken: normal path
                return LargeClipPolicy.IsExcelSelectionTooLarge(cells, maxTextBytes);
            }
            catch { return false; } // never break capture: worst case is today's lag
        }

        static bool HasOwner()
        {
            try { return GetClipboardOwner() != IntPtr.Zero; }
            catch { return true; } // unknown: assume owned, so we do not consult the foreground app
        }

        static bool OwnerIsExcel()
        {
            try
            {
                IntPtr owner = GetClipboardOwner();
                if (owner == IntPtr.Zero) return false;
                GetWindowThreadProcessId(owner, out uint pid);
                if (pid == 0) return false;
                if (!ProcessNameCache.TryGet(pid, out string name))
                {
                    try { name = Process.GetProcessById((int)pid).ProcessName; }
                    catch { return false; } // exited between the change and this read
                    ProcessNameCache.Remember(pid, name);
                }
                return string.Equals(name, "EXCEL", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Current Excel selection size via late-bound COM (no interop assembly).</summary>
        static bool TryGetSelectedCellCount(out long cells)
        {
            cells = 0;
            object excel = null, sel = null;
            IntPtr unk = IntPtr.Zero;
            try
            {
                // Marshal.GetActiveObject is .NET Framework only: oleaut32's GetActiveObject is the
                // same ROT lookup and never starts Excel (failure = MK_E_UNAVAILABLE, not running).
                if (CLSIDFromProgID("Excel.Application", out Guid clsid) != 0) return false;
                if (GetActiveObject(ref clsid, IntPtr.Zero, out unk) != 0 || unk == IntPtr.Zero) return false;
                excel = Marshal.GetObjectForIUnknown(unk);
                if (excel == null) return false;
                sel = excel.GetType().InvokeMember("Selection",
                    BindingFlags.GetProperty, null, excel, null);
                if (sel == null) return false;
                object count;
                try
                {
                    count = sel.GetType().InvokeMember("CountLarge",
                        BindingFlags.GetProperty, null, sel, null);
                }
                catch
                {
                    // Pre-2007 Excel, or a selection type without CountLarge (then without Count either).
                    count = sel.GetType().InvokeMember("Count",
                        BindingFlags.GetProperty, null, sel, null);
                }
                if (count == null) return false;
                cells = Convert.ToInt64(count);
                return cells > 0;
            }
            catch { return false; } // not running, busy, chart/shape selected, broken typelib
            finally
            {
                if (unk != IntPtr.Zero) try { Marshal.Release(unk); } catch { }
                if (sel != null) try { Marshal.ReleaseComObject(sel); } catch { }
                if (excel != null) try { Marshal.ReleaseComObject(excel); } catch { }
            }
        }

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
