using System;
using System.Linq;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public class CaptureHelpersTests
    {
        [Fact]
        public void BackoffIsBoundedToAboutOneAndAHalfSeconds()
        {
            Assert.Equal(1500, CaptureRetry.LockBackoffMs.Sum());
            Assert.Equal(10, CaptureRetry.DelayMs(0));
            Assert.Equal(-1, CaptureRetry.DelayMs(CaptureRetry.LockBackoffMs.Length));
            Assert.Equal(-1, CaptureRetry.DelayMs(-1));
        }

        static byte[] Dib24(int w, int h)
        {
            int stride = (w * 3 + 3) / 4 * 4;
            var dib = new byte[40 + stride * h];
            BitConverter.GetBytes(40).CopyTo(dib, 0);
            BitConverter.GetBytes(w).CopyTo(dib, 4);
            BitConverter.GetBytes(h).CopyTo(dib, 8);
            BitConverter.GetBytes((ushort)1).CopyTo(dib, 12);
            BitConverter.GetBytes((ushort)24).CopyTo(dib, 14);
            return dib;
        }

        [Fact]
        public void DibToBmpPrependsAFileHeaderPointingAtThePixels()
        {
            var dib = Dib24(3, 2);
            var bmp = DibFile.ToBmp(dib);
            Assert.Equal((byte)'B', bmp[0]);
            Assert.Equal(dib.Length + 14, BitConverter.ToInt32(bmp, 2));
            Assert.Equal(54, BitConverter.ToInt32(bmp, 10)); // 14 file header + 40 info header, no palette
            Assert.True(DibFile.TryDimensions(dib, out int w, out int h));
            Assert.Equal((3, 2), (w, h));
        }

        [Fact]
        public void DibWithPaletteAndBitfieldsMovesThePixelOffset()
        {
            var dib = Dib24(2, 2);
            BitConverter.GetBytes((ushort)8).CopyTo(dib, 14); // 8 bpp: 256-entry palette follows the header
            Assert.Equal(14 + 40 + 1024, BitConverter.ToInt32(DibFile.ToBmp(dib.Concat(new byte[1024]).ToArray()), 10));
            var fields = Dib24(2, 2);
            BitConverter.GetBytes(3).CopyTo(fields, 16); // BI_BITFIELDS: three masks
            Assert.Equal(14 + 40 + 12, BitConverter.ToInt32(DibFile.ToBmp(fields), 10));
        }

        [Fact]
        public void ImageChoicePrefersPngThenDibThenV5()
        {
            Assert.Equal(ChosenImage.Png, ImageChoice.Choose(4, 8, 12));
            Assert.Equal(ChosenImage.Dib, ImageChoice.Choose(0, 8, 12));
            Assert.Equal(ChosenImage.Dib, ImageChoice.Choose(-1, 1, 9));
            Assert.Equal(ChosenImage.DibV5, ImageChoice.Choose(0, 0, 12));
            Assert.Equal(ChosenImage.DibV5, ImageChoice.Choose(-1, -1, 1));
            Assert.Equal(ChosenImage.None, ImageChoice.Choose(0, 0, 0));
            Assert.Equal(ChosenImage.None, ImageChoice.Choose(-1, -5, 0));
        }

        [Fact]
        public void FormatSizesNamesEachFormatAndLeavesUnreadAlone()
        {
            var line = FormatSizes.Line(new[]
            {
                new FormatSize("UnicodeText", 26),
                new FormatSize("HTML Format", 44021),
                new FormatSize("Embed Source", -1)
            });
            Assert.Equal("UnicodeText 26, HTML Format 44021, Embed Source unread", line);
            Assert.Equal("", FormatSizes.Line(null));
            Assert.Equal("", FormatSizes.Line(new FormatSize[0]));
        }

        [Fact]
        public void FormatSizes_ZeroBytesIsARealSize()
        {
            Assert.Equal("Locale 0", FormatSizes.Line(new[] { new FormatSize("Locale", 0) }));
        }

        [Fact]
        public void FormatSizes_OneFormatHasNoComma()
        {
            Assert.Equal("PNG 12", FormatSizes.Line(new[] { new FormatSize("PNG", 12) }));
        }

        [Fact]
        public void GarbageIsNotADib()
        {
            Assert.Null(DibFile.ToBmp(new byte[10]));
            Assert.Null(DibFile.ToBmp(null));
            Assert.False(DibFile.TryDimensions(new byte[64], out _, out _));
        }
    }
}
