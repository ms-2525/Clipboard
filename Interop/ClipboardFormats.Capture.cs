using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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

        /// <summary>Whether any of these registered formats is present; never renders data or calls GetClipboardData.</summary>
        internal static bool AnyFormatAvailable(params string[] names)
        {
            foreach (var name in names)
                if (IsClipboardFormatAvailable(NativeMethods.RegisterClipboardFormat(name))) return true;
            return false;
        }

        internal static bool HasNativeSheetFormat() => AnyFormatAvailable(NativeSheetFormats);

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

        /// <summary>
        /// At most min(GlobalSize, maxBytes) bytes of an HGLOBAL format under one GlobalLock; null when absent or
        /// unreadable. GlobalSize is only allocated capacity (it can include stale bytes past the real payload).
        /// </summary>
        internal static byte[] ReadOpenCapped(uint fmt, long maxBytes)
        {
            if (maxBytes < 0) maxBytes = 0;
            IntPtr handle = GetClipboardData(fmt);
            if (handle == IntPtr.Zero) return null;
            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0 || size > int.MaxValue) return null; // not HGLOBAL-backed
            int length = (int)Math.Min((long)size, Math.Min(maxBytes, int.MaxValue));
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[length];
                if (length > 0) Marshal.Copy(ptr, bytes, 0, length);
                return bytes;
            }
            finally { GlobalUnlock(handle); }
        }

        /// <summary>
        /// CF_UNICODETEXT up to <paramref name="maxBytes"/> UTF-16 bytes, cut at the first NUL, or null when
        /// absent or unreadable. GlobalSize is only the HGLOBAL's allocated capacity: Excel over-allocates it and leaves stale
        /// bytes past the NUL, so rejecting on that size skipped copies that fit, intermittently. The scan reads
        /// at most maxBytes+2 and sets <paramref name="tooLarge"/> only when the real text exceeds the budget;
        /// <paramref name="unreadable"/> is true when CF_UNICODETEXT is present but its data cannot be read.
        /// </summary>
        internal static string ReadTextOpen(long maxBytes, out bool tooLarge, out bool unreadable)
        {
            tooLarge = false;
            unreadable = false;
            if (!IsClipboardFormatAvailable(CfUnicodeText)) return null;
            IntPtr handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) { unreadable = true; return null; }
            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0 || size > int.MaxValue) { unreadable = true; return null; } // not HGLOBAL-backed
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) { unreadable = true; return null; }
            try
            {
                long maxChars = Math.Min(int.MaxValue - 1, maxBytes / 2);
                long units = (long)size / 2;
                long limit = Math.Min(units, maxChars + 1);
                long nul = -1;
                for (long i = 0; i < limit; i++)
                    if (Marshal.ReadInt16(ptr, (int)(i * 2)) == 0) { nul = i; break; }
                if (nul >= 0) return Marshal.PtrToStringUni(ptr, (int)nul);
                if (units <= maxChars) return Marshal.PtrToStringUni(ptr, (int)units);
                tooLarge = true;
                return null;
            }
            finally { GlobalUnlock(handle); }
        }

        /// <summary>CF_HDROP paths (DROPFILES block), or null when the clipboard holds no file list.</summary>
        internal static string[] ReadFilesOpen()
        {
            if (!IsClipboardFormatAvailable(CfHdrop)) return null;
            return FileDropCodec.Decode(ReadOpen(CfHdrop));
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

    }
}
