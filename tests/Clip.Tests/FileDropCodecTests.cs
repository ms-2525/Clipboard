using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public class FileDropCodecTests
    {
        [Fact]
        public void EncodeDecode_RoundTripsUnicodePathsAndHeader()
        {
            var paths = new[] { @"C:\Users\A\report final.xlsx", @"D:\खाता\नमूना – copy.txt", @"C:\empty name.txt" };
            var raw = FileDropCodec.Encode(paths);
            Assert.NotNull(raw);
            Assert.Equal(20, BitConverter.ToInt32(raw, 0)); // pFiles = right after DROPFILES
            Assert.Equal(1, BitConverter.ToInt32(raw, 16)); // fWide
            Assert.Equal(paths, FileDropCodec.Decode(raw));
        }

        [Fact]
        public void Encode_ReturnsNullWithoutUsablePaths_AndDecodeRejectsGarbage()
        {
            Assert.Null(FileDropCodec.Encode(null));
            Assert.Null(FileDropCodec.Encode(new[] { "", null }));
            Assert.Null(FileDropCodec.Decode(null));
            Assert.Null(FileDropCodec.Decode(new byte[10]));
            var raw = FileDropCodec.Encode(new[] { @"C:\a.txt" });
            raw[0] = 4; // pFiles before the header
            Assert.Null(FileDropCodec.Decode(raw));
        }

        [Fact]
        public void Decode_LegacyNonWideFileDropUsesAnsiBytesAndKeepsEveryPath()
        {
            var first = Encoding.ASCII.GetBytes("C:\\caf").Concat(new byte[] { 0xE9 })
                .Concat(Encoding.ASCII.GetBytes(".txt\0")).ToArray();
            var second = Encoding.ASCII.GetBytes("D:\\two.txt\0\0");
            var payload = first.Concat(second).ToArray();
            var raw = new byte[20 + payload.Length];
            BitConverter.GetBytes(20).CopyTo(raw, 0); // pFiles
            BitConverter.GetBytes(0).CopyTo(raw, 16); // fWide = 0 (ANSI)
            payload.CopyTo(raw, 20);

            var expectedFirst = "C:\\caf" + Ansi(new byte[] { 0xE9 }) + ".txt";
            Assert.Equal(new[] { expectedFirst, "D:\\two.txt" }, FileDropCodec.Decode(raw));
        }

        static string Ansi(byte[] bytes)
        {
            int n = MultiByteToWideChar(0, 0, bytes, bytes.Length, null, 0);
            var buf = new char[n];
            MultiByteToWideChar(0, 0, bytes, bytes.Length, buf, n);
            return new string(buf, 0, n);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] multiByteStr, int cbMultiByte,
            [Out] char[] wideCharStr, int cchWideChar);

        [Fact]
        public void ForPaste_KeepsSnapshottedFormats_AndForcesCopyInsteadOfMove()
        {
            var originalDrop = FileDropCodec.Encode(new[] { @"C:\cut\file.txt" });
            var moveEffect = BitConverter.GetBytes((uint)2); // DROPEFFECT_MOVE from Ctrl+X
            var item = new ClipboardItem
            {
                Kind = "files",
                Uris = @"C:\cut\file.txt",
                Formats = new List<(string fmt, byte[] bytes)>
                {
                    ("FileDrop", originalDrop),
                    ("Preferred DropEffect", moveEffect),
                    ("Shell IDList Array", new byte[] { 1, 2, 3 })
                }
            };

            var formats = FileDropCodec.ForPaste(item);

            Assert.Equal(new[] { "FileDrop", "Preferred DropEffect", "Shell IDList Array" }, formats.Select(f => f.fmt));
            Assert.Same(originalDrop, formats[0].bytes);
            Assert.Equal(1u, BitConverter.ToUInt32(formats[1].bytes, 0)); // DROPEFFECT_COPY
            Assert.Equal(new byte[] { 1, 2, 3 }, formats[2].bytes);
            Assert.Equal(moveEffect, item.Formats[1].bytes); // caller's snapshot is never mutated
        }

        [Fact]
        public void ForPaste_RebuildsFileDropForOlderRowsThatStoredOnlyPaths()
        {
            var item = new ClipboardItem
            {
                Kind = "files",
                Uris = "C:\\one.txt\r\nC:\\two.txt",
                Text = "C:\\ignored.txt",
                Formats = new List<(string fmt, byte[] bytes)>()
            };

            var formats = FileDropCodec.ForPaste(item);

            Assert.Equal(new[] { "FileDrop", "Preferred DropEffect" }, formats.Select(f => f.fmt));
            Assert.Equal(new[] { @"C:\one.txt", @"C:\two.txt" }, FileDropCodec.Decode(formats[0].bytes));
            Assert.Equal(1u, BitConverter.ToUInt32(formats[1].bytes, 0));
            Assert.Empty(item.Formats);
        }

        [Fact]
        public void ForPaste_FilesRowWithoutPathsOffersNothing_SoPasteFailsInsteadOfBlankWrite()
        {
            var item = new ClipboardItem { Kind = "files", Uris = "", Text = "", Formats = null };
            Assert.Empty(FileDropCodec.ForPaste(item));
        }

        [Fact]
        public void ForPaste_RebuildsMalformedSnapshotDropAndRefusesPathlessDrop()
        {
            var withPaths = new ClipboardItem
            {
                Kind = "files",
                Uris = "C:\\one.txt\r\nC:\\two.txt",
                Formats = new List<(string fmt, byte[] bytes)>
                {
                    ("Preferred DropEffect", BitConverter.GetBytes(1u)),
                    ("FileDrop", new byte[4])
                }
            };
            var rebuilt = FileDropCodec.ForPaste(withPaths);
            Assert.Equal(new[] { "FileDrop", "Preferred DropEffect" }, rebuilt.Select(f => f.fmt));
            Assert.Equal(new[] { @"C:\one.txt", @"C:\two.txt" }, FileDropCodec.Decode(rebuilt[0].bytes));

            var pathless = new ClipboardItem
            {
                Kind = "files",
                Uris = "",
                Text = "",
                Formats = new List<(string fmt, byte[] bytes)> { ("Preferred DropEffect", BitConverter.GetBytes(2u)) }
            };
            Assert.Empty(FileDropCodec.ForPaste(pathless));
        }

        [Fact]
        public void PathsOf_FallsBackToTextWhenUrisIsEmpty()
        {
            var item = new ClipboardItem { Kind = "files", Uris = null, Text = "C:\\a.txt\nC:\\b.txt" };
            Assert.Equal(new[] { @"C:\a.txt", @"C:\b.txt" }, FileDropCodec.PathsOf(item));
            Assert.Null(FileDropCodec.PathsOf(new ClipboardItem { Kind = "files" }));
        }
    }
}
