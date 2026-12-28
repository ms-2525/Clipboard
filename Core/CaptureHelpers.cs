using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Clip.Core
{
    /// <summary>Pure rules for the capture thread: no WPF, no clipboard, so tests can assert them.</summary>
    internal static class CaptureRetry
    {
        /// <summary>
        /// Waits between attempts to open a clipboard another app holds: 4.8 s in all, short first, capped at
        /// 550 ms so a newer copy supersedes the wait promptly. CopyQ's clipboard read guard uses 5 s.
        /// </summary>
        internal static readonly int[] LockBackoffMs = { 10, 20, 40, 80, 150, 250, 400, 550, 550, 550, 550, 550, 550, 550 };

        /// <summary>
        /// Waits between attempts for a paste/copy write: 7.75 s across the 8 s <see cref="ClipboardWritePlan.BudgetMs"/>.
        /// Busy clipboard owners (a slow Excel render, another manager) can hold it for more than a moment.
        /// </summary>
        internal static readonly int[] WriteBackoffMs = { 10, 20, 40, 80, 150, 250, 400, 550, 750, 1000, 1500, 2000, 1000 };

        /// <summary>Wait before retry number <paramref name="attempt"/> (0-based), or -1 when the budget is spent.</summary>
        internal static int DelayMs(int attempt) =>
            attempt >= 0 && attempt < LockBackoffMs.Length ? LockBackoffMs[attempt] : -1;
    }

    /// <summary>Repeated WM_CLIPBOARDUPDATE messages with the same sequence number describe one copy, not many.</summary>
    internal static class CaptureSequence
    {
        internal static bool IsNew(ref uint last, uint seq)
        {
            if (seq == 0) return true; // no counter: never swallow a change
            if (seq == last) return false;
            last = seq;
            return true;
        }
    }

    /// <summary>
    /// A paste or copy is about to write the clipboard: capture must stop holding it open for a slow Excel
    /// render so the write lands first. Nested writers (copy fallback inside paste) keep the flag raised.
    /// </summary>
    internal static class ClipboardPriority
    {
        static int _writers;

        internal static void BeginWrite() => Interlocked.Increment(ref _writers);
        internal static void EndWrite() => Interlocked.Decrement(ref _writers);
        internal static bool WriteWaiting => Volatile.Read(ref _writers) > 0;
    }

    /// <summary>How one raw clipboard write ended. Busy means another app held the clipboard: retry the same write, never downgrade it.</summary>
    internal enum ClipboardWriteState { Written, Busy, Failed }

    internal static class ClipboardWriteRule
    {
        internal static bool Succeeded(ClipboardWriteState state) => state == ClipboardWriteState.Written;

        /// <summary>Only a format failure may fall back to plain text; a busy clipboard must be retried as-is.</summary>
        internal static bool FallBackToText(ClipboardWriteState state) => state == ClipboardWriteState.Failed;

        /// <summary>
        /// A guarded write (plain hotkey) expects the clipboard version it read. 0 means unguarded (normal
        /// paste/copy); otherwise a newer copy must not be overwritten.
        /// </summary>
        internal static bool SequenceStillMatches(uint expected, uint current) => expected == 0 || expected == current;
    }

    /// <summary>The clipboard changed after the caller read it (plain hotkey): abort without overwriting the newer copy.</summary>
    internal sealed class ClipboardChangedException : Exception
    {
        internal ClipboardChangedException() : base("The clipboard changed while Clip was getting ready.") { }
    }

    /// <summary>
    /// A write failed after Clip had already emptied the clipboard, so the version changed to Clip's own failed
    /// attempt. The guarded retry must accept that version (but still reject any newer foreign copy).
    /// </summary>
    internal sealed class ClipboardWriteFailedException : InvalidOperationException
    {
        internal uint FailedSequence { get; }
        internal ClipboardWriteFailedException(string message, uint failedSequence) : base(message) => FailedSequence = failedSequence;
    }

    /// <summary>Bounds one clipboard-write campaign: one retry loop, with every STA call capped by the time left.</summary>
    internal static class ClipboardWritePlan
    {
        /// <summary>Total wait one paste/copy spends on the clipboard before it reports failure to the page.</summary>
        internal const int BudgetMs = 8000;

        /// <summary>Timeout for the next writer-STA call, or 0 when the campaign's budget is spent.</summary>
        internal static int CallTimeoutMs(long elapsedMs, int budgetMs, int capMs)
        {
            long remaining = budgetMs - elapsedMs;
            if (remaining <= 0 || capMs <= 0) return 0;
            return (int)Math.Min(capMs, remaining);
        }

        /// <summary>Wait before retry <paramref name="attempt"/>, capped by the time left, or -1 when no retry fits.</summary>
        internal static int RetryWaitMs(long elapsedMs, int budgetMs, int attempt, int[] delays)
        {
            if (delays == null || attempt < 0 || attempt >= delays.Length) return -1;
            long remaining = budgetMs - elapsedMs;
            if (remaining <= 0) return -1;
            return (int)Math.Min(delays[attempt], remaining);
        }
    }

    /// <summary>Real PNG payload length from its chunk structure, ignoring stale bytes past IEND.</summary>
    internal static class PngFile
    {
        static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>Offset just past the first IEND chunk (which must be empty), or -1 when incomplete/invalid.</summary>
        internal static int Length(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 8) return -1;
            for (int i = 0; i < 8; i++) if (bytes[i] != Signature[i]) return -1;
            long pos = 8;
            while (pos + 12 <= bytes.Length)
            {
                long length = ((long)bytes[pos] << 24) | ((long)bytes[pos + 1] << 16) | ((long)bytes[pos + 2] << 8) | bytes[pos + 3];
                long end = pos + 12 + length;
                if (end > bytes.Length) return -1;
                if (bytes[pos + 4] == (byte)'I' && bytes[pos + 5] == (byte)'E' && bytes[pos + 6] == (byte)'N' && bytes[pos + 7] == (byte)'D')
                    return length == 0 ? (int)end : -1;
                pos = end;
            }
            return -1;
        }
    }

    /// <summary>CF_DIB bytes to a .bmp file image (so the imaging stack decodes it) and a header-only size read.</summary>
    internal static class DibFile
    {
        const int FileHeaderBytes = 14;
        const int BiBitfields = 3, BiAlphaBitfields = 6;

        /// <summary>Palette bytes after the header/masks: 2^bpp entries only for bits &lt;= 8 with biClrUsed == 0.</summary>
        internal static long PaletteBytes(int bits, uint used) =>
            (bits <= 8 && used == 0 ? 1L << bits : used) * 4;

        /// <summary>Width and height from the BITMAPINFOHEADER; false for anything that is not a plausible DIB.</summary>
        internal static bool TryDimensions(byte[] dib, out int width, out int height)
        {
            width = height = 0;
            if (dib == null || dib.Length < 40) return false;
            int header = BitConverter.ToInt32(dib, 0);
            if (header < 40 || header > dib.Length) return false;
            width = BitConverter.ToInt32(dib, 4);
            int h = BitConverter.ToInt32(dib, 8);
            height = h == int.MinValue ? 0 : Math.Abs(h); // negative height = top-down
            return width > 0 && height > 0;
        }

        /// <summary>
        /// Real DIB payload length (header, optional masks, palette, stride * rows), or dib.Length when the header
        /// is invalid/unrecognized or the computed length exceeds the bytes actually present.
        /// </summary>
        internal static int TrimmedLength(byte[] dib)
        {
            if (!TryDimensions(dib, out int w, out int h)) return dib?.Length ?? 0;
            int header = BitConverter.ToInt32(dib, 0);
            int bits = BitConverter.ToUInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            if (bits == 0 || bits > 32 || (compression != 0 && compression != BiBitfields && compression != BiAlphaBitfields))
                return dib.Length;
            uint used = BitConverter.ToUInt32(dib, 32);
            int masks = header == 40 ? (compression == BiBitfields ? 12 : compression == BiAlphaBitfields ? 16 : 0) : 0;
            long palette = PaletteBytes(bits, used);
            long stride = (((long)w * bits + 31) / 32) * 4;
            long fixedPart = header + masks + palette;
            if (fixedPart > dib.Length || stride > (dib.Length - fixedPart) / h) return dib.Length;
            return (int)(fixedPart + stride * h);
        }

        /// <summary>The same pixels with a BITMAPFILEHEADER in front; null when the DIB header is not usable.</summary>
        internal static byte[] ToBmp(byte[] dib)
        {
            if (!TryDimensions(dib, out _, out _)) return null;
            int header = BitConverter.ToInt32(dib, 0);
            int bits = BitConverter.ToUInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            uint used = BitConverter.ToUInt32(dib, 32);
            int masks = header == 40 ? (compression == BiBitfields ? 12 : compression == BiAlphaBitfields ? 16 : 0) : 0;
            long palette = PaletteBytes(bits, used);
            long offset = FileHeaderBytes + header + masks + palette;
            if (offset > FileHeaderBytes + dib.Length) return null;
            var bmp = new byte[FileHeaderBytes + dib.Length];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
            BitConverter.GetBytes((int)offset).CopyTo(bmp, 10);
            Buffer.BlockCopy(dib, 0, bmp, FileHeaderBytes, dib.Length);
            return bmp;
        }
    }

    /// <summary>Which image blob to copy. Declared sizes only: no pixels, no clipboard.</summary>
    internal enum ChosenImage { None, Png, Dib, DibV5 }

    /// <summary>PNG, else CF_DIB, else CF_DIBV5. A size &lt;= 0 is absent (missing, empty, or not sized).</summary>
    internal static class ImageChoice
    {
        internal static ChosenImage Choose(long png, long dib, long dibV5)
        {
            if (png > 0) return ChosenImage.Png;
            if (dib > 0) return ChosenImage.Dib;
            if (dibV5 > 0) return ChosenImage.DibV5;
            return ChosenImage.None;
        }
    }

    /// <summary>One clipboard format as logged. A negative size was not read, so the source app was not asked to render it.</summary>
    internal readonly struct FormatSize
    {
        internal readonly string Name;
        internal readonly long Bytes;
        internal FormatSize(string name, long bytes) { Name = name; Bytes = bytes; }
    }

    /// <summary>The capture log line. Sizes already in hand only; "unread" is a format this capture did not render.</summary>
    internal static class FormatSizes
    {
        internal static string Line(IReadOnlyList<FormatSize> notes)
        {
            if (notes == null || notes.Count == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < notes.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(notes[i].Name).Append(' ');
                sb.Append(notes[i].Bytes < 0 ? "unread" : notes[i].Bytes.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
