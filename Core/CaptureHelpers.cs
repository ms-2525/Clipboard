using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Clip.Core
{
    /// <summary>Pure rules for the capture thread: no WPF, no clipboard, so tests can assert them.</summary>
    internal static class CaptureRetry
    {
        /// <summary>Waits between attempts to open a clipboard another app holds: 1.5 s in all, short first.</summary>
        internal static readonly int[] LockBackoffMs = { 10, 20, 40, 80, 150, 250, 400, 550 };

        /// <summary>Wait before retry number <paramref name="attempt"/> (0-based), or -1 when the budget is spent.</summary>
        internal static int DelayMs(int attempt) =>
            attempt >= 0 && attempt < LockBackoffMs.Length ? LockBackoffMs[attempt] : -1;
    }

    /// <summary>CF_DIB bytes to a .bmp file image (so the imaging stack decodes it) and a header-only size read.</summary>
    internal static class DibFile
    {
        const int FileHeaderBytes = 14;
        const int BiBitfields = 3, BiAlphaBitfields = 6;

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

        /// <summary>The same pixels with a BITMAPFILEHEADER in front; null when the DIB header is not usable.</summary>
        internal static byte[] ToBmp(byte[] dib)
        {
            if (!TryDimensions(dib, out _, out _)) return null;
            int header = BitConverter.ToInt32(dib, 0);
            int bits = BitConverter.ToUInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            uint used = BitConverter.ToUInt32(dib, 32);
            int masks = header == 40 ? (compression == BiBitfields ? 12 : compression == BiAlphaBitfields ? 16 : 0) : 0;
            long palette = (bits <= 8 && used == 0 ? 1L << bits : used) * 4;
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
