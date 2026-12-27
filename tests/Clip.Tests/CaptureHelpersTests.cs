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

        [Theory]
        [InlineData(false, 0L, true)]
        [InlineData(true, 1000L, false)]
        [InlineData(true, 29_999L, false)]
        [InlineData(true, 30_000L, true)]
        public void ExcelGuard_RetriesAStuckAskOnlyAfterTheCooldown(bool priorAlive, long ageMs, bool ask)
        {
            Assert.Equal(ask, ExcelGuardRules.ShouldAsk(priorAlive, ageMs));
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
    }
}
