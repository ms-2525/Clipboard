using System;
using System.Collections.Generic;
using System.Text;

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

        /// <summary>One open attempt, no waiting: the capture thread owns the backoff policy.</summary>
        internal static bool TryOpen() => OpenClipboard(IntPtr.Zero);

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

        /// <summary>A snapshot blob as text (CF_HTML is UTF-8, RTF is ASCII), trailing NULs dropped; null when absent.</summary>
        internal static string BlobText(List<(string fmt, byte[] bytes)> formats, string name, Encoding encoding)
        {
            foreach (var (fmt, bytes) in formats)
                if (fmt == name) return encoding.GetString(bytes).TrimEnd('\0');
            return null;
        }
    }
}
