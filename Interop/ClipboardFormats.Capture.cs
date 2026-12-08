using System;
using System.Collections.Generic;
using System.Text;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>
    /// Raw reads for the capture thread. The caller opens the clipboard ONCE (<see cref="TryOpen"/>), reads everything
    /// it needs, and closes it: no WPF/OLE clipboard call (which sleeps 10 x 100 ms when the clipboard is busy) and
    /// no second render of a delayed format (Excel renders each format once per copy).
    /// </summary>
    internal static partial class ClipboardFormats
    {
        const uint CfUnicodeText = 13, CfHdrop = 15;
        internal const uint DibId = 8;
        internal const uint DibV5Id = 17; // CF_DIBV5, HGLOBAL-backed like CF_DIB

        /// <summary>One open attempt, no waiting: the capture thread owns the backoff policy.</summary>
        internal static bool TryOpen() => OpenClipboard(ThreadOwner());

        [ThreadStatic] static System.Windows.Interop.HwndSource t_owner;

        /// <summary>
        /// A message-only window on the calling (dispatcher) thread to own its clipboard sessions. Measured: an
        /// ownerless OpenClipboard(NULL) reported success while Windows' own reader held the clipboard, and the
        /// next read failed with ERROR_CLIPBOARD_NOT_OPEN, so burst copies were dropped silently. With a window
        /// the open fails honestly and the caller's backoff retries. Only pumping threads call this (UI, capture,
        /// clipboard writer), so a WM_DESTROYCLIPBOARD sent to an owner never waits on a dead loop.
        /// </summary>
        internal static IntPtr ThreadOwner() =>
            (t_owner ??= new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Clip clipboard")
                { ParentWindow = new IntPtr(-3), WindowStyle = 0 })).Handle; // HWND_MESSAGE: invisible, never a broadcast target

        internal static void Close() => CloseClipboard();

        internal static uint PngId() => NativeMethods.RegisterClipboardFormat(PngFormat);

        /// <summary>Declared size of a format on the open clipboard, or -1 when absent / not HGLOBAL-backed. Copies nothing.</summary>
        internal static long SizeOpen(uint fmt)
        {
            if (!IsClipboardFormatAvailable(fmt)) return -1;
            IntPtr handle = GetClipboardData(fmt);
            if (handle == IntPtr.Zero) return -1;
            ulong size = GlobalSize(handle).ToUInt64();
            return size == 0 || size > int.MaxValue ? -1 : (long)size;
        }

        internal static byte[] ReadOpen(uint fmt) => ReadGlobal(GetClipboardData(fmt));

        /// <summary>CF_UNICODETEXT as a string (cut at the first NUL), or null when none.</summary>
        internal static string ReadTextOpen()
        {
            byte[] bytes = ReadOpen(CfUnicodeText);
            if (bytes == null) return null;
            string text = Encoding.Unicode.GetString(bytes);
            int nul = text.IndexOf('\0');
            return nul >= 0 ? text.Substring(0, nul) : text;
        }

        /// <summary>CF_HDROP paths (DROPFILES block), or null when the clipboard holds no file list.</summary>
        internal static string[] ReadFilesOpen()
        {
            if (!IsClipboardFormatAvailable(CfHdrop)) return null;
            byte[] data = ReadOpen(CfHdrop);
            if (data == null || data.Length < 20) return null;
            int start = BitConverter.ToInt32(data, 0);
            bool wide = BitConverter.ToInt32(data, 16) != 0;
            if (start < 20 || start >= data.Length) return null;
            string all = wide ? Encoding.Unicode.GetString(data, start, (data.Length - start) & ~1)
                              : Encoding.Default.GetString(data, start, data.Length - start);
            var paths = new List<string>();
            foreach (var p in all.Split('\0'))
            {
                if (p.Length == 0) break; // the list ends with an empty string
                paths.Add(p);
            }
            return paths.Count == 0 ? null : paths.ToArray();
        }

        /// <summary>Names of every format on the clipboard the caller already has open. Never copies the bytes and never opens it again.</summary>
        internal static string NamesOpen()
        {
            var sb = new StringBuilder();
            for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(FormatName(f) ?? f.ToString());
            }
            return sb.ToString();
        }

        /// <summary>
        /// Every format name, size unread. Enumeration only: GetClipboardData is what makes the owner render a format,
        /// so a size is recorded later from a read this capture already did.
        /// </summary>
        internal static void ListNames(List<FormatSize> seen)
        {
            if (seen == null) return;
            for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
                seen.Add(new FormatSize(FormatName(f) ?? ("#" + f), -1));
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

        /// <summary>A snapshot blob as text (CF_HTML is UTF-8, RTF is ASCII), trailing NULs dropped; null when absent.</summary>
        internal static string BlobText(List<(string fmt, byte[] bytes)> formats, string name, Encoding encoding)
        {
            foreach (var (fmt, bytes) in formats)
                if (fmt == name) return encoding.GetString(bytes).TrimEnd('\0');
            return null;
        }
    }
}
