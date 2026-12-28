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
        public void TableCell_TsvAndHtmlPaths_ShareEscaping()
        {
            string tsv = ClipExport.TsvToMarkdown("h1\th2\r\na | b\t  x   y  \r\n");
            string html = HtmlToMarkdown.Convert(
                "<table><tr><td>h1</td><td>h2</td></tr><tr><td>a | b</td><td>  x   y  </td></tr></table>");
            const string expected = "| h1 | h2 |\n| --- | --- |\n| a \\| b | x y |\n";
            Assert.Equal(expected, tsv);
            Assert.Equal(expected, html);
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
        public void Extract_RawExcelEnvelopeWithHardcodedOffsets_YieldsFragment()
        {
            // No Wrap() anywhere: the offsets below were computed by hand. If Wrap ever
            // emits different header names and Extract follows it, this literal still guards
            // the real Excel shape.
            string envelope = "Version:1.0\r\nStartHTML:0000000107\r\nEndHTML:0000000236\r\n"
                + "StartFragment:0000000139\r\nEndFragment:0000000204\r\n\r\n"
                + "<html><body><!--StartFragment-->"
                + "<table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"
                + "<!--EndFragment--></body></html>";
            string md = HtmlToMarkdown.Convert(Clip.Interop.HtmlFragment.Extract(envelope));
            Assert.Equal("| a | b |\n| --- | --- |\n| c | d |\n", md);
        }

        [Fact]
        public void Extract_BareFragmentWithoutHeader_ConvertsAnyway()
        {
            // No CF_HTML header at all: the whole body is the fragment (sloppy-producer path).
            var item = TextItem("IGNORED\tTSV\r\n1\t2\r\n",
                "<table><tr><td>bare</td><td>frag</td></tr><tr><td>1</td><td>2</td></tr></table>");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("| bare | frag |", Utf8(r.Bytes));
            Assert.DoesNotContain("IGNORED", Utf8(r.Bytes));
        }

        [Fact]
        public void Convert_KnownLimit_NestedTable_SplitsOuterCell()
        {
            // Bug tripwire: the first inner </td> pops the OUTER cell early, gluing
            // "outer"+"inner", and the stranded tail collapses to one root run. Words kept,
            // shape wrong. A real nesting fix must flip this exact string.
            string md = HtmlToMarkdown.Convert(
                "<table><tr><td>outer<table><tr><td>inner</td></tr></table>after</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>");
            Assert.Equal("| outerinner |\n| --- |\n\nafterbcd\n", md);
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
        public void TryOpen_HtmlTableForSheetKind_ReturnsNull_StaysHtmlOrCsv()
        {
            // Spreadsheets never open as .md: a table goes .html via TryOpenHtmlFragment,
            // everything else goes .csv via Prepare auto. The old .md bypass is gone.
            Assert.Null(ClipExport.TryOpenMarkdown(
                WrapTable("<tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"),
                "a\tb\r\nc\td\r\n", new List<string> { "Biff12" }, "sheet"));
            var item = TextItem("a\tb\r\nc\td\r\n",
                WrapTable("<tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr>"),
                kind: "sheet");
            var opened = ClipExport.ResolveOpen(item, new List<string> { "Biff12" });
            Assert.True(opened.Ok);
            Assert.Equal(".html", opened.Extension);
        }

        [Fact]
        public void TryOpen_SheetProseHtmlWithGrid_ReturnsNull_StaysCsv()
        {
            // A spreadsheet whose HTML lost its table (vertical divs) must not open as a
            // broken .md list: it stays .csv so Excel shows the grid.
            Assert.Null(ClipExport.TryOpenMarkdown(
                HtmlFragment.Wrap("<div>Sl.No.</div><div>Particulars</div>"),
                "Sl.No.\tParticulars\r\n1\tX\r\n", new List<string> { "Biff12" }, "text"));
            var item = TextItem("Sl.No.\tParticulars\r\n1\tX\r\n",
                HtmlFragment.Wrap("<div>Sl.No.</div><div>Particulars</div>"));
            var opened = ClipExport.ResolveOpen(item, new List<string> { "Biff12" });
            Assert.True(opened.Ok);
            Assert.Equal(".csv", opened.Extension);
        }

        [Fact]
        public void Prepare_Md_GridWithProseHtml_PrefersPipeTable()
        {
            // Your spreadsheet case: TSV grid plus non-table HTML (vertical divs) saves as a
            // pipe table, not the vertical paragraph list the old HTML-first rule produced.
            var item = TextItem("Sl.No.\tParticulars\tRate\r\n1\tAjay\t0.00%\r\n",
                HtmlFragment.Wrap("<div>Sl.No.</div><div>Particulars</div><div>Rate</div><div>1</div><div>Ajay</div><div>0.00%</div>"));
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal("| Sl.No. | Particulars | Rate |\n| --- | --- | --- |\n| 1 | Ajay | 0.00% |\n", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_GridWithProseHtml_ReturnsPipeTableNotVerticalList()
        {
            var item = TextItem("Sl.No.\tParticulars\tRate\r\n1\tAjay\t0.00%\r\n",
                HtmlFragment.Wrap("<div>Sl.No.</div><div>Particulars</div><div>Rate</div>"));
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".md", r.Extension);
            Assert.Contains("| Sl.No. | Particulars | Rate |", Utf8(r.Bytes));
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

        // ---- H. ResolveOpen: Open-in-app decision for EVERY kind ------------------------------

        [Fact]
        public void ResolveOpen_HtmlTable_ReturnsStyledHtml()
        {
            var item = TextItem("a\tb\r\nc\td\r\n",
                HtmlFragment.Wrap("<table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>"));
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".html", r.Extension);
            string body = Utf8(r.Bytes);
            Assert.Contains("border-collapse", body);
            Assert.Contains("<table>", body);
            Assert.Contains(ClipExport.ProductStem, body);
        }

        [Fact]
        public void ResolveOpen_ProseHtml_ReturnsMarkdown()
        {
            var item = TextItem("Title\nbody\n", HtmlFragment.Wrap("<h1>Title</h1><p>body</p>"));
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".md", r.Extension);
            Assert.Contains("# Title", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_TsvGridNoHtml_ReturnsMarkdownTable()
        {
            var r = ClipExport.ResolveOpen(TextItem("a\tb\r\nc\td\r\n"), new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".md", r.Extension);
            Assert.Contains("| a | b |", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_SpreadsheetTsvNoHtml_ReturnsCsvForExcel()
        {
            var r = ClipExport.ResolveOpen(TextItem("a\tb\r\nc\td\r\n"), new List<string> { "Biff12" });
            Assert.True(r.Ok);
            Assert.Equal(".csv", r.Extension);
            Assert.Equal(0xEF, r.Bytes[0]);
        }

        [Fact]
        public void ResolveOpen_SheetKindWithHtmlTable_ReturnsHtml()
        {
            var item = TextItem("a\tb\r\nc\td\r\n",
                HtmlFragment.Wrap("<table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>"),
                kind: "sheet");
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".html", r.Extension);
        }

        [Fact]
        public void ResolveOpen_RtfOnly_ReturnsRtf()
        {
            var item = new ClipboardItem { Kind = "text", Text = "bold plain", Rtf = @"{\rtf1\ansi\b bold\b0 plain}" };
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".rtf", r.Extension);
            Assert.StartsWith(@"{\rtf", Utf8(r.Bytes));
            Assert.Contains("plain", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_WhitespaceHtmlWithRtf_PrefersRtfOverBlankPage()
        {
            var item = new ClipboardItem
            {
                Kind = "text",
                Text = "plain words",
                Html = HtmlFragment.Wrap("<p>   </p>"),
                Rtf = @"{\rtf1\ansi\b bold\b0 plain}"
            };
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".rtf", r.Extension);
        }

        [Fact]
        public void ResolveOpen_WhitespaceHtmlNoRtfNoGrid_KeepsFragmentAsHtml()
        {
            var item = TextItem("plain words", HtmlFragment.Wrap("<p>   </p>"));
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".html", r.Extension);
            Assert.Contains("<p>   </p>", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_PlainText_ReturnsTxt()
        {
            var r = ClipExport.ResolveOpen(TextItem("just words"), new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".txt", r.Extension);
            Assert.Equal("just words", Utf8(r.Bytes));
        }

        [Fact]
        public void ResolveOpen_FilesKind_IsRefused()
        {
            var item = TextItem(@"C:\a.txt", kind: "files");
            var r = ClipExport.ResolveOpen(item, new List<string> { "FileDrop" });
            Assert.False(r.Ok);
            Assert.Contains("file", r.Error);
        }

        [Fact]
        public void ResolveOpen_EmptyText_IsRefused()
        {
            var r = ClipExport.ResolveOpen(TextItem(""), new List<string>());
            Assert.False(r.Ok);
            Assert.Contains("no text", r.Error);
        }

        [Fact]
        public void ResolveOpen_ImageKind_ReturnsStoredPngUntouched()
        {
            byte[] png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
            var item = new ClipboardItem { Kind = "image", Image = png };
            var r = ClipExport.ResolveOpen(item, new List<string>());
            Assert.True(r.Ok);
            Assert.Equal(".png", r.Extension);
            Assert.Same(png, r.Bytes);
        }

        // ---- I. Save-as for image/files kinds ----------------------------------------------

        [Fact]
        public void Prepare_ImagePng_ReturnsStoredBytesUntouched()
        {
            byte[] png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
            var r = ClipExport.Prepare(new ClipboardItem { Kind = "image", Image = png }, new List<string>(), "png");
            Assert.True(r.Ok);
            Assert.Equal(".png", r.Extension);
            Assert.Same(png, r.Bytes);
        }

        [Fact]
        public void Prepare_ImageAsTxt_IsRefused()
        {
            byte[] png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
            var r = ClipExport.Prepare(new ClipboardItem { Kind = "image", Image = png }, new List<string>(), "txt");
            Assert.False(r.Ok);
            Assert.Contains(".png", r.Error);
        }

        [Fact]
        public void Prepare_ImageGone_IsRefused()
        {
            var r = ClipExport.Prepare(new ClipboardItem { Kind = "image" }, new List<string>(), "auto");
            Assert.False(r.Ok);
            Assert.Contains("no longer stored", r.Error);
        }

        [Fact]
        public void Prepare_FilesAuto_IsRefused()
        {
            var r = ClipExport.Prepare(TextItem(@"C:\a.txt", kind: "files"), new List<string> { "FileDrop" }, "auto");
            Assert.False(r.Ok);
        }

        [Fact]
        public void Prepare_TextAsCsvOrPng_IsRefused()
        {
            Assert.False(ClipExport.Prepare(TextItem("x"), new List<string>(), "csv").Ok);
            Assert.False(ClipExport.Prepare(TextItem("x"), new List<string>(), "png").Ok);
        }

        [Fact]
        public void Prepare_Md_PipeDelimitedNoTabs_KnownLimit_StaysRaw()
        {
            // Tally's native copy is pipe-delimited with no tabs: today it falls through as
            // raw paragraphs (no table). A future PSV slice should flip this to a pipe table.
            var item = TextItem("$pk|$rowkey|$date\r\nPayment-6|bb1e517a-00000001|4-1-2025\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Contains("$pk|$rowkey|$date", Utf8(r.Bytes));
        }

        // ---- G. Tally regression: $-prefixed sheets and bold Excel headers -------------------

        [Fact]
        public void Prepare_Md_TallyDollarHeaders_BecomesPipeTable()
        {
            var item = TextItem(
                "$pk\t$rowkey\t$date\r\n" +
                "Payment-6\tbb1e517a-00000001|6|\t4-1-2025\r\n" +
                "Sale Gst Non-188\tbb1e517a-000000bc|188|\t4-1-2025\r\n");
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal(
                "| $pk | $rowkey | $date |\n| --- | --- | --- |\n" +
                "| Payment-6 | bb1e517a-00000001\\|6\\| | 4-1-2025 |\n" +
                "| Sale Gst Non-188 | bb1e517a-000000bc\\|188\\| | 4-1-2025 |\n",
                Utf8(r.Bytes));
        }

        [Fact]
        public void Prepare_Md_BoldExcelHeaders_BalancedPerCell()
        {
            string html = HtmlFragment.Wrap("<table>"
                + "<tr><td><b>$pk</b></td><td><b>$rowkey</b></td><td><b>$date</b></td></tr>"
                + "<tr><td>Payment-6</td><td>bb1e517a-00000001|6|</td><td>4-1-2025</td></tr>"
                + "</table>");
            var item = TextItem("$pk\t$rowkey\t$date\r\nPayment-6\tx\t4-1-2025\r\n", html);
            var r = ClipExport.Prepare(item, new List<string>(), "md");
            Assert.True(r.Ok);
            Assert.Equal(
                "| **$pk** | **$rowkey** | **$date** |\n| --- | --- | --- |\n" +
                "| Payment-6 | bb1e517a-00000001\\|6\\| | 4-1-2025 |\n",
                Utf8(r.Bytes));
        }

        [Fact]
        public void TryOpenHtml_TableFragment_ReturnsFragment()
        {
            string html = HtmlFragment.Wrap("<table><tr><td>a</td></tr></table>");
            string fragment = ClipExport.TryOpenHtmlFragment(html);
            Assert.NotNull(fragment);
            Assert.Contains("<table>", fragment);
        }

        [Fact]
        public void TryOpenHtml_UppercaseTableTag_ReturnsFragment()
        {
            string html = HtmlFragment.Wrap("<TABLE><TR><TD>a</TD></TR></TABLE>");
            Assert.NotNull(ClipExport.TryOpenHtmlFragment(html));
        }

        [Fact]
        public void TryOpenHtml_NoTable_ReturnsNull()
        {
            Assert.Null(ClipExport.TryOpenHtmlFragment(HtmlFragment.Wrap("<p><b>$pk</b> <b>$rowkey</b></p>")));
            Assert.Null(ClipExport.TryOpenHtmlFragment(HtmlFragment.Wrap("<p>   </p>")));
            Assert.Null(ClipExport.TryOpenHtmlFragment(null));
            Assert.Null(ClipExport.TryOpenHtmlFragment(""));
            // A bare table without the CF_HTML envelope still counts: Extract tolerates the
            // missing header (sloppy-producer path), and a table is a table.
            Assert.NotNull(ClipExport.TryOpenHtmlFragment("<table><tr><td>a</td></tr></table>"));
        }
    }
}
