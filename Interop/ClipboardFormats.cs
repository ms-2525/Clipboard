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

        /// <summary>Image renderings of a copy that already has usable text: asking for them forces the source to draw pixels.</summary>
        static readonly HashSet<string> TextImageDuplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DeviceIndependentBitmap", "DeviceIndependentBitmapV5", PngFormat
        };

        /// <summary>Native spreadsheet formats, preferred in this order (Biff12 first).</summary>
        internal static readonly string[] NativeSheetFormats = { "Biff12", "Biff8", "Biff5", "XML Spreadsheet" };

        /// <summary>Registered names arrive with stray spaces and mixed case ("CSV", "Rich text format").</summary>
        internal static bool FormatNameIs(string name, string expected) =>
            name != null && string.Equals(name.Trim(), expected, StringComparison.OrdinalIgnoreCase);

        internal static bool IsNativeSheetFormat(string name)
        {
            foreach (var format in NativeSheetFormats)
                if (FormatNameIs(name, format)) return true;
            return false;
        }

        /// <summary>A snapshot blob as text (CF_HTML is UTF-8, RTF is ASCII), trailing NULs dropped; null when absent.</summary>
        internal static string BlobText(List<(string fmt, byte[] bytes)> formats, string name, Encoding encoding)
        {
            foreach (var (fmt, bytes) in formats)
                if (FormatNameIs(fmt, name)) return encoding.GetString(bytes).TrimEnd('\0');
            return null;
        }

        static bool IsUnicodeTextFormat(string name) => FormatNameIs(name, "UnicodeText");

        static bool IsAnsiTextFormat(string name) =>
            FormatNameIs(name, "Text") || FormatNameIs(name, "OemText") || FormatNameIs(name, "Csv") ||
            FormatNameIs(name, "Rich Text Format") || FormatNameIs(name, "HTML Format");

        /// <summary>
        /// The snapshot body for a caller that already holds the clipboard open (the capture thread's one session).
        /// Returns null when <paramref name="abort"/> asks to yield the clipboard (a paste is waiting) so no partial
        /// format set is saved as if it were the whole copy.
        /// <paramref name="allow"/> filters by name before GetClipboardData (filtered formats are not "dropped").
        /// <paramref name="textPresent"/> skips bitmap renderings of a copy that already carries usable text.
        /// </summary>
        internal static List<(string fmt, byte[] bytes)> SnapshotOpen(long maxBytes, List<string> dropped, IEnumerable<string> ignored,
            List<FormatSize> seen = null, Func<bool> abort = null, bool textPresent = false, Func<string, bool> allow = null)
        {
            var result = new List<(string fmt, byte[] bytes)>();
            long total = 0;
            var skip = ignored != null
                ? new HashSet<string>(ignored, StringComparer.OrdinalIgnoreCase)
                : Ignored;
            bool sheet = IsClipboardFormatAvailable(NativeMethods.RegisterClipboardFormat("Biff12"));
            for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            {
                if (abort != null && abort()) return null;
                if (IsSkippedType(f)) continue;
                string name = FormatName(f);
                if (name == null || skip.Contains(name)) continue;
                if (allow != null && !allow(name)) continue; // caller opted out; not a dropped format
                // Before GetClipboardData: that call is what makes the owner render the format.
                if (OlePlumbing.Contains(name)) continue;
                if (sheet && SheetDuplicates.Contains(name)) continue;
                if (textPresent && TextImageDuplicates.Contains(name)) continue;

                // Size first: a 100 MB audio blob must be refused by the budget, never copied into memory
                // only to be thrown away.
                IntPtr handle = GetClipboardData(f);
                if (handle == IntPtr.Zero) continue;
                ulong declared = GlobalSize(handle).ToUInt64();
                if (declared == 0 || declared > int.MaxValue) continue; // not HGLOBAL-backed
                // Excel over-allocates HGLOBALs and leaves stale bytes after the NUL terminator, so budget
                // and store only the real payload; otherwise a copy near the cap flipped with heap reuse.
                var bytes = ReadSnapshot(handle, name, (long)declared, maxBytes - total, out bool overBudget, out long actual);
                if (overBudget)
                {
                    // Budget guard: drop this blob, keep the rest, and let the caller name it.
                    if (dropped != null && !dropped.Contains(name)) dropped.Add(name);
                    Note(seen, name, actual);
                    continue;
                }
                if (bytes == null || bytes.Length == 0) continue;
                total += bytes.Length;
                result.Add((name, bytes));
                Note(seen, name, bytes.Length);
            }
            return result;
        }

        /// <summary>Replace the unread mark for a format this capture has already sized. Does not touch the clipboard.</summary>
        internal static void Note(List<FormatSize> seen, string name, long bytes)
        {
            if (seen == null || name == null) return;
            for (int i = 0; i < seen.Count; i++)
            {
                if (!string.Equals(seen[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                seen[i] = new FormatSize(seen[i].Name, bytes);
                return;
            }
            seen.Add(new FormatSize(name, bytes));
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
            return ReadGlobal(h, (int)size);
        }

        static byte[] ReadGlobal(IntPtr h, int length)
        {
            var ptr = GlobalLock(h);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[length];
                Marshal.Copy(ptr, bytes, 0, length);
                return bytes;
            }
            finally { GlobalUnlock(h); }
        }

        /// <summary>
        /// One GlobalLock for both the bounded trim scan and the copy. NUL-terminated text formats are cut at
        /// the first terminator inside <paramref name="budget"/>; when none is found, a declared payload within
        /// budget is kept whole (Excel HTML has no terminator) and an over-allocated one is refused uncopied.
        /// </summary>
        static byte[] ReadSnapshot(IntPtr h, string name, long declared, long budget, out bool overBudget, out long actual)
        {
            actual = declared;
            overBudget = false;
            bool unicode = IsUnicodeTextFormat(name);
            bool ansi = !unicode && IsAnsiTextFormat(name);
            if (!unicode && !ansi && declared > budget) { overBudget = true; return null; }
            var ptr = GlobalLock(h);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                if (unicode)
                {
                    for (long i = 0; i + 1 < declared && i + 2 <= budget; i += 2)
                        if (Marshal.ReadInt16(ptr, (int)i) == 0) { actual = i + 2; break; }
                }
                else if (ansi)
                {
                    long limit = Math.Min(declared, budget);
                    for (long i = 0; i < limit; i++)
                        if (Marshal.ReadByte(ptr, (int)i) == 0) { actual = i + 1; break; }
                }
                if (actual > budget) { overBudget = true; return null; }
                var bytes = new byte[(int)actual];
                if (actual > 0) Marshal.Copy(ptr, bytes, 0, (int)actual);
                return bytes;
            }
            finally { GlobalUnlock(h); }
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
