using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public class CaptureHelpersTests
    {
        [Fact]
        public void BackoffIsBoundedToAboutFiveSecondsWithShortFirstAndSmallSteps()
        {
            Assert.Equal(14, CaptureRetry.LockBackoffMs.Length);
            Assert.Equal(4800, CaptureRetry.LockBackoffMs.Sum());
            Assert.Equal(550, CaptureRetry.LockBackoffMs.Max()); // a newer copy supersedes within this step
            Assert.Equal(10, CaptureRetry.DelayMs(0));
            Assert.Equal(550, CaptureRetry.DelayMs(CaptureRetry.LockBackoffMs.Length - 1));
            Assert.Equal(-1, CaptureRetry.DelayMs(CaptureRetry.LockBackoffMs.Length));
            Assert.Equal(-1, CaptureRetry.DelayMs(-1));
        }

        [Fact]
        public void WriteBackoffUsesTheEightSecondBudgetWithoutExceedingIt()
        {
            Assert.True(ClipboardWritePlan.BudgetMs == 8000);
            Assert.Equal(7750, CaptureRetry.WriteBackoffMs.Sum());
            Assert.True(CaptureRetry.WriteBackoffMs.Sum() + 250 <= ClipboardWritePlan.BudgetMs);
            Assert.Equal(250, ClipboardWritePlan.RetryWaitMs(7750, ClipboardWritePlan.BudgetMs, CaptureRetry.WriteBackoffMs.Length - 1, CaptureRetry.WriteBackoffMs));
        }

        [Fact]
        public void ClipboardWritePlan_CapsEachCallAndRetryByTheRemainingBudget()
        {
            Assert.Equal(8000, ClipboardWritePlan.BudgetMs);
            Assert.Equal(8000, ClipboardWritePlan.CallTimeoutMs(0, ClipboardWritePlan.BudgetMs, 8000));
            Assert.Equal(3000, ClipboardWritePlan.CallTimeoutMs(5000, ClipboardWritePlan.BudgetMs, 8000));
            Assert.Equal(500, ClipboardWritePlan.CallTimeoutMs(7500, ClipboardWritePlan.BudgetMs, 8000));
            Assert.Equal(0, ClipboardWritePlan.CallTimeoutMs(8000, ClipboardWritePlan.BudgetMs, 8000));
            Assert.Equal(0, ClipboardWritePlan.CallTimeoutMs(9000, ClipboardWritePlan.BudgetMs, 8000));
            var delays = CaptureRetry.LockBackoffMs;
            Assert.Equal(10, ClipboardWritePlan.RetryWaitMs(0, ClipboardWritePlan.BudgetMs, 0, delays));
            Assert.Equal(5, ClipboardWritePlan.RetryWaitMs(7995, ClipboardWritePlan.BudgetMs, 7, delays));
            Assert.Equal(-1, ClipboardWritePlan.RetryWaitMs(8000, ClipboardWritePlan.BudgetMs, 0, delays));
            Assert.Equal(-1, ClipboardWritePlan.RetryWaitMs(0, ClipboardWritePlan.BudgetMs, delays.Length, delays));
            Assert.Equal(-1, ClipboardWritePlan.RetryWaitMs(0, ClipboardWritePlan.BudgetMs, -1, delays));
        }

        [Fact]
        public void ClipboardWritePlan_RetriesBusyWritesAcrossMostOfTheBudget()
        {
            var delays = CaptureRetry.WriteBackoffMs;
            Assert.Equal(10, ClipboardWritePlan.RetryWaitMs(0, ClipboardWritePlan.BudgetMs, 0, delays));
            Assert.Equal(400, ClipboardWritePlan.RetryWaitMs(500, ClipboardWritePlan.BudgetMs, 6, delays));
            Assert.Equal(-1, ClipboardWritePlan.RetryWaitMs(8000, ClipboardWritePlan.BudgetMs, 0, delays));
            Assert.Equal(-1, ClipboardWritePlan.RetryWaitMs(0, ClipboardWritePlan.BudgetMs, delays.Length, delays));
        }

        [Fact]
        public async Task ClipboardActionQueue_RunsInRequestOrderAndContinuesAfterAFailure()
        {
            var queue = new ClipboardActionQueue();
            var log = new List<string>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            queue.Enqueue(async () =>
            {
                log.Add("copy-start");
                await gate.Task;
                log.Add("copy-end");
            });
            queue.Enqueue(() =>
            {
                log.Add("copy2");
                throw new InvalidOperationException("boom");
            });
            queue.Enqueue(() =>
            {
                log.Add("paste");
                done.SetResult();
                return Task.CompletedTask;
            });

            Assert.Equal(new[] { "copy-start" }, log); // the second action waits for the first
            Assert.True(queue.Busy);
            gate.SetResult();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await queue.Idle;
            Assert.Equal(new[] { "copy-start", "copy-end", "copy2", "paste" }, log);
            Assert.False(queue.Busy);
        }

        [Fact]
        public void ClipboardWriteRule_OnlyAFormatFailureMayDowngradeToPlainText()
        {
            Assert.True(ClipboardWriteRule.Succeeded(ClipboardWriteState.Written));
            Assert.False(ClipboardWriteRule.Succeeded(ClipboardWriteState.Busy));
            Assert.False(ClipboardWriteRule.Succeeded(ClipboardWriteState.Failed));
            Assert.False(ClipboardWriteRule.FallBackToText(ClipboardWriteState.Written));
            Assert.False(ClipboardWriteRule.FallBackToText(ClipboardWriteState.Busy));
            Assert.True(ClipboardWriteRule.FallBackToText(ClipboardWriteState.Failed));
        }

        [Theory]
        [InlineData(0u, 0u, true)]     // unguarded write (normal paste/copy)
        [InlineData(0u, 42u, true)]
        [InlineData(7u, 7u, true)]     // still the version the plain hotkey read
        [InlineData(7u, 8u, false)]    // a newer copy replaced it: never overwrite
        public void ClipboardWriteRule_GuardedWriteRefusesANewerClipboardVersion(uint expected, uint current, bool matches)
        {
            Assert.Equal(matches, ClipboardWriteRule.SequenceStillMatches(expected, current));
        }

        [Fact]
        public void ClipboardWriteFailedException_CarriesFailedSequence()
        {
            var ex = new ClipboardWriteFailedException("busy", 42u);
            Assert.IsAssignableFrom<InvalidOperationException>(ex);
            Assert.Equal(42u, ex.FailedSequence);
        }

        [Fact]
        public void CaptureSequence_IgnoresRepeatedNotificationsForTheSameCopy()
        {
            uint last = 0;
            Assert.True(CaptureSequence.IsNew(ref last, 42));
            Assert.False(CaptureSequence.IsNew(ref last, 42));
            Assert.False(CaptureSequence.IsNew(ref last, 42));
            Assert.True(CaptureSequence.IsNew(ref last, 43));
            Assert.Equal(43u, last);
            Assert.True(CaptureSequence.IsNew(ref last, 0)); // no counter: never swallow
        }

        [Fact]
        public void ClipboardPriority_IsRaisedWhileNestedWritersRunAndClearedAfter()
        {
            Assert.False(ClipboardPriority.WriteWaiting);
            ClipboardPriority.BeginWrite();
            ClipboardPriority.BeginWrite();
            Assert.True(ClipboardPriority.WriteWaiting);
            ClipboardPriority.EndWrite();
            Assert.True(ClipboardPriority.WriteWaiting);
            ClipboardPriority.EndWrite();
            Assert.False(ClipboardPriority.WriteWaiting);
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

        static byte[] MinimalPng()
        {
            var sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            var ihdr = new byte[25]; // length 13 + type + 13 data + CRC
            ihdr[3] = 13;
            ihdr[4] = (byte)'I'; ihdr[5] = (byte)'H'; ihdr[6] = (byte)'D'; ihdr[7] = (byte)'R';
            var iend = new byte[12]; // length 0 + type + CRC
            iend[4] = (byte)'I'; iend[5] = (byte)'E'; iend[6] = (byte)'N'; iend[7] = (byte)'D';
            return sig.Concat(ihdr).Concat(iend).ToArray();
        }

        [Fact]
        public void PngLengthFindsTheEndOfTheIendChunk()
        {
            var png = MinimalPng();
            Assert.Equal(png.Length, PngFile.Length(png));
            Assert.Equal(png.Length, PngFile.Length(png.Concat(new byte[] { 1, 2, 3, 4 }).ToArray())); // garbage past IEND ignored
        }

        [Fact]
        public void PngLengthRejectsIncompleteOrInvalidData()
        {
            var png = MinimalPng();
            Assert.Equal(-1, PngFile.Length(png[..^1])); // truncated IEND
            Assert.Equal(-1, PngFile.Length(png[..^12])); // missing IEND
            var bad = (byte[])png.Clone();
            bad[0] = 0;
            Assert.Equal(-1, PngFile.Length(bad));
            Assert.Equal(-1, PngFile.Length(null));
            Assert.Equal(-1, PngFile.Length(new byte[4]));
        }

        [Fact]
        public void DibTrimmedLengthDropsTrailingGarbage()
        {
            var dib = Dib24(3, 2);
            var padded = dib.Concat(new byte[9]).ToArray();
            Assert.Equal(dib.Length, DibFile.TrimmedLength(padded));
            Assert.Equal(dib.Length, DibFile.TrimmedLength(dib));
        }

        [Fact]
        public void DibTrimmedLengthFallsBackToActualLengthWhenInvalid()
        {
            Assert.Equal(10, DibFile.TrimmedLength(new byte[10]));
            Assert.Equal(64, DibFile.TrimmedLength(new byte[64]));
            Assert.Equal(0, DibFile.TrimmedLength(null));
        }

        static int DibStride(int w, int bits) => (w * bits + 31) / 32 * 4;

        static byte[] Dib(int w, int h, int bits, int compression = 0, uint used = 0, int header = 40)
        {
            int masks = header == 40 ? (compression == 3 ? 12 : compression == 6 ? 16 : 0) : 0;
            long palette = (bits <= 8 && used == 0 ? 1L << bits : used) * 4;
            var dib = new byte[header + masks + palette + DibStride(w, bits) * Math.Abs(h)];
            BitConverter.GetBytes(header).CopyTo(dib, 0);
            BitConverter.GetBytes(w).CopyTo(dib, 4);
            BitConverter.GetBytes(h).CopyTo(dib, 8);
            BitConverter.GetBytes((ushort)1).CopyTo(dib, 12);
            BitConverter.GetBytes((ushort)bits).CopyTo(dib, 14);
            BitConverter.GetBytes(compression).CopyTo(dib, 16);
            BitConverter.GetBytes(used).CopyTo(dib, 32);
            return dib;
        }

        [Theory]
        [InlineData(8, 0, 1024)]
        [InlineData(8, 16, 64)]
        [InlineData(4, 0, 64)]
        [InlineData(4, 3, 12)]
        [InlineData(24, 5, 20)]
        public void DibPaletteBytesMatchTrimmedLengthAndBmpOffset(int bits, int used, int paletteBytes)
        {
            var dib = Dib(2, 2, bits, used: (uint)used);
            int expected = 40 + paletteBytes + DibStride(2, bits) * 2;
            Assert.Equal(expected, dib.Length);
            Assert.Equal(expected, DibFile.TrimmedLength(dib));
            Assert.Equal(14 + 40 + paletteBytes, BitConverter.ToInt32(DibFile.ToBmp(dib), 10));
        }

        [Fact]
        public void DibBitmapInfoHeaderMasksShiftOffsetAndTrimmedLength()
        {
            var bitfields = Dib(2, 2, 32, compression: 3);
            Assert.Equal(40 + 12 + 8 * 2, bitfields.Length);
            Assert.Equal(40 + 12 + 16, DibFile.TrimmedLength(bitfields));
            Assert.Equal(14 + 40 + 12, BitConverter.ToInt32(DibFile.ToBmp(bitfields), 10));

            var alpha = Dib(2, 2, 32, compression: 6);
            Assert.Equal(40 + 16 + 8 * 2, alpha.Length);
            Assert.Equal(40 + 16 + 16, DibFile.TrimmedLength(alpha));
            Assert.Equal(14 + 40 + 16, BitConverter.ToInt32(DibFile.ToBmp(alpha), 10));
        }

        [Fact]
        public void DibV5HeaderUses124BytesWithoutExtraMasks()
        {
            var v5 = Dib(2, 2, 32, compression: 3, header: 124);
            Assert.Equal(124 + 8 * 2, v5.Length);
            Assert.Equal(124 + 16, DibFile.TrimmedLength(v5));
            Assert.Equal(14 + 124, BitConverter.ToInt32(DibFile.ToBmp(v5), 10));
        }

        [Fact]
        public void DibTopDownNegativeHeightUsesAbsoluteHeight()
        {
            var down = Dib(2, -2, 32);
            Assert.True(DibFile.TryDimensions(down, out int w, out int h));
            Assert.Equal((2, 2), (w, h));
            Assert.Equal(down.Length, DibFile.TrimmedLength(down));
            Assert.Equal(14 + 40, BitConverter.ToInt32(DibFile.ToBmp(down), 10));
        }

        [Fact]
        public void DibTrimmedLengthDropsTrailingGarbageAcrossHeaderVariants()
        {
            var palette = Dib(2, 2, 8, used: 16);
            Assert.Equal(palette.Length, DibFile.TrimmedLength(palette.Concat(new byte[13]).ToArray()));
            var bitfields = Dib(2, 2, 32, compression: 3);
            Assert.Equal(bitfields.Length, DibFile.TrimmedLength(bitfields.Concat(new byte[7]).ToArray()));
            var v5 = Dib(2, -2, 32, compression: 3, header: 124);
            Assert.Equal(v5.Length, DibFile.TrimmedLength(v5.Concat(new byte[11]).ToArray()));
        }
    }
}
