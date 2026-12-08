using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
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
        internal static List<(string fmt, byte[] bytes)> SnapshotOpen(long maxBytes, List<string> dropped, IEnumerable<string> ignored, List<FormatSize> seen = null)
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
                        Note(seen, name, (long)declared);
                        continue;
                    }

                    var bytes = ReadGlobal(handle);
                    if (bytes == null || bytes.Length == 0) continue;
                    total += bytes.Length;
                    result.Add((name, bytes));
                    Note(seen, name, bytes.Length);
                }
            }
            return result;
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
