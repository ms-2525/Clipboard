using System.Collections.Generic;
using System.Text;
using Clip.Core;
using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Comprehensive Markdown coverage: Save-as .md (ClipExport.Prepare) and the Open-in-app
    /// .md decision (ClipExport.TryOpenMarkdown, consumed by Host/ClipHost.Export TempClipFile).
    /// Real Excel shapes are built with HtmlFragment.Wrap so offsets are always valid.
    /// Cases named KnownLimit pin today's deliberately-accepted degradations; a future fix
    /// should flip them to the correct expectation instead of silently changing bytes.
    /// </summary>
    public class MdExportTests
    {
        static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);

        static ClipboardItem TextItem(string text, string html = null, string kind = "text") =>
            new ClipboardItem { Kind = kind, Text = text, Html = html };

        static string WrapTable(string inner) => HtmlFragment.Wrap("<table>" + inner + "</table>");

        // ---- A. Save-as .md with HTML (rich path) -------------------------------------

        [Fact]
        public void Prepare_Md_HtmlTable_BecomesPipeTable()
        {
            var item = TextItem("Sl.No.\tParticulars\r\n1\tX\r\n",
                WrapTable("<tr><td>Sl.No.</td><td>Particulars</td></tr><tr><td>1</td><td>X</td></tr>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal(".md", r.Extension);
            Assert.Equal("| Sl.No. | Particulars |\n| --- | --- |\n| 1 | X |\n", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_HtmlBreakInCell_CollapsesToSpace()
        {
            var item = TextItem("a\tb\r\nc\td\r\n",
                WrapTable("<tr><td>Additions 1st Half<br>(upto 03/10)</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("Additions 1st Half (upto 03/10)", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_HtmlPipeInCell_IsEscaped()
        {
            var item = TextItem("a\tb\r\nc\td\r\n",
                WrapTable("<tr><td>a|b</td><td>h</td></tr><tr><td>c</td><td>d</td></tr>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("a\\|b", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_HtmlWinsOverDifferentTsv()
        {
            var item = TextItem("TSV\tGRID\r\n1\t2\r\n",
                WrapTable("<tr><td>HTML</td><td>TABLE</td></tr><tr><td>3</td><td>4</td></tr>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            string saved = Utf8(r.Bytes);
            Assert.Contains("HTML", saved);
            Assert.DoesNotContain("TSV", saved);
        }

        [Fact]
        public void Prepare_Md_WhitespaceHtmlWithTsvGrid_FallsBackToPipeTable()
        {
            var item = TextItem("a\tb\r\nc\td\r\n", HtmlFragment.Wrap("<p>   </p>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal("| a | b |\n| --- | --- |\n| c | d |\n", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_HtmlHeadingsAndLists_Survive()
        {
            var item = TextItem("Title\n- a\n", HtmlFragment.Wrap("<h1>Title</h1><ul><li>a</li></ul>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            string saved = Utf8(r.Bytes);
            Assert.Contains("# Title", saved);
            Assert.Contains("- a", saved);
        }

        // ---- B. Save-as .md TSV fallback (no usable HTML) ------------------------------

        [Fact]
        public void Prepare_Md_TsvGridNoHtml_BecomesPipeTable()
        {
            var item = TextItem("Sl.No.\tParticulars\r\n1\tAjay\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal(".md", r.Extension);
            string saved = Utf8(r.Bytes);
            Assert.Contains("| Sl.No. | Particulars |", saved);
            Assert.Contains("| --- | --- |", saved);
            Assert.DoesNotContain("\t", saved);
        }

        [Fact]
        public void Prepare_Md_QuotedMultilineHeader_CollapsesToOneCell()
        {
            var item = TextItem("Rate\t\"Additions 1st Half\r\n(upto 03/10)\"\r\n0.00%\t44,20,000\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("Additions 1st Half (upto 03/10)", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_QuotedTab_StaysOneCell()
        {
            // One quoted cell holding a tab is a single cell, not two columns.
            var item = TextItem("\"a\tb\"\tc\r\nd\te\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("a b", Utf8(r.Bytes));
            Assert.Contains("| --- | --- |", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_RaggedRows_PaddedToWidest()
        {
            var item = TextItem("a\tb\tc\r\nd\te\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("| d | e |  |", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_EmptyCells_KeptAsCells()
        {
            var item = TextItem("a\t\tb\r\nc\td\te\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("| a |  | b |", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_PlainTextNoTabs_SavesWordsUnchanged()
        {
            var item = TextItem("just words, no tabs");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal("just words, no tabs", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_SingleRowWithTabs_IsNotATable()
        {
            var item = TextItem("one\ttabbed\tsentence");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal("one\ttabbed\tsentence", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_SingleColumnMultiline_IsNotATable()
        {
            var item = TextItem("Remarks\r\nMoney Given\r\nMoney Given\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.DoesNotContain("|", Utf8(r.Bytes));
        }

        // ---- C. Refusals and auto ------------------------------------------------------

        [Fact]
        public void Prepare_Md_EmptyText_FailsWithNoText()
        {
            var r = ClipExport.Prepare(TextItem(""), new List<string>(), "md");
            Assert.False(r.Ok);
            Assert.Contains("no text", r.Error);
        }

        [Fact]
        public void Prepare_Md_SpreadsheetKind_IsRefusedAsCsv()
        {
            var item = TextItem("a\tb\r\nc\td\r\n", kind: "sheet");
            var r = ClipExport.Prepare(item, null, "md");
            Assert.False(r.Ok);
            Assert.Contains(".csv", r.Error);
        }

        [Fact]
        public void Prepare_Md_BiffFormats_IsRefusedAsCsv()
        {
            var item = TextItem("a\tb\r\nc\td\r\n");
            var r = ClipExport.Prepare(item, new List<string> { "Biff12", "UnicodeText" }, "md");
            Assert.False(r.Ok);
            Assert.Contains(".csv", r.Error);
        }

        [Fact]
        public void Prepare_Auto_Text_StaysTxt()
        {
            var r = ClipExport.Prepare(TextItem("a\tb\r\nc\td\r\n"), new List<string>(), "auto");
            Assert.True(r.Ok);
            Assert.Equal(".txt", r.Extension);
            Assert.Contains("\t", Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Auto_Spreadsheet_StaysCsvWithBom()
        {
            var r = ClipExport.Prepare(TextItem("a\tb\r\nc\td\r\n"), new List<string> { "Biff12" }, "auto");
            Assert.True(r.Ok);
            Assert.Equal(".csv", r.Extension);
            Assert.Equal(0xEF, r.Bytes[0]);
            Assert.Equal(0xBB, r.Bytes[1]);
            Assert.Equal(0xBF, r.Bytes[2]);
        }

        [Fact]
        public void Prepare_Md_UnknownFormat_IsRefused()
        {
            var r = ClipExport.Prepare(TextItem("x"), new List<string>(), "pdf");
            Assert.False(r.Ok);
        }

        [Fact]
        public void Prepare_Md_FilesKind_HasNothingToSave()
        {
            var r = ClipExport.Prepare(TextItem("C:\\a.txt", kind: "files"), new List<string> { "FileDrop" }, "md");
            Assert.False(r.Ok);
        }

        // ---- D. TsvToMarkdown direct ---------------------------------------------------

        [Fact]
        public void TsvToMarkdown_NoTabs_ReturnsNull() =>
            Assert.Null(ClipExport.TsvToMarkdown("plain words"));

        [Fact]
        public void TsvToMarkdown_SingleRow_ReturnsNull() =>
            Assert.Null(ClipExport.TsvToMarkdown("a\tb"));

        [Fact]
        public void TsvToMarkdown_Empty_ReturnsNull()
        {
            Assert.Null(ClipExport.TsvToMarkdown(null));
            Assert.Null(ClipExport.TsvToMarkdown(""));
        }

        [Fact]
        public void TsvToMarkdown_EndsWithSingleNewline()
        {
            string md = ClipExport.TsvToMarkdown("a\tb\r\nc\td\r\n");
            Assert.EndsWith("\n", md);
            Assert.False(md.EndsWith("\n\n"));
        }

        [Fact]
        public void TsvToMarkdown_KnownLimit_BackslashPipe_SplitsColumn()
        {
            // '\' passes through while '|' is escaped, so "\\|" becomes a live delimiter.
            string md = ClipExport.TsvToMarkdown("h1\th2\r\na\\|b\tc\r\n");
            Assert.Contains("a\\\\|b", md); // documents the corruption, not the wish
        }

        [Fact]
        public void TsvToMarkdown_KnownLimit_InlineHtml_PassesThrough()
        {
            string md = ClipExport.TsvToMarkdown("h1\th2\r\n<b>\tx\r\n");
            Assert.Contains("<b>", md); // a Markdown preview swallows it; the grid shows it literally
        }

        // ---- E. HtmlToMarkdown Convert on Excel-like fragments -------------------------

        [Fact]
        public void Convert_ExcelFlatTable_BecomesPipeTable()
        {
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td>101</td><td>102</td></tr><tr><td>201</td><td>202</td></tr></table>");
            Assert.Equal("| 101 | 102 |\n| --- | --- |\n| 201 | 202 |\n", md);
        }

        [Fact]
        public void Convert_ExcelNbspBlankCell_SurvivesAsContent()
        {
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td>&nbsp;</td><td>03-Jan-19</td></tr><tr><td>&nbsp;</td><td>x</td></tr></table>");
            Assert.Contains("\u00A0", md);
        }

        [Fact]
        public void Convert_RaggedTable_PadsShortRow()
        {
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td>a</td><td>b</td><td>d</td></tr><tr><td>a</td><td>d</td></tr></table>");
            Assert.Contains("| a | d |  |", md);
        }

        [Fact]
        public void Convert_KnownLimit_ColspanDropped_ShiftLeft()
        {
            // Merged Excel ranges emit colspan; the converter occupies one column for them.
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td colspan=\"2\">merged</td><td>c</td></tr><tr><td>a</td><td>b</td><td>c</td></tr></table>");
            Assert.Contains("| merged | c |", md); // alignment lost, text kept
        }

        [Fact]
        public void Convert_KnownLimit_NestedTable_SplitsOuterCell()
        {
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td>outer<table><tr><td>inner</td></tr></table>after</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>");
            Assert.Contains("inner", md);
            Assert.Contains("outer", md); // shape wrong, words kept
        }

        // ---- F. TryOpenMarkdown: Open-in-app .md decision -------------------------------

        [Fact]
        public void TryOpen_HtmlTable_ReturnsPipeTable()
        {
            string md = ClipExport.TryOpenMarkdown(
                WrapTable("<tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"),
                "a\tb\r\nc\td\r\n", new List<string>(), "text");
            Assert.Equal("| a | b |\n| --- | --- |\n| c | d |\n", md);
        }

        [Fact]
        public void TryOpen_HtmlWinsEvenForSheetKind()
        {
            // Preserves the shipped bypass: a rich spreadsheet opens as .md, not .csv.
            string md = ClipExport.TryOpenMarkdown(
                WrapTable("<tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"),
                "a\tb\r\nc\td\r\n", new List<string> { "Biff12" }, "sheet");
            Assert.NotNull(md);
            Assert.Contains("| a | b |", md);
        }

        [Fact]
        public void TryOpen_TsvGridTextNoHtml_ReturnsPipeTable()
        {
            string md = ClipExport.TryOpenMarkdown(null, "a\tb\r\nc\td\r\n", new List<string>(), "text");
            Assert.Equal("| a | b |\n| --- | --- |\n| c | d |\n", md);
        }

        [Fact]
        public void TryOpen_TsvGridSpreadsheet_ReturnsNull_StaysCsv()
        {
            Assert.Null(ClipExport.TryOpenMarkdown(null, "a\tb\r\nc\td\r\n",
                new List<string> { "Biff12" }, "text"));
            Assert.Null(ClipExport.TryOpenMarkdown(null, "a\tb\r\nc\td\r\n",
                new List<string>(), "sheet"));
        }

        [Fact]
        public void TryOpen_WhitespaceHtmlWithTsvGrid_ReturnsPipeTable()
        {
            string md = ClipExport.TryOpenMarkdown(HtmlFragment.Wrap("<p>   </p>"),
                "a\tb\r\nc\td\r\n", new List<string>(), "text");
            Assert.Equal("| a | b |\n| --- | --- |\n| c | d |\n", md);
        }

        [Fact]
        public void TryOpen_WhitespaceHtmlNoGrid_ReturnsNull_FallsToHtml()
        {
            Assert.Null(ClipExport.TryOpenMarkdown(HtmlFragment.Wrap("<p>   </p>"),
                "plain words", new List<string>(), "text"));
        }

        [Fact]
        public void TryOpen_PlainText_ReturnsNull()
        {
            Assert.Null(ClipExport.TryOpenMarkdown(null, "just words", new List<string>(), "text"));
            Assert.Null(ClipExport.TryOpenMarkdown(null, null, new List<string>(), "text"));
        }
    }
}
