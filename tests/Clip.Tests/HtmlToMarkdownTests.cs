using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Markdown export pinning of the two inline parsers that have no Markdown syntax of their
    /// own: CSS/font colours and HTML entities. Everything goes through the one public entry
    /// point, HtmlToMarkdown.Convert, because these are export-path behaviours a user sees in
    /// the written file — not helper contracts.
    ///
    /// Two rules here are deliberate product decisions, not accidents:
    ///  • an unknown entity is left as raw text (the file keeps what the source said);
    ///  • a colour that cannot be resolved emits no span at all, so the text is never dropped.
    ///
    /// The cases where today's behaviour differs from System.Drawing.ColorTranslator /
    /// System.Net.WebUtility.HtmlDecode are pinned explicitly, with the divergence in the name,
    /// so a later "just use the BCL" refactor turns red instead of quietly changing an export.
    /// </summary>
    public class HtmlToMarkdownTests
    {
        // ---- colour: hex -------------------------------------------------

        [Fact]
        public void Colour_StyleHex3_ExpandsEachNibble()
        {
            Assert.Equal("<span style=\"color:#aabbcc;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:#abc;\">t</span></p>"));
        }

        [Fact]
        public void Colour_StyleHex6_IsLowercased()
        {
            Assert.Equal("<span style=\"color:#3b82c4;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:#3B82C4;\">t</span></p>"));
        }

        [Fact]
        public void Colour_StyleHex8_DropsTrailingAlpha()
        {
            // #rrggbbaa: the alpha pair is the last one, not the first.
            Assert.Equal("<span style=\"color:#3b82c4;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:#3B82C4FF;\">t</span></p>"));
        }

        [Theory]
        [InlineData("#abcd")]     // 4 digits is not 3, 6 or 8
        [InlineData("#ab")]       // 2 digits
        [InlineData("#gggggg")]   // not hex
        [InlineData("#0x1234")]   // a 0x prefix is not CSS
        public void Colour_StyleHexWithWrongDigitCount_EmitsNoSpan(string value)
        {
            Assert.Equal("t\n", HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        // ---- colour: rgb() / rgba() --------------------------------------

        [Fact]
        public void Colour_StyleRgb_DecimalChannels()
        {
            Assert.Equal("<span style=\"color:#3b82c4;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:rgb(59, 130, 196);\">t</span></p>"));
        }

        [Fact]
        public void Colour_StyleRgbPercentChannels()
        {
            // 10% of 255 rounds to 26 (0x1A), 50% to 128 (0x80), 100% to 255 (0xFF).
            Assert.Equal("<span style=\"color:#1a80ff;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:rgb(10%, 50%, 100%);\">t</span></p>"));
        }

        [Theory]
        [InlineData("rgba(59, 130, 196, 0.5)")]
        [InlineData("rgba(59,130,196,50%)")]
        [InlineData("rgba(59,130,196)")]   // a 3-channel rgba() is accepted too
        public void Colour_StyleRgba_AlphaIsIgnored(string value)
        {
            Assert.Equal("<span style=\"color:#3b82c4;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        [Theory]
        [InlineData("rgb(300, -5, 20)", "#ff0014")]        // channels clamp to 0..255
        [InlineData("rgb(150%, -10%, 50%)", "#ff0080")]    // as do percent channels
        [InlineData("rgb(59.6, 130.4, 196)", "#3c82c4")]   // fractional channels round
        [InlineData("rgb(0.5, 1.5, 254.5)", "#0002fe")]    // and .5 rounds to the even channel
        public void Colour_StyleRgbChannels_ClampAndRound(string value, string expected)
        {
            Assert.Equal("<span style=\"color:" + expected + ";\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        [Theory]
        [InlineData("rgb(1,2)")]       // fewer than three channels
        [InlineData("rgb(1,2,3")]      // no closing paren
        public void Colour_StyleRgbMalformed_EmitsNoSpan(string value)
        {
            Assert.Equal("t\n", HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        // ---- colour: the sixteen-name table -------------------------------

        [Theory]
        [InlineData("black", "#000000")]
        [InlineData("white", "#ffffff")]
        [InlineData("red", "#ff0000")]
        [InlineData("green", "#008000")]
        [InlineData("lime", "#00ff00")]
        [InlineData("blue", "#0000ff")]
        [InlineData("yellow", "#ffff00")]
        [InlineData("orange", "#ffa500")]
        [InlineData("purple", "#800080")]
        [InlineData("gray", "#808080")]
        [InlineData("grey", "#808080")]
        [InlineData("teal", "#008080")]
        [InlineData("navy", "#000080")]
        [InlineData("maroon", "#800000")]
        [InlineData("olive", "#808000")]
        [InlineData("aqua", "#00ffff")]
        [InlineData("cyan", "#00ffff")]
        [InlineData("brown", "#a52a2a")]
        public void Colour_StyleNamedColour(string name, string expected)
        {
            Assert.Equal("<span style=\"color:" + expected + ";\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:" + name + ";\">t</span></p>"));
        }

        [Theory]
        [InlineData("rebeccapurple")]   // ColorTranslator resolves this; this table does not
        [InlineData("darkslategray")]   // likewise
        [InlineData("blurple")]
        public void Colour_StyleNameOutsideTheTable_EmitsNoSpan(string value)
        {
            Assert.Equal("t\n", HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        // ---- colour: values that must not produce a span ------------------

        [Theory]
        [InlineData("inherit")]
        [InlineData("transparent")]
        [InlineData("currentcolor")]
        [InlineData("")]
        public void Colour_UnresolvableColour_EmitsNoSpan(string value)
        {
            Assert.Equal("t\n", HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        [Fact]
        public void Colour_TransparentBackground_EmitsNoSpan()
        {
            Assert.Equal("hi\n",
                HtmlToMarkdown.Convert("<p><span style=\"background-color:transparent\">hi</span></p>"));
        }

        [Theory]
        [InlineData("hsl(210, 52%, 50%)")]
        [InlineData("hsla(210, 52%, 50%, 0.5)")]
        public void Colour_HslIsNotParsed_TagRuleAcceptsItButExportDoesNot(string value)
        {
            // ClipTags' ColorRe tag rule accepts hsl() as "a colour", but the exporter has no
            // hue converter: the value resolves to nothing and the text passes through plain.
            Assert.Equal("t\n", HtmlToMarkdown.Convert("<p><span style=\"color:" + value + ";\">t</span></p>"));
        }

        // ---- colour: style strings and the background property ------------

        [Fact]
        public void Colour_InsideLargerStyleString_StillApplies()
        {
            Assert.Equal("**<span style=\"color:#aabbcc;\">hi</span>**\n",
                HtmlToMarkdown.Convert("<p><span style=\"font-weight:bold;color:#abc\">hi</span></p>"));
        }

        [Fact]
        public void Colour_BackgroundColor_EmitsBackgroundSpan()
        {
            Assert.Equal("<span style=\"background-color:#aabbcc;\">hi</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"background-color:#abc\">hi</span></p>"));
        }

        [Fact]
        public void Colour_ColorAndBackground_KeepForegroundFirstInTheSpan()
        {
            Assert.Equal("<span style=\"color:#ff0000;background-color:#aabbcc;\">hi</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:RED;background-color:#abc\">hi</span></p>"));
        }

        [Fact]
        public void Colour_TrailingSemicolonInTheDeclaration_IsOptional()
        {
            Assert.Equal("<span style=\"color:#aabbcc;\">t</span>\n",
                HtmlToMarkdown.Convert("<p><span style=\"color:#abc\">t</span></p>"));
        }

        // ---- colour: the legacy <font color=...> path ---------------------

        [Fact]
        public void Font_LegacyHex3_BecomesAColourSpan()
        {
            Assert.Equal("<span style=\"color:#aabbcc;\">hi</span>\n",
                HtmlToMarkdown.Convert("<p><font color=\"#abc\">hi</font></p>"));
        }

        [Theory]
        [InlineData("#3B82C4FF", "#3b82c4")]
        [InlineData("rgb(59, 130, 196)", "#3b82c4")]
        [InlineData("rgb(10%, 50%, 100%)", "#1a80ff")]
        [InlineData("rgba(59, 130, 196, 0.5)", "#3b82c4")]
        [InlineData("gray", "#808080")]
        [InlineData("grey", "#808080")]
        public void Font_LegacyAttribute_AcceptsTheSameGrammarAsAStyle(string value, string expected)
        {
            Assert.Equal("<span style=\"color:" + expected + ";\">hi</span>\n",
                HtmlToMarkdown.Convert("<p><font color=\"" + value + "\">hi</font></p>"));
        }

        [Theory]
        [InlineData("RED")]      // the legacy attribute is not lower-cased before parsing
        [InlineData("Red")]
        [InlineData("  #abc  ")] // and it is not trimmed
        public void Font_LegacyAttributeIsNotNormalised_SoTheseEmitNoSpan(string value)
        {
            Assert.Equal("hi\n", HtmlToMarkdown.Convert("<p><font color=\"" + value + "\">hi</font></p>"));
        }

        [Theory]
        [InlineData("inherit")]
        [InlineData("transparent")]
        [InlineData("")]
        [InlineData("blurple")]
        [InlineData("hsl(210, 52%, 50%)")]
        public void Font_LegacyUnresolvableColour_EmitsNoSpanAndKeepsText(string value)
        {
            Assert.Equal("hi\n", HtmlToMarkdown.Convert("<p><font color=\"" + value + "\">hi</font></p>"));
        }

        // ---- colour: inside other Markdown structures ---------------------

        [Fact]
        public void Colour_InsideLinkText_SurvivesTheLinkWrap()
        {
            Assert.Equal("[<span style=\"color:#aabbcc;\">t</span>](u)\n",
                HtmlToMarkdown.Convert("<p><a href=\"u\"><span style=\"color:#abc\">t</span></a></p>"));
        }

        [Fact]
        public void Colour_InsideTableCell_SurvivesTheTable()
        {
            Assert.Equal("| <span style=\"color:#aabbcc;\">c</span> |\n| --- |\n",
                HtmlToMarkdown.Convert("<table><tr><td><span style=\"color:#abc\">c</span></td></tr></table>"));
        }

        [Fact]
        public void Colour_TwoSpansInOneParagraph_AreIndependentlyParsed()
        {
            Assert.Equal("<span style=\"color:#aabbcc;\">a</span><span style=\"color:#3b82c4;\">b</span>\n",
                HtmlToMarkdown.Convert(
                    "<p><span style=\"color:#abc\">a</span><span style=\"color:#3B82C4\">b</span></p>"));
        }

        // ---- entities: the decoded set -----------------------------------

        [Theory]
        [InlineData("Tom &amp; Jerry", "Tom & Jerry")]
        [InlineData("&lt;b&gt;", "<b>")]
        [InlineData("say &quot;hi&quot;", "say \"hi\"")]
        [InlineData("a&nbsp;b", "a\u00A0b")]
        [InlineData("&#8377;100", "\u20B9100")]
        [InlineData("&#x20B9;100", "\u20B9100")]
        [InlineData("&#x20b9;100", "\u20B9100")]   // the hex marker and digits are case-insensitive
        [InlineData("&copy; 2024", "\u00A9 2024")]
        [InlineData("a&mdash;b", "a\u2014b")]
        [InlineData("a&ndash;b", "a\u2013b")]
        [InlineData("&#48;", "0")]
        public void Entity_KnownEntity_Decodes(string text, string expected)
        {
            Assert.Equal(expected + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Theory]
        [InlineData("&AMP;", "&")]
        [InlineData("&Amp;", "&")]
        [InlineData("&COPY;", "\u00A9")]
        [InlineData("&NBSP;", "\u00A0")]
        [InlineData("&MDASH;", "\u2014")]
        public void Entity_NameIsMatchedCaseInsensitively(string text, string expected)
        {
            // WebUtility.HtmlDecode would leave &AMP; alone; this parser lower-cases the name.
            Assert.Equal("a" + expected + "b\n", HtmlToMarkdown.Convert("<p>a" + text + "b</p>"));
        }

        // ---- entities: the frozen "leave it raw" rules --------------------

        [Theory]
        [InlineData("&notreal;")]
        [InlineData("&blurple;")]
        [InlineData("&notin;")]                        // valid HTML5, absent from this table
        [InlineData("&eacute;")]                       // likewise
        [InlineData("&alpha;")]                        // likewise
        [InlineData("&CounterClockwiseContourIntegral;")]
        public void Entity_UnknownEntity_StaysRawText(string text)
        {
            // Documented deliberate rule: an entity this exporter does not know is not guessed at.
            Assert.Equal(text + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Theory]
        [InlineData("AT&T")]
        [InlineData("AT&amp")]
        [InlineData("a &amp b")]
        [InlineData("a & b")]
        [InlineData("&nbsp")]
        [InlineData("&ampx")]
        public void Entity_NoTrailingSemicolon_StaysRawText(string text)
        {
            Assert.Equal(text + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Theory]
        [InlineData("&abcdefghijkl;")]     // 12 characters between & and ;
        [InlineData("&abcdefghijklm;")]    // 13
        [InlineData("&#00000008377;")]     // numeric, 12 characters
        public void Entity_NameTooLongToBeAnEntity_StaysRawText(string text)
        {
            Assert.Equal(text + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Fact]
        public void Entity_NameLengthBoundary_ElevenCharactersStillDecodes()
        {
            // The guard is "more than 12 characters from & to ;" — 11 still passes.
            Assert.Equal("\u20B9\n", HtmlToMarkdown.Convert("<p>&#000008377;</p>"));
        }

        // ---- entities: numeric guards ------------------------------------

        [Theory]
        [InlineData("&#0;")]        // code point 0 is refused
        [InlineData("&#xD800;")]    // a lone surrogate is refused
        [InlineData("&#x110000;")]  // beyond the last code point
        [InlineData("&#zz;")]       // not a number at all
        public void Entity_InvalidCodePoint_StaysRawText(string text)
        {
            Assert.Equal(text + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Fact]
        public void Entity_NonBmpCodePoint_BecomesOneSurrogatePair()
        {
            Assert.Equal("\U0001F600\n", HtmlToMarkdown.Convert("<p>&#x1F600;</p>"));
        }

        // ---- entities: adjacency, and text that has nothing to decode ----

        [Theory]
        [InlineData("&&amp;", "&&")]
        [InlineData("&amp;;", "&;")]
        [InlineData("&;", "&;")]
        [InlineData("& ;", "& ;")]
        [InlineData("&amp;amp;", "&amp;")]   // one pass only: the result is not rescanned
        public void Entity_AdjacentAmpersands_DecodeLeftToRightOnce(string text, string expected)
        {
            Assert.Equal(expected + "\n", HtmlToMarkdown.Convert("<p>" + text + "</p>"));
        }

        [Fact]
        public void Entity_TextWithoutAnAmpersand_IsUnchanged()
        {
            Assert.Equal("nothing to decode\n", HtmlToMarkdown.Convert("<p>nothing to decode</p>"));
        }

        [Fact]
        public void Entity_ParagraphOfOnlyNbsp_ExportsItsNonBreakingSpace()
        {
            // A non-breaking space is content, not layout whitespace: an Excel or Word blank
            // cell is one &nbsp;, and that paragraph must not export as an empty document.
            Assert.Equal("\u00A0\n", HtmlToMarkdown.Convert("<p>&nbsp;</p>"));
        }

        [Theory]
        [InlineData("<p>&nbsp;</p>", "\u00A0\n")]
        [InlineData("<p>&nbsp;&nbsp;</p>", "\u00A0\u00A0\n")]
        [InlineData("<p>&nbsp;x&nbsp;</p>", "\u00A0x\u00A0\n")]
        [InlineData("<p>a&nbsp;b</p>", "a\u00A0b\n")]                                  // unchanged
        [InlineData("<p></p><p>x</p>", "x\n")]                                          // empty still vanishes
        [InlineData("<p> </p><p>x</p>", "x\n")]                                         // spaces are only layout
        [InlineData("<p>x</p><p>&nbsp;</p><p>y</p>", "x\n\n\u00A0\n\ny\n")]             // NBSP between paragraphs
        [InlineData("<p>&nbsp;</p><p>&nbsp;</p>", "\u00A0\n\n\u00A0\n")]                // no runaway blank lines
        [InlineData("<p>a</p><p></p><p>b</p>", "a\n\nb\n")]                             // collapsing unchanged
        public void Nbsp_AtTheEdgeOfTheDocumentAndBetweenParagraphs(string html, string expected)
        {
            Assert.Equal(expected, HtmlToMarkdown.Convert(html));
        }

        // ---- entities: inside the other content types --------------------

        [Fact]
        public void Entity_InsideCodeSpan_Decodes()
        {
            Assert.Equal("`a & b`\n", HtmlToMarkdown.Convert("<p><code>a &amp; b</code></p>"));
        }

        [Fact]
        public void Entity_InsideTableCell_Decodes()
        {
            Assert.Equal("| a & b |\n| --- |\n",
                HtmlToMarkdown.Convert("<table><tr><td>a &amp; b</td></tr></table>"));
        }

        [Fact]
        public void Entity_InsidePre_LeavesAVisibleAmpersandNotASecondEntity()
        {
            Assert.Equal("```\nx < y\n```\n", HtmlToMarkdown.Convert("<pre>x &lt; y</pre>"));
        }

        // ---- attributes: entities decode once -----------------------------

        [Fact]
        public void Attribute_HrefWithAmpersand_DecodesEntity()
        {
            Assert.Equal("[x](https://x.test/?a=1&b=2)\n",
                HtmlToMarkdown.Convert("<p><a href=\"https://x.test/?a=1&amp;b=2\">x</a></p>"));
        }

        [Fact]
        public void Attribute_ImageSrcAndAlt_DecodeEntities()
        {
            Assert.Equal("![Tom & Jerry \"hi\" 'ok'](https://x.test/a.png?x=1&y=2)\n",
                HtmlToMarkdown.Convert(
                    "<p><img src=\"https://x.test/a.png?x=1&amp;y=2\" alt=\"Tom &amp; Jerry &quot;hi&quot; &#39;ok&#39;\"></p>"));
        }

        [Fact]
        public void Attribute_EntityDecodesOnlyOnce()
        {
            Assert.Equal("[x](u?a=1&amp;2)\n",
                HtmlToMarkdown.Convert("<p><a href=\"u?a=1&amp;amp;2\">x</a></p>"));
        }
    }
}
