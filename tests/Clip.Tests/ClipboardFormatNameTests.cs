using System.Collections.Generic;
using System.Text;
using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    public sealed class ClipboardFormatNameTests
    {
        [Theory]
        [InlineData("CSV", "Csv")]
        [InlineData("  Rich text format ", "Rich Text Format")]
        [InlineData("unicodeTEXT", "UnicodeText")]
        [InlineData(" HTML Format", "HTML Format")]
        public void FormatNameIs_TrimsAndIgnoresCase(string actual, string expected) =>
            Assert.True(ClipboardFormats.FormatNameIs(actual, expected));

        [Fact]
        public void FormatNameIs_NullOrDifferentIsFalse()
        {
            Assert.False(ClipboardFormats.FormatNameIs(null, "Csv"));
            Assert.False(ClipboardFormats.FormatNameIs("CSV", "Text"));
        }

        [Theory]
        [InlineData("Biff12")]
        [InlineData(" biff8 ")]
        [InlineData("BIFF5")]
        [InlineData("xml spreadsheet")]
        public void IsNativeSheetFormat_TrimsAndIgnoresCase(string name) =>
            Assert.True(ClipboardFormats.IsNativeSheetFormat(name));

        [Theory]
        [InlineData("Biff")]
        [InlineData("HTML Format")]
        [InlineData(null)]
        public void IsNativeSheetFormat_OtherNamesFalse(string name) =>
            Assert.False(ClipboardFormats.IsNativeSheetFormat(name));

        [Theory]
        [InlineData("  rIcH tExT fOrMaT ", "Rich Text Format")]
        [InlineData("html format", "HTML Format")]
        [InlineData(" hTmL fOrMaT", "HTML Format")]
        public void BlobText_MatchesMixedCaseAndTrimmedFormatNames(string stored, string requested)
        {
            var formats = new List<(string fmt, byte[] bytes)>
            {
                (stored, Encoding.UTF8.GetBytes("hello\0\0")),
            };
            Assert.Equal("hello", ClipboardFormats.BlobText(formats, requested, Encoding.UTF8));
        }

        [Fact]
        public void BlobText_MissingFormatReturnsNull()
        {
            var formats = new List<(string fmt, byte[] bytes)>
            {
                ("HTML Format", new byte[] { 65 }),
            };
            Assert.Null(ClipboardFormats.BlobText(formats, "Rich Text Format", Encoding.ASCII));
        }
    }
}
