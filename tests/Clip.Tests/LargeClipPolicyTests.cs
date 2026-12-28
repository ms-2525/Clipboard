using System.Linq;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class LargeClipPolicyTests
    {
        [Fact]
        public void TakeTopRows_StopsAt500Lines()
        {
            var text = string.Join("\n", Enumerable.Range(1, 1000).Select(i => $"r{i}\tc{i}")) + "\n";
            var head = LargeClipPolicy.TakeTopRows(text, 500);
            Assert.Equal(500, LargeClipPolicy.Shape(head).rows);
            Assert.StartsWith("r1\tc1", head);
            Assert.Contains("r500\tc500", head);
            Assert.DoesNotContain("r501", head);
        }

        [Fact]
        public void TakeTopRows_SingleHugeLine_IsCharCapped()
        {
            // One row of 5M chars: the row cap never fires, so the char cap must.
            var text = new string('x', 5_000_000);
            var head = LargeClipPolicy.TakeTopRows(text, 500);
            Assert.True(head.Length <= LargeClipPolicy.PreviewChars);
            Assert.True(head.Length > 0);
            Assert.True(text.Length > head.Length); // host reports truncated = totalChars > preview.Length
        }

        [Fact]
        public void TakeTopRows_CharCap_NeverSplitsSurrogatePair()
        {
            // Emoji straddles the cap: high surrogate at cap-1, low at cap.
            var text = new string('x', LargeClipPolicy.PreviewChars - 1) + "\U0001F600" + new string('y', 100);
            var head = LargeClipPolicy.TakeTopRows(text, 500);
            Assert.Equal(LargeClipPolicy.PreviewChars - 1, head.Length);
            Assert.False(char.IsHighSurrogate(head[head.Length - 1]));
        }

        [Fact]
        public void Shape_CountsRowsAndCols()
        {
            var (rows, cols) = LargeClipPolicy.Shape("a\tb\tc\n1\t2\t3\n");
            Assert.Equal(2, rows);
            Assert.Equal(3, cols);
        }

        [Fact]
        public void Shape_WidestLine_WhenFirstRowIsShort()
        {
            // Excel trims trailing empty cells per row: a short top line must not shrink 10 columns to 5.
            string text = "a\tb\tc\td\te\n1\t2\t3\t4\t5\t6\t7\t8\t9\t10\n";
            var (rows, cols) = LargeClipPolicy.Shape(text);
            Assert.Equal(2, rows);
            Assert.Equal(10, cols);
        }

        [Fact]
        public void Shape_CountsLoneCarriageReturnsAsBreaks()
        {
            var (rows, cols) = LargeClipPolicy.Shape("a\tb\rc\td\r");
            Assert.Equal(2, rows);
            Assert.Equal(2, cols);
        }
        [Fact]
        public void Shape_QuotedHeaderNewlinesAreData_NotRows()
        {
            // The owner's Tally export: two "Additions" headers carry Alt+Enter line breaks.
            // Naively that is 5 physical lines x 5 first-fragment columns; logically 3 rows x 8.
            string text =
                "Sl. No.\tParticulars\tRate\tOpening WDV\t\"Additions 1st Half\n(upto 03/10)\"\t\"Additions 2nd Half\n(after 03/10)\"\tSale\tTotal\n" +
                "1\tA\t0.00%\t-\t-\t44,20,000\t-\t44,20,000\n" +
                "2\tB\t0.00%\t1,29,670\t-\t-\t39,355\t90,315\n";
            var (rows, cols) = LargeClipPolicy.Shape(text);
            Assert.Equal(3, rows);
            Assert.Equal(8, cols);
        }

        [Fact]
        public void TakeTopRows_NeverCutsInsideAQuotedCell()
        {
            string text =
                "Sl. No.\tParticulars\tRate\tOpening WDV\t\"Additions 1st Half\n(upto 03/10)\"\t\"Additions 2nd Half\n(after 03/10)\"\tSale\tTotal\n" +
                "1\tA\t0.00%\t-\t-\t44,20,000\t-\t44,20,000\n" +
                "2\tB\t0.00%\t1,29,670\t-\t-\t39,355\t90,315\n";
            string head = LargeClipPolicy.TakeTopRows(text, 2);
            Assert.Contains("(upto 03/10)", head);
            Assert.Contains("(after 03/10)", head);
            Assert.Contains("44,20,000", head);
            Assert.DoesNotContain("90,315", head);
            Assert.Equal(2, LargeClipPolicy.Shape(head).rows);
        }

        [Fact]
        public void TakeTopRows_Unquoted_CutsOnLoneCarriageReturn()
        {
            Assert.Equal("a\tb\r", LargeClipPolicy.TakeTopRows("a\tb\rc\td\r", 1));
            Assert.Equal("a\tb\rc\td\r", LargeClipPolicy.TakeTopRows("a\tb\rc\td\r", 5));
        }

        [Fact]
        public void TakeTopRows_Unquoted_PreservesCrLfBytes()
        {
            Assert.Equal("a\tb\r\n", LargeClipPolicy.TakeTopRows("a\tb\r\nc\td\r\n", 1));
        }

        [Fact]
        public void TooLarge_UsesUtf16Budget()
        {
            Assert.True(LargeClipPolicy.IsTooLarge(new string('a', 6_000_000), 10_000_000));
            Assert.False(LargeClipPolicy.IsTooLarge(new string('a', 1000), 10_000_000));
        }

        [Fact]
        public void ExcelSelection_OverBudgetSkipsBeforeClipboardRead()
        {
            const long tenMb = 10_485_760;
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(3_748_128, tenMb)); // owner's report
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(2_700_000, tenMb)); // 10.8 MB lower bound
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(600_000, tenMb)); // short-ID sheet ~2.4 MB
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(100_000, tenMb));
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(0, tenMb));
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(-5, tenMb));
        }

        [Fact]
        public void Shape_MatchesParseRows_OnRandomQuotedPayloads()
        {
            var random = new System.Random(20261227);
            const string alphabet = "ab \"\t\r\n";
            for (int n = 0; n < 5000; n++)
            {
                int length = random.Next(0, 60);
                var chars = new char[length];
                for (int i = 0; i < length; i++) chars[i] = alphabet[random.Next(alphabet.Length)];
                string text = new string(chars);
                var parsed = ClipExport.ParseRows(text);
                int widest = 0;
                foreach (var row in parsed) if (row.Count > widest) widest = row.Count;
                var expected = parsed.Count == 0 ? (0, 0) : (parsed.Count, widest == 0 ? 1 : widest);
                Assert.Equal(expected, LargeClipPolicy.Shape(text));
            }
        }

        [Fact]
        public void Shape_LargeQuotedTable_DoesNotAllocatePerCell()
        {
            var sb = new System.Text.StringBuilder(3_200_000);
            sb.Append("\"H1\nline\"\tH2\tH3\n");
            while (sb.Length < 3_000_000) sb.Append("\"cell\ntext\"\t123\t456\n");
            string text = sb.ToString();
            LargeClipPolicy.Shape(text); // warm any static/JIT cost
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            var (rows, cols) = LargeClipPolicy.Shape(text);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(rows > 100_000);
            Assert.Equal(3, cols);
            Assert.True(allocated < 64 * 1024, $"Shape allocated {allocated} bytes on a 3 MB quoted table");
        }

        [Fact]
        public void ExcelSelection_ScalesWithBudgetAndNeverOverflows()
        {
            const long tenMb = 10_485_760;
            Assert.Equal(4, LargeClipPolicy.ExcelLowerBoundBytesPerCell);
            long atBudget = tenMb / LargeClipPolicy.ExcelLowerBoundBytesPerCell;
            Assert.Equal(2_621_440, atBudget);
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(long.MaxValue / 10, tenMb));
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(long.MaxValue, tenMb));
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(atBudget, tenMb)); // exactly at budget
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(atBudget + 1, tenMb));
            const long fifteenMb = 15_728_640;
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(786_433, fifteenMb)); // no longer false-skipped
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(2_621_440, fifteenMb));
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(2_621_441, fifteenMb)); // 2-col one-char cells ~13.1 MB fits
            long fifteenAtBudget = fifteenMb / LargeClipPolicy.ExcelLowerBoundBytesPerCell;
            Assert.Equal(3_932_160, fifteenAtBudget);
            Assert.False(LargeClipPolicy.IsExcelSelectionTooLarge(fifteenAtBudget, fifteenMb));
            Assert.True(LargeClipPolicy.IsExcelSelectionTooLarge(fifteenAtBudget + 1, fifteenMb));
        }

        [Fact]
        public void ExcelArea_ScanCapSkipsOnlyWhenAreaAloneExceedsBudget()
        {
            const long tenMb = 10_485_760;
            Assert.Equal(2, LargeClipPolicy.ExcelAreaLowerBoundBytesPerCell);
            long areaAtBudget = tenMb / LargeClipPolicy.ExcelAreaLowerBoundBytesPerCell;
            Assert.Equal(5_242_880, areaAtBudget);
            Assert.False(LargeClipPolicy.IsExcelAreaTooLarge(LargeClipPolicy.ExcelGuardScanCapCells, tenMb)); // at cap: count non-empty
            Assert.False(LargeClipPolicy.IsExcelAreaTooLarge(LargeClipPolicy.ExcelGuardScanCapCells + 1, tenMb)); // over cap but area bound fits
            Assert.False(LargeClipPolicy.IsExcelAreaTooLarge(areaAtBudget, tenMb)); // exactly at budget
            Assert.True(LargeClipPolicy.IsExcelAreaTooLarge(areaAtBudget + 1, tenMb)); // over cap and over budget
            const long eightMb = 8_000_000;
            Assert.False(LargeClipPolicy.IsExcelAreaTooLarge(LargeClipPolicy.ExcelGuardScanCapCells, eightMb));
            Assert.True(LargeClipPolicy.IsExcelAreaTooLarge(LargeClipPolicy.ExcelGuardScanCapCells + 1, eightMb));
            Assert.False(LargeClipPolicy.IsExcelAreaTooLarge(LargeClipPolicy.ExcelGuardScanCapCells + 1, long.MaxValue)); // huge but budget allows: normal path
        }

        [Fact]
        public void PartialWarning_NamesDroppedFormatsAndBudget()
        {
            string warning = LargeClipPolicy.PartialWarning(new[] { "Biff12", "HTML Format" }, false, 15 * 1024 * 1024);
            Assert.Contains("Biff12, HTML Format", warning);
            Assert.Contains("15 MB", warning);
            Assert.Contains("not saved", warning);
        }

        [Fact]
        public void PartialWarning_PlainLossAndNone()
        {
            string forced = LargeClipPolicy.PartialWarning(null, true, 15 * 1024 * 1024);
            Assert.Contains("only plain text", forced);
            Assert.Null(LargeClipPolicy.PartialWarning(new string[0], false, 15 * 1024 * 1024));
        }

        [Fact]
        public void IsTextOnly_TruePastThresholdOnly()
        {
            Assert.False(LargeClipPolicy.IsTextOnly(null));
            Assert.False(LargeClipPolicy.IsTextOnly(new string('x', LargeClipPolicy.TextOnlyChars)));
            Assert.True(LargeClipPolicy.IsTextOnly(new string('x', LargeClipPolicy.TextOnlyChars + 1)));
        }

        [Fact]
        public void IsToastLarge_TruePastThresholdOnly()
        {
            Assert.False(LargeClipPolicy.IsToastLarge(null));
            Assert.False(LargeClipPolicy.IsToastLarge(new string('x', LargeClipPolicy.ToastSampleChars)));
            Assert.True(LargeClipPolicy.IsToastLarge(new string('x', LargeClipPolicy.ToastSampleChars + 1)));
        }

        [Fact]
        public void SampleForToast_ShortTextIsReturnedWhole()
        {
            Assert.Null(LargeClipPolicy.SampleForToast(null));
            Assert.Equal("", LargeClipPolicy.SampleForToast(""));
            const string text = "a\tb\r\nc";
            Assert.Equal(text, LargeClipPolicy.SampleForToast(text));
        }

        [Fact]
        public void SampleForToast_CapsAtFiftyLines()
        {
            var head = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"r{i}"));
            var text = head + new string('x', LargeClipPolicy.ToastSampleChars + 1000);
            var sample = LargeClipPolicy.SampleForToast(text);
            Assert.True(sample.Length < text.Length);
            Assert.Equal(50, LargeClipPolicy.Shape(sample).rows);
            Assert.Contains("r49", sample);
            Assert.DoesNotContain("r50", sample);
        }

        [Fact]
        public void SampleForToast_HardCut_PrefersNearbyNewline()
        {
            var noNewline = new string('a', LargeClipPolicy.ToastSampleChars + 1000);
            Assert.Equal(LargeClipPolicy.ToastSampleChars, LargeClipPolicy.SampleForToast(noNewline).Length);

            var withNewline = new string('a', LargeClipPolicy.ToastSampleChars - 10) + "\n" + new string('b', 1000);
            var sample = LargeClipPolicy.SampleForToast(withNewline);
            Assert.EndsWith("\n", sample);
            Assert.Equal(LargeClipPolicy.ToastSampleChars - 9, sample.Length);
        }

        [Fact]
        public void SampleForToast_HardCut_NeverSplitsSurrogatePair()
        {
            var text = new string('x', LargeClipPolicy.ToastSampleChars - 1) + "\U0001F600" + new string('y', 100);
            var sample = LargeClipPolicy.SampleForToast(text);
            Assert.Equal(LargeClipPolicy.ToastSampleChars - 1, sample.Length);
            Assert.False(char.IsHighSurrogate(sample[sample.Length - 1]));
        }
    }
}
