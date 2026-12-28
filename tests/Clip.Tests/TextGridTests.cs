using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The capture toast's spreadsheet body. These pin the payload structure, because that is what the
    /// reported defect broke: a trailing empty cell vanished (TrimEnd), a row was cut at char 120 and lost
    /// every cell after it, and a cell holding its own line break became a new row. The formatter may pad
    /// cells to align columns; it may never change which cells exist, in which order, or their text.
    /// </summary>
    public class TextGridTests
    {
        /// <summary>The visible structure of a formatted body: cells per line, trimmed of the padding.</summary>
        static string[] Lines(string grid) => grid.Split('\n');

        [Theory]
        [InlineData("")]                                   // nothing to lay out
        [InlineData("101")]                                // a single cell: no cells to separate
        [InlineData("first\r\nsecond")]                    // a single column of prose
        public void NotTabular_LeavesThePlainTextPath(string text)
        {
            Assert.False(TextGrid.IsTabular(text));
            Assert.Null(TextGrid.Format(text, 5));
        }

        [Fact]
        public void SingleRow_KeepsItsTrailingEmptyCells()
        {
            // One selected row still has cells; the plain path's TrimEnd would drop the empty tail.
            // It is not a *grid* (a single row cannot be told from a tabbed sentence), so the shape gate
            // says so, but the parser must still keep every selected cell for anything that reads it.
            var text = "A\tB\t\t";
            Assert.False(TextGrid.IsTabular(text));
            var rows = TextGrid.ParseRows(text);
            Assert.Equal(4, rows[0].Count);   // A, B, and two selected-but-empty cells
        }

        [Fact]
        public void SingleCell_IsNotTabular() => Assert.False(TextGrid.IsTabular("A1"));

        [Fact]
        public void DittoMarkCells_StayLiteral_AndKeepEveryRow()
        {
            // Excel writes a lone " cell unquoted; two of them must not pair up across rows.
            var rows = TextGrid.ParseRows("Rent\t\"\t5000\r\nSalary\t\"\t9000\r\nTotal\t\t14000\r\n");
            Assert.Equal(3, rows.Count);
            Assert.Equal(new[] { "Salary", "\"", "9000" }, rows[1]);
            // A real Excel quoted cell (in-cell LF, doubled quote) is still one cell.
            var quoted = TextGrid.ParseRows("\"a\"\"b\nc\"\tx\r\n");
            Assert.Equal(new[] { "a\"b\nc", "x" }, quoted[0]);
        }

        [Fact]
        public void TwoByTwo_KeepsBothRowsAndCells()
        {
            var grid = TextGrid.Format("101\t102\r\n201\t202\r\n", 5);
            var lines = Lines(grid);
            Assert.Equal(2, lines.Length);
            Assert.Equal("101", lines[0].Split("  ")[0]);
            Assert.Equal("201", lines[1].Split("  ")[0]);
            Assert.EndsWith("102", lines[0]);
            Assert.EndsWith("202", lines[1]);
        }

        [Fact]
        public void HeaderColumn_WiderThanItsData_PadsEveryRowToTheSameStart()
        {
            // The owner's capture 51 shape: a wide header cell over an empty first column. The values must
            // start where the header does, which fixed tab stops could not do.
            var text = " Months \tAmount\r\n\t29,53,600\r\n\t10,36,000\r\n";
            var lines = Lines(TextGrid.Format(text, 5));
            int at = lines[0].IndexOf("Amount");
            int second = lines[1].IndexOf("29,53,600");
            int third = lines[2].IndexOf("10,36,000");
            Assert.True(at > 0, "header column missing");
            Assert.Equal(at, second);
            Assert.Equal(at, third);
        }

        [Fact]
        public void RaggedFirstColumn_NeverStaggersFollowingColumns()
        {
            // Growing first-column widths are what a fixed 48 px tab stop mis-registered.
            var text = "1\tApple\r\n20\tBanana\r\n3000000\tCherry\r\n";
            var lines = Lines(TextGrid.Format(text, 5));
            Assert.Equal(lines[0].IndexOf("Apple"), lines[1].IndexOf("Banana"));
            Assert.Equal(lines[0].IndexOf("Apple"), lines[2].IndexOf("Cherry"));
        }

        [Fact]
        public void TrailingEmptyCells_Survive_SoTheColumnDoesNotVanish()
        {
            // A trailing empty cell is a trailing tab; TrimEnd used to delete it, so a 3-cell row became 2.
            var text = "A\tB\tC\r\n1\t2\t\r\n";
            var rows = TextGrid.ParseRows(text);
            Assert.Equal(3, rows[0].Count);
            Assert.Equal(3, rows[1].Count);           // the row still declares its third, empty cell
            Assert.Equal(string.Empty, rows[1][2]);
            Assert.Equal(2, Lines(TextGrid.Format(text, 5)).Length);
        }

        [Fact]
        public void BlankRow_IsAnEmptyRow_NotADroppedRow()
        {
            var text = "a\tb\r\n\t\r\nc\td\r\n";
            var rows = TextGrid.ParseRows(text);
            Assert.Equal(3, rows.Count);
            Assert.Equal(2, rows[1].Count);          // the blank row still has both cells, empty
            Assert.Equal(string.Empty, rows[1][0]);
            Assert.Equal(string.Empty, rows[1][1]);
        }

        [Fact]
        public void CellWithItsOwnLineBreak_StaysOneCell_AndTheRowGrows()
        {
            // Excel quotes a multi-line cell and the quotes are its escaping, not the cell's text. Splitting
            // the body on '\n' made such a cell a new ROW, shifting B/C out of their columns.
            var text = "A\t\"line one\nline two\"\r\nB\tC\r\n";
            var rows = TextGrid.ParseRows(text);
            Assert.Equal(2, rows.Count);
            Assert.Equal("line one\nline two", rows[0][1]);

            var lines = Lines(TextGrid.Format(text, 10));
            Assert.Equal(3, lines.Length);           // row 1 is two visual lines, row 2 one
            Assert.StartsWith("A", lines[0]);
            Assert.StartsWith("B", lines[2]);
            Assert.Contains("C", lines[2]);
        }

        [Fact]
        public void CommasTabsQuotesAndLineBreaks_ArePreservedVerbatim()
        {
            var text = "\"hello, world\"\t42\r\n\"say \"\"hi\"\"\"\t7\r\n";
            var grid = TextGrid.Format(text, 5);
            Assert.Contains("\"hello, world\"", grid);
            Assert.Contains("\"say \"\"hi\"\"\"", grid);
        }

        [Fact]
        public void NumbersAndDates_KeepTheirCopiedRepresentation()
        {
            // The clipboard already carries Excel's display strings; nothing here reformats them.
            var text = "13-Jun-20\t(5,00,000)\t17.57\r\n03-Jan-19\t1,97,254\t########\r\n";
            var grid = TextGrid.Format(text, 5);
            Assert.Contains("(5,00,000)", grid);
            Assert.Contains("########", grid);
            Assert.Contains("13-Jun-20", grid);
        }

        [Fact]
        public void RowsPastTheBudget_AreDroppedWhole_NeverCutMidRow()
        {
            // Cutting at char 120 used to delete every cell after the cut, not just later rows.
            var wide = "v1\tv2\tv3\tv4\tv5\tv6\tv7\tv8";
            var text = wide + "\r\nr2c1\tr2c2\r\nr3c1\tr3c2\r\n";
            var lines = Lines(TextGrid.Format(text, 2));
            Assert.Equal(2, lines.Length);                 // exactly the budget
            Assert.Contains("v8", lines[0]);               // the first row is whole, not truncated
            Assert.Contains("r2c2", lines[1]);
        }

        [Fact]
        public void EveryRowInThePayloadIsReachable_WhenTheBudgetAllows()
        {
            var text = "1\tx\r\n2\tx\r\n3\tx\r\n4\tx\r\n5\tx\r\n6\tx\r\n";
            Assert.Equal(6, TextGrid.ParseRows(text).Count); // the trailing CRLF adds no 7th row
            Assert.Equal(6, Lines(TextGrid.Format(text, 100)).Length);
        }

        [Fact]
        public void FirstRowIsAlwaysKept_EvenWhenItsCellHoldsManyLines()
        {
            var tall = "A\tone\ntwo\nthree\nfour\nfive\r\nB\tC\r\n";
            var grid = TextGrid.Format(tall, 1);
            Assert.False(string.IsNullOrEmpty(grid));
            Assert.StartsWith("A", grid);                 // never an empty toast
        }

        [Fact]
        public void WideCharacters_CountTwoCells_SoColumnsStayAligned()
        {
            Assert.Equal(2, TextGrid.WidthOf("\u4E2D"));   // 中 is East-Asian Wide
            Assert.Equal(2, TextGrid.WidthOf("ab"));      // two narrow cells
            Assert.Equal(2, TextGrid.WidthOf("\U0001F3AF")); // an emoji is a surrogate pair: one glyph, two cells
            Assert.Equal(1, TextGrid.WidthOf("e\u0301")); // combining acute adds no cell
        }

        [Fact]
        public void CrLfRows_AndLoneNewlineRows_BothParse()
        {
            Assert.Equal(2, TextGrid.ParseRows("a\tb\r\nc\td\r\n").Count);
            Assert.Equal(2, TextGrid.ParseRows("a\tb\nc\td").Count);
            Assert.Equal(2, TextGrid.ParseRows("a\tb\rc\td\r").Count);
        }

        [Fact]
        public void UnevenRowLengths_ArePaddedToTheWidestColumnCount()
        {
            // A rectangular selection should render rectangular; a short row gets its empty cells.
            var rows = TextGrid.ParseRows("a\tb\tc\r\nd\te\r\n");
            Assert.Equal(3, rows[0].Count);
            Assert.Equal(2, rows[1].Count);
            var grid = TextGrid.Format("a\tb\tc\r\nd\te\r\n", 5);
            Assert.Equal(2, Lines(grid).Length);
        }

        [Fact]
        public void Amounts_RightAlign_SoTheUnitsDigitsStack()
        {
            var lines = Lines(TextGrid.Format("Rent\t5,000\r\nSalary\t12,00,000\r\nLoss\t(750)\r\n", 5));
            Assert.Equal(lines[0].Length, lines[1].Length);
            Assert.Equal(lines[1].Length, lines[2].Length);
            Assert.EndsWith(" 5,000", lines[0]);
            Assert.False(TextGrid.IsAmount("13-Jun-20"));
            Assert.False(TextGrid.IsAmount("03/10/2024"));
        }

        [Fact]
        public void LongCell_IsCutWithEllipsis_SoLaterColumnsStayOnScreen()
        {
            var text = "Being amount paid towards annual maintenance contract\t5,000\r\nRent\t900\r\n";
            var lines = Lines(TextGrid.Format(text, 5));
            Assert.Contains("…", lines[0]);
            Assert.True(lines[0].Length <= 30, lines[0]);
            Assert.Equal(lines[0].IndexOf("5,000") + 2, lines[1].IndexOf("900"));
        }

        [Fact]
        public void HiddenRows_DoNotWidenTheShownColumns_AndAreCounted()
        {
            var text = "a\t1\r\nb\t2\r\nvery very long hidden cell\t3\r\n";
            var grid = TextGrid.Format(text, 2, out int shown, out int total);
            Assert.Equal(2, shown);
            Assert.Equal(3, total);
            Assert.Equal("a  1", Lines(grid)[0]);
        }

        // ---- which payloads count as a table (the rule three surfaces now share) -----------------

        [Theory]
        [InlineData("a\tb\r\nc\td\r\n")]          // 2x2
        [InlineData("a\tb\tc\r\nd\te\tf\r\n")]    // 2x3
        [InlineData("a\tb\r\n\t\r\nc\td\r\n")]    // a blank row keeps its cell count
        [InlineData("a\tb\tc\r\nd\te\r\n")]       // ragged is still a grid: the short row is padded
        [InlineData("A\t\"one\ntwo\"\r\nB\tC\r\n")] // a quoted multi-line cell is still ONE row
        [InlineData("\tb\tc\r\n\te\tf\r\n")]       // first column empty: two populated cells follow
        public void GridPayloads_AreTables(string text) => Assert.True(TextGrid.IsTabular(text));

        [Theory]
        [InlineData("a\tb")]                       // one row: a tabbed sentence looks the same
        [InlineData("\tcode line one\r\n\tcode line two\r\n")] // tab indentation, one word per line
        [InlineData("a\t\t\r\nb\t\t\r\n")]         // ONE populated column: nothing to align
        [InlineData("no separators here")]
        public void NonGridPayloads_StayPlainText(string text) => Assert.False(TextGrid.IsTabular(text));

        [Theory]
        [InlineData("a\tb\r\nc\td\r\n", true)]
        [InlineData("A\t\"one\ntwo\"\r\nB\tC\r\n", true)]
        [InlineData("\tb\tc\r\n\te\tf\r\n", true)]
        [InlineData("a\tb", false)]
        [InlineData("\tcode line one\r\n\tcode line two\r\n", false)]
        [InlineData("a\t\t\r\nb\t\t\r\n", false)]
        [InlineData("", false)]
        public void TsvToMarkdown_AcceptsExactlyTheSamePayloadsAsIsTabular(string text, bool tabular)
        {
            Assert.Equal(tabular, TextGrid.IsTabular(text));
            Assert.Equal(tabular, ClipExport.TsvToMarkdown(text) != null);
        }
    }
}
