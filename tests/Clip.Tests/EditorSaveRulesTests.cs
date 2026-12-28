using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Pins the pure guard rules the F2 editor's SaveEditor (Host/ClipHost.Settings.cs) calls.
    /// SaveEditor itself is a private bridge method that needs WebView2 + SQLite + the host, so
    /// the host-independent rules live in Core/EditorSaveRules.cs and are tested directly here.
    /// </summary>
    public class EditorSaveRulesTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\r\n \t ")]
        public void EmptyHtml_Refused(string html)
        {
            Assert.True(EditorSaveRules.HtmlEmpty(html));
        }

        [Theory]
        [InlineData("<p>x</p>")]
        [InlineData(" <b>a</b> ")]
        public void NonEmptyHtml_Accepted(string html)
        {
            Assert.False(EditorSaveRules.HtmlEmpty(html));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  \r\n ")]
        public void EmptyText_Refused(string text)
        {
            Assert.True(EditorSaveRules.TextEmpty(text));
        }

        [Fact]
        public void SizeBoundary_UnderAndAt_AcceptedOver_Refused()
        {
            Assert.False(EditorSaveRules.TooBig(new string('a', EditorSaveRules.MaxEditorHtml - 1)));
            Assert.False(EditorSaveRules.TooBig(new string('a', EditorSaveRules.MaxEditorHtml)));
            Assert.True(EditorSaveRules.TooBig(new string('a', EditorSaveRules.MaxEditorHtml + 1)));
        }

        [Fact]
        public void SizeBoundary_CountsUtf16Units()
        {
            // string.Length counts UTF-16 code units: one emoji is Length 2, so a
            // 2M-char body of a + emoji crosses the ceiling with one fewer code point.
            string emoji = char.ConvertFromUtf32(0x1F600);
            Assert.Equal(2, emoji.Length);
            Assert.True(EditorSaveRules.TooBig(new string('a', EditorSaveRules.MaxEditorHtml - 1) + emoji));
            Assert.Equal(2_000_000, EditorSaveRules.MaxEditorHtml);
        }

        [Theory]
        [InlineData("<script>alert(1)</script>")]
        [InlineData("<SCRIPT SRC=x>")]
        [InlineData("<Script type=\"text/javascript\">")]
        [InlineData("<p>a</p><script")]
        public void ScriptCarrier_Refused(string html)
        {
            Assert.True(EditorSaveRules.HasScript(html));
        }

        [Theory]
        [InlineData("<p>no script here</p>")]
        [InlineData("<p>a description of scrips</p>")] // "script" without the bracket
        [InlineData("<scrip")] // truncated tag name is not a script
        [InlineData("script>")] // missing the opening bracket
        public void ScriptFree_Accepted(string html)
        {
            Assert.False(EditorSaveRules.HasScript(html));
        }

        [Theory]
        [InlineData("a\tb", "<table><tr><td>a</td></tr></table>", false, true)] // TSV + table = sheet
        [InlineData("a\tb", "<table><tr><td>a</td></tr></table>", true, true)]
        [InlineData("a\tb", "<TABLE><tr><td>a</td></tr></TABLE>", false, true)] // uppercase tag counts
        [InlineData("a\tb", "<p>no table</p>", false, false)] // tabs alone never mint a spreadsheet
        [InlineData("plain", "<table><tr><td>a</td></tr></table>", false, false)] // a lone table neither
        [InlineData("plain", "<table><tr><td>a</td></tr></table>", true, true)] // wasSheet: table + no tab still a grid
        [InlineData("plain", "<p>hi</p>", false, false)]
        [InlineData("plain", "<p>hi</p>", true, false)] // wasSheet without a table is not a grid
        public void GridDetectionMatrix(string text, string html, bool wasSheet, bool expected)
        {
            Assert.Equal(expected, EditorSaveRules.IsGrid(text, html, wasSheet));
        }

        [Theory]
        [InlineData("abc\r\n", "abc")]
        [InlineData("abc\n\n\n", "abc")]
        [InlineData("abc\r\n\r\n", "abc")]
        [InlineData("abc", "abc")]
        [InlineData("abc \t", "abc \t")] // only CR/LF are trimmed, spaces and tabs stay
        [InlineData("a\nb\n", "a\nb")] // interior newlines stay
        [InlineData(null, "")]
        public void TrimEnd_StripsTrailingNewlinesOnly(string text, string expected)
        {
            Assert.Equal(expected, EditorSaveRules.TrimText(text));
        }
    }
}
