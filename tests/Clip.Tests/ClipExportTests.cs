using System;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// ClipExport.SuggestedName is the name the Save dialog offers, so everything here is the
    /// name the user actually sees. These tests pin the rules in the cleaning routine that have
    /// no BCL equivalent: one space per rejected character ("a/b" is "a b", not "ab"), control
    /// characters to a space, trailing dots and spaces trimmed, a code-point-safe 80-character
    /// cap, and the reserved-device prefix that applies with any extension.
    /// </summary>
    public class ClipExportTests
    {
        static readonly DateTime When = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        // ---- rejected characters -------------------------------------------------------------

        [Theory]
        [InlineData('<')]
        [InlineData('>')]
        [InlineData(':')]
        [InlineData('"')]
        [InlineData('/')]
        [InlineData('\\')]
        [InlineData('|')]
        [InlineData('?')]
        [InlineData('*')]
        public void RejectedCharacter_BecomesOneSpace(char rejected)
        {
            Assert.Equal("a b.txt", ClipExport.SuggestedName("a" + rejected + "b", ".txt", When));
        }

        [Fact]
        public void EveryRejectedCharacterInOneName_BecomesSpacesBetweenTheWords()
        {
            Assert.Equal("a b c d e f g h i j.txt",
                ClipExport.SuggestedName("a<b>c:d\"e/f\\g|h?i*j", ".txt", When));
        }

        [Fact]
        public void SlashBetweenLetters_BecomesASpace_NotNothing()
        {
            Assert.Equal("a b.txt", ClipExport.SuggestedName("a/b", ".txt", When));
        }

        [Fact]
        public void LeadingSlashOfACopiedPath_IsDroppedAndTheRestKeepsItsGap()
        {
            Assert.Equal("etc passwd.txt", ClipExport.SuggestedName("/etc/passwd", ".txt", When));
        }

        [Fact]
        public void ConsecutiveRejectedCharacters_CollapseToOneSpace()
        {
            Assert.Equal("a b.txt", ClipExport.SuggestedName("a//\\b", ".txt", When));
        }

        [Theory]
        [InlineData("a\tb")]
        [InlineData("a\0b")]
        [InlineData("a\u0001b")]
        [InlineData("a\u001Fb")]
        public void ControlCharacter_BecomesOneSpace(string text)
        {
            Assert.Equal("a b.txt", ClipExport.SuggestedName(text, ".txt", When));
        }

        [Fact]
        public void DeleteCharacter_BecomesOneSpace()
        {
            // DEL is not in the platform's rejected-character set, so the control check is what
            // still replaces it: the name must not carry a raw DEL into the Save dialog.
            Assert.Equal("a b.txt", ClipExport.SuggestedName("a\u007Fb", ".txt", When));
        }

        // ---- trimming ------------------------------------------------------------------------

        [Theory]
        [InlineData("Report...", "Report.txt")]
        [InlineData("Report   ", "Report.txt")]
        [InlineData("Report . . ", "Report.txt")]
        [InlineData("  Report", "Report.txt")]
        [InlineData("Report \t", "Report.txt")]
        public void TrailingDotsAndSpaces_AreTrimmed(string text, string expected)
        {
            Assert.Equal(expected, ClipExport.SuggestedName(text, ".txt", When));
        }

        [Fact]
        public void LeadingDotAndSpace_AreTrimmedToo()
        {
            // The routine trims from both ends, so a first line starting with "." loses it.
            Assert.Equal("gitignore.txt", ClipExport.SuggestedName(".gitignore", ".txt", When));
        }

        [Fact]
        public void DotsInsideTheName_AreKept()
        {
            Assert.Equal("version 1.0 notes.txt", ClipExport.SuggestedName("version 1.0 notes", ".txt", When));
        }

        // ---- nothing left ----------------------------------------------------------------

        [Theory]
        [InlineData("...")]
        [InlineData("   ")]
        [InlineData(" . . ")]
        [InlineData("///")]
        [InlineData("\t\t")]
        public void NameOfOnlyDotsSpacesOrRejectedCharacters_FallsBackToProductAndTimestamp(string text)
        {
            string name = ClipExport.SuggestedName(text, ".txt", When);
            Assert.Equal(ClipExport.ProductStem + " 2026-01-02 03-04.txt", name);
        }

        // ---- reserved device names ------------------------------------------------------------

        [Theory]
        [InlineData("CON", ".txt", "_CON.txt")]
        [InlineData("PRN", ".txt", "_PRN.txt")]
        [InlineData("AUX", ".txt", "_AUX.txt")]
        [InlineData("NUL", ".txt", "_NUL.txt")]
        [InlineData("COM1", ".txt", "_COM1.txt")]
        [InlineData("LPT1", ".txt", "_LPT1.txt")]
        [InlineData("con", ".txt", "_con.txt")]
        [InlineData("Con", ".md", "_Con.md")]
        [InlineData("CON.txt", ".md", "_CON.txt.md")]
        [InlineData("CON.tar.gz", ".txt", "_CON.tar.gz.txt")]
        public void ReservedDeviceName_GetsAPrefix_WithAnyExtension(string text, string extension, string expected)
        {
            Assert.Equal(expected, ClipExport.SuggestedName(text, extension, When));
        }

        [Theory]
        [InlineData("CONSOLE")]
        [InlineData("MYCON")]
        [InlineData("COM0")]
        [InlineData("COM10")]
        [InlineData("COM")]
        [InlineData("LPT")]
        [InlineData("NULs")]
        [InlineData("null")]
        public void NameThatOnlyLooksLikeADevice_IsNotPrefixed(string text)
        {
            Assert.Equal(text + ".txt", ClipExport.SuggestedName(text, ".txt", When));
        }

        // ---- the cap -------------------------------------------------------------------------

        [Fact]
        public void NameLongerThanTheCap_IsCutToEightyCharacters()
        {
            Assert.Equal(new string('a', 80) + ".txt",
                ClipExport.SuggestedName(new string('a', 100), ".txt", When));
        }

        [Fact]
        public void AnEmojiStraddlingTheCut_IsDroppedWhole()
        {
            // 79 letters, then a two-char surrogate pair at indices 79-80, so a naive cut at 80
            // would keep a lone high surrogate.
            string text = new string('a', 79) + "\U0001F600" + "tail";

            Assert.Equal(new string('a', 79) + ".txt", ClipExport.SuggestedName(text, ".txt", When));
        }

        [Fact]
        public void AnEmojiThatFitsInsideTheCut_IsKeptWhole()
        {
            // The emoji sits at indices 60-61, well clear of the cut at 80: it survives unhalved.
            string text = new string('a', 60) + "\U0001F600" + new string('b', 30);

            Assert.Equal(new string('a', 60) + "\U0001F600" + new string('b', 18) + ".txt",
                ClipExport.SuggestedName(text, ".txt", When));
        }

        // ---- everything else is untouched ----------------------------------------------------

        [Theory]
        [InlineData("Quarterly report")]
        [InlineData("café")]
        [InlineData("中文")]
        [InlineData("naïve 42")]
        [InlineData("Report \U0001F600 done")]
        [InlineData("Meeting notes - 2026")]
        public void OrdinaryName_IsReturnedUnchanged(string text)
        {
            Assert.Equal(text + ".txt", ClipExport.SuggestedName(text, ".txt", When));
        }

        [Fact]
        public void ExtensionWithoutLeadingDot_IsGivenOne()
        {
            Assert.Equal("Report.md", ClipExport.SuggestedName("Report", "md", When));
        }

        // A TSV-only grid (no HTML beside it) saves as a pipe table in .md, not raw tabs:
        // the row and the editor already render it as a table.

        [Fact]
        public void Prepare_MdWithTsvAndNoHtml_ExportsPipeTable()
        {
            var item = new ClipboardItem
            {
                Kind = "text",
                Text = "Sl.No.\tParticulars\r\n1\tAjay N. Agarwal\r\n"
            };
            var result = ClipExport.Prepare(item, new System.Collections.Generic.List<string>(), "md");
            Assert.True(result.Ok);
            Assert.Equal(".md", result.Extension);
            string saved = System.Text.Encoding.UTF8.GetString(result.Bytes);
            Assert.Contains("| Sl.No. | Particulars |", saved);
            Assert.Contains("| --- | --- |", saved);
            Assert.DoesNotContain("\t", saved);
        }

        [Fact]
        public void Prepare_MdWithQuotedMultilineHeader_CollapsesToOneCell()
        {
            var item = new ClipboardItem
            {
                Kind = "text",
                Text = "Rate\t\"Additions 1st Half\r\n(upto 03/10)\"\r\n0.00%\t44,20,000\r\n"
            };
            var result = ClipExport.Prepare(item, new System.Collections.Generic.List<string>(), "md");
            Assert.True(result.Ok);
            string saved = System.Text.Encoding.UTF8.GetString(result.Bytes);
            Assert.Contains("Additions 1st Half (upto 03/10)", saved);
        }

        [Fact]
        public void Prepare_MdWithPlainTextAndNoHtml_SavesWordsUnchanged()
        {
            var item = new ClipboardItem { Kind = "text", Text = "just words, no tabs" };
            var result = ClipExport.Prepare(item, new System.Collections.Generic.List<string>(), "md");
            Assert.True(result.Ok);
            Assert.Equal("just words, no tabs", System.Text.Encoding.UTF8.GetString(result.Bytes));
        }

        [Fact]
        public void WrapHtml_AddsScriptBlockingCspBeforeFragment()
        {
            string html = ClipExport.WrapHtml("<script>alert(1)</script><p>x</p>");
            const string csp = "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data: https:\">";
            int cspAt = html.IndexOf(csp, StringComparison.Ordinal);
            Assert.True(cspAt >= 0);
            Assert.True(cspAt > html.IndexOf("<meta charset=\"utf-8\">", StringComparison.Ordinal));
            Assert.True(cspAt < html.IndexOf("<script>", StringComparison.Ordinal));
            Assert.DoesNotContain("script-src", html);
            Assert.Contains("border:1px solid #999", html);
        }
    }
}
