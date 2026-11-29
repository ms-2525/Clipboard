using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Characterisation tests for ClipTags.Classify, written BEFORE any regex change (spec slice 1)
    /// so the [GeneratedRegex] conversion has a net. Every case here pins behaviour the spec says is
    /// frozen: the §3.1 shape order, "a missing tag is acceptable, a wrong one is not", the
    /// image-wins rule, and the preview guard. Fixture values are literals on purpose.
    /// </summary>
    public class ClipTagsTests
    {
        static ClipboardItem Text(string text, long textLength = 0, string kind = "text") =>
            new ClipboardItem { Kind = kind, Text = text, TextLength = textLength };

        static string[] Classify(string text) => ClipTags.Classify(Text(text), null);

        // ---- shape rules, in §3.1 order -----------------------------------------------------

        [Fact]
        public void Url_IsTaggedLink()
            => Assert.Equal(new[] { "link" }, Classify("https://example.com/a?b=1"));

        [Fact]
        public void BareHostWithoutScheme_IsNotLink()
        {
            // Missing is allowed; a wrong tag is not. A bare host is prose far more often.
            Assert.Empty(Classify("example.com/a"));
        }

        [Fact]
        public void UrlWithWhitespace_IsNotLink()
            => Assert.Empty(Classify("https://example.com/a b"));

        [Fact]
        public void Email_IsTaggedEmail()
            => Assert.Equal(new[] { "email" }, Classify("someone@example.co.uk"));

        [Fact]
        public void EmailWithDoubleDot_IsNotEmail()
            => Assert.Empty(Classify("some..one@example.com"));

        [Fact]
        public void WindowsPath_IsTaggedPath()
            => Assert.Equal(new[] { "path" }, Classify(@"C:\Users\mayan\notes.txt"));

        [Fact]
        public void PathFollowedByProse_IsNotPath()
        {
            // The documented reason whitespace is disallowed in the path rule.
            Assert.Empty(Classify(@"C:\x.txt. Then read it"));
        }

        [Fact]
        public void HexColour_IsTaggedColor()
            => Assert.Equal(new[] { "color" }, Classify("#3B82C4"));

        [Fact]
        public void RgbFunction_IsTaggedColor()
            => Assert.Equal(new[] { "color" }, Classify("rgb(59, 130, 196)"));

        [Fact]
        public void PlainNumber_IsTaggedNumber()
            => Assert.Equal(new[] { "number" }, Classify("482000.50"));

        [Fact]
        public void InfinityWord_IsNotNumber()
            => Assert.Empty(Classify("Infinity"));

        [Fact]
        public void JsonObject_IsTaggedJson()
            => Assert.Equal(new[] { "json" }, Classify("{\"a\":1}"));

        [Fact]
        public void JsonArray_IsTaggedJson()
            => Assert.Equal(new[] { "json" }, Classify("[1,2,3]"));

        [Fact]
        public void BareNumberIsNumberNotJson()
        {
            // A raw number is valid JSON but "42" is a number, not a document.
            Assert.Equal(new[] { "number" }, Classify("42"));
        }

        [Fact]
        public void HtmlDocument_IsTaggedHtml()
            => Assert.Equal(new[] { "html" }, Classify("<div class=\"x\"><p>hi</p></div>"));

        [Fact]
        public void SqlSelect_IsTaggedSql()
            => Assert.Equal(new[] { "sql" }, Classify("SELECT * FROM users"));

        [Fact]
        public void SqlAsProse_IsNotSql()
            => Assert.Empty(Classify("Delete from the list"));

        [Fact]
        public void DdlWithoutTerminator_IsNotSql()
        {
            // "Drop table reservations, please." is prose, not SQL.
            Assert.Empty(Classify("Drop table reservations, please."));
        }

        [Fact]
        public void XmlDeclaration_IsTaggedXml()
            => Assert.Equal(new[] { "xml" }, Classify("<?xml version=\"1.0\"?><root/>"));

        // ---- language signatures ------------------------------------------------------------

        [Theory]
        [InlineData("using System;\nnamespace Foo { }", "csharp")]
        [InlineData("fn main() { }", "rust")]
        [InlineData("<?php echo 1; ?>", "php")]
        [InlineData("import java.util.List;", "java")]
        [InlineData("#!/bin/bash\necho hi", "shell")]
        [InlineData("func main() { }", "go")]
        public void LanguageSnippet_IsTagged(string text, string expected)
            => Assert.Equal(new[] { expected }, Classify(text));

        [Theory]
        [InlineData("Cheque status: void")]
        [InlineData("This function (callback) runs")]
        public void ProseThatLooksLikeCode_IsNotTagged(string text)
        {
            // §3.1: a keyword or vocabulary word is never proof on its own.
            Assert.Empty(Classify(text));
        }

        [Fact]
        public void ProseFromImportSentence_IsNotTaggedPython()
        {
            // Fixed defect: ClipTags.cs used to name this exact sentence as prose that must not be
            // tagged, while the python rule's `from X import Y` alternative matched it. A single bare
            // module name plus a single bare symbol is indistinguishable from an English sentence,
            // so it is no longer proof. The cost: "from bank import reconcile" is now untagged too,
            // which is the accepted direction of failure (missing is allowed, wrong is not).
            Assert.Empty(Classify("from bank import statement"));
        }

        [Fact]
        public void RealPythonFromImport_IsTagged()
        {
            // The behaviour the python rule exists for; a fix must keep this green.
            Assert.Equal(new[] { "python" }, Classify("from os.path import join"));
        }

        [Theory]
        [InlineData("from os.path import join")]       // dotted module
        [InlineData("from my_module import fn")]       // underscored module
        [InlineData("from a.b import c")]              // dotted module, single symbol
        [InlineData("from bank import a, b")]          // more than one symbol
        [InlineData("from bank import (a, b)")]        // parenthesised import list
        [InlineData("from bank import x as y")]        // `as` alias
        [InlineData("from bank import *")]             // star import
        public void FromImportWithCodeShape_IsTaggedPython(string text)
        {
            // Any one of: a dotted/underscored module, a tuple, a second symbol, an alias or a star
            // is code shape, so the bare-module tightening keeps every real snippet.
            Assert.Equal(new[] { "python" }, Classify(text));
        }

        [Theory]
        [InlineData("from bank import statement")]     // bare module + bare symbol: English sentence
        [InlineData("Cheque status: void")]            // the doc comment's other two prose sentences,
        [InlineData("This function (callback) runs")]  // proven here alongside it.
        public void ProseThatLooksLikeCode_IsNotTaggedByThePythonRule(string text)
        {
            // §3.1: a keyword or a vocabulary word is never proof on its own.
            Assert.Empty(Classify(text));
        }

        [Fact]
        public void StructuralTagWinsOverLanguage()
        {
            // An HTML page with a script is html, not javascript: one tag explains the text.
            Assert.Equal(new[] { "html" }, Classify("<script src=\"x.js\"></script>"));
        }

        // ---- the image rule ------------------------------------------------------------------

        [Fact]
        public void ImageKind_AlwaysTaggedImageOnly()
            => Assert.Equal(new[] { "image" }, ClipTags.Classify(Text("https://example.com", kind: "image"), null));

        [Fact]
        public void ImagePayload_BeatsTextRules()
        {
            // An incidental word in a screenshot must never mint link/path/number/language.
            var item = new ClipboardItem { Kind = "text", Text = "hello@example.com", Image = new byte[] { 1 } };
            Assert.Equal(new[] { "image" }, ClipTags.Classify(item, null));
        }

        // ---- formats -------------------------------------------------------------------------

        [Fact]
        public void FileDropFormat_AddsFilesTag()
            => Assert.Equal(new[] { "files" }, ClipTags.Classify(Text("x"), new[] { "FileDrop" }));

        [Fact]
        public void BiffFormat_AddsSpreadsheetTag()
            => Assert.Equal(new[] { "spreadsheet" }, ClipTags.Classify(Text("x"), new[] { "Biff8" }));

        [Fact]
        public void SheetKind_AddsSpreadsheetWithoutBiff()
        {
            // An edited grid outlives its Biff blobs (dropped on save as stale).
            Assert.Equal(new[] { "spreadsheet" }, ClipTags.Classify(Text("x", kind: "sheet"), null));
        }

        // ---- the preview guard ---------------------------------------------------------------

        [Fact]
        public void TruncatedRow_DoesNotMintWholeTextShapes()
        {
            // A cut tail can turn prose into "a path" — PreviewChars 1200 means 1201 is a preview.
            var item = Text(@"C:\Users\mayan\notes.txt", textLength: 5000);
            Assert.True(item.IsTruncated);
            Assert.Empty(ClipTags.Classify(item, null));
        }

        [Fact]
        public void TruncatedRow_StillAllowsPrefixShapes()
        {
            // html/xml/sql are prefix shapes and survive a preview.
            var item = Text("<div>x</div>", textLength: 5000);
            Assert.True(item.IsTruncated);
            Assert.Equal(new[] { "html" }, ClipTags.Classify(item, null));
        }

        [Fact]
        public void ExactlyPreviewLength_IsNotTruncated()
        {
            var item = Text("x", textLength: ClipboardStore.PreviewChars);
            Assert.False(item.IsTruncated);
        }

        // ---- edges ---------------------------------------------------------------------------

        [Fact]
        public void NullItem_ReturnsEmpty()
            => Assert.Empty(ClipTags.Classify(null, null));

        [Fact]
        public void WhitespaceText_ReturnsEmpty()
            => Assert.Empty(Classify("   \r\n\t "));

        [Fact]
        public void EmptyResultIsSharedArray()
        {
            // The doc comment promises a shared empty array (allocation-light for 1,000 rows).
            Assert.Same(ClipTags.Classify(Text("prose here"), null), ClipTags.Classify(Text("other prose"), null));
        }
    }
}
