using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Clip.Core
{
    /// <summary>
    /// CF_HDROP ("FileDrop"): the DROPFILES header plus a double-NUL-terminated UTF-16 path list. Kept in Core so
    /// capture, paste and tests share one encoder/decoder for Explorer's file clipboard payload.
    /// </summary>
    internal static class FileDropCodec
    {
        const int HeaderBytes = 20; // DROPFILES: pFiles, pt.x, pt.y, fNC, fWide
        const uint DropEffectCopy = 1; // DROPEFFECT_COPY
        const string FileDropFormat = "FileDrop";
        const string DropEffectFormat = "Preferred DropEffect";

        /// <summary>Raw CF_HDROP bytes for paths, or null when there is no path.</summary>
        public static byte[] Encode(IEnumerable<string> paths)
        {
            var clean = new List<string>();
            if (paths != null)
                foreach (var path in paths)
                    if (!string.IsNullOrEmpty(path)) clean.Add(path);
            if (clean.Count == 0) return null;

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms, Encoding.Unicode);
            w.Write(HeaderBytes); // pFiles: offset of the first path from the block start
            w.Write(0);           // pt.x
            w.Write(0);           // pt.y
            w.Write(0);           // fNC
            w.Write(1);           // fWide: UTF-16 paths
            foreach (var path in clean)
            {
                w.Write(Encoding.Unicode.GetBytes(path));
                w.Write((ushort)0);
            }
            w.Write((ushort)0); // empty string ends the list
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>Paths from raw CF_HDROP bytes, or null when the block is malformed or empty.</summary>
        public static string[] Decode(byte[] data)
        {
            if (data == null || data.Length < HeaderBytes) return null;
            int start = BitConverter.ToInt32(data, 0);
            bool wide = BitConverter.ToInt32(data, 16) != 0;
            if (start < HeaderBytes || start >= data.Length) return null;
            string all = wide
                ? Encoding.Unicode.GetString(data, start, (data.Length - start) & ~1)
                : DecodeAnsi(data, start);
            var paths = new List<string>();
            foreach (var path in all.Split('\0'))
            {
                if (path.Length == 0) break;
                paths.Add(path);
            }
            return paths.Count == 0 ? null : paths.ToArray();
        }

        /// <summary>Legacy fWide=0 CF_HDROP is in the system ANSI code page, not UTF-8 (Encoding.Default on .NET Core).</summary>
        static string DecodeAnsi(byte[] data, int start)
        {
            int length = data.Length - start;
            if (length <= 0) return "";
            var bytes = new byte[length];
            Buffer.BlockCopy(data, start, bytes, 0, length);
            int chars = MultiByteToWideChar(0, 0, bytes, length, null, 0);
            if (chars <= 0) return "";
            // A char[] keeps embedded NULs; a StringBuilder P/Invoke buffer stops at the first path.
            var wide = new char[chars];
            int written = MultiByteToWideChar(0, 0, bytes, length, wide, chars);
            return written <= 0 ? "" : new string(wide, 0, written);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] multiByteStr, int cbMultiByte,
            [Out] char[] wideCharStr, int cchWideChar);

        /// <summary>Path list of a "files" row: Uris when present, else its text plane, one path per line.</summary>
        public static string[] PathsOf(ClipboardItem item)
        {
            string list = item?.Uris;
            if (string.IsNullOrEmpty(list)) list = item?.Text;
            if (string.IsNullOrEmpty(list)) return null;
            return list.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Formats for pasting a "files" row: always include CF_HDROP (older rows stored only the path text) and
        /// force a copy effect. A raw snapshot from a Ctrl+X copy carries "move", which would make Explorer move
        /// the files out of their folder when the history clip is pasted later.
        /// </summary>
        public static List<(string fmt, byte[] bytes)> ForPaste(ClipboardItem item)
        {
            var formats = item?.Formats != null
                ? new List<(string fmt, byte[] bytes)>(item.Formats)
                : new List<(string fmt, byte[] bytes)>();

            int dropAt = formats.FindIndex(f => string.Equals(f.fmt, FileDropFormat, StringComparison.OrdinalIgnoreCase));
            if (dropAt < 0 || Decode(formats[dropAt].bytes) == null)
            {
                if (dropAt >= 0) formats.RemoveAt(dropAt); // corrupt/empty snapshot blob: rebuild from the paths
                byte[] drop = Encode(PathsOf(item));
                if (drop == null) return new List<(string fmt, byte[] bytes)>(); // nothing pasteable
                formats.Insert(0, (FileDropFormat, drop));
            }

            byte[] copy = BitConverter.GetBytes(DropEffectCopy);
            int effect = formats.FindIndex(f => string.Equals(f.fmt, DropEffectFormat, StringComparison.OrdinalIgnoreCase));
            if (effect >= 0) formats[effect] = (formats[effect].fmt, copy);
            else formats.Add((DropEffectFormat, copy));
            return formats;
        }
    }
}
