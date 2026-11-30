using System.Collections.Generic;
using System.Text;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// SaveEditor mints kind "sheet" for a TSV+table body and drops the Biff format
    /// blobs as stale. ClipExport.KindOf keeps treating that row as a spreadsheet
    /// by the kind alone ("the kind carries it") — these two tests pin that the
    /// edited grid still exports as CSV after its native formats are gone.
    /// </summary>
    public class ClipExportSheetTests
    {
        static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        static string Body(byte[] bytes) =>
            Encoding.UTF8.GetString(bytes, Bom.Length, bytes.Length - Bom.Length);

        [Fact]
        public void KindOf_SheetWithoutFormats_IsSpreadsheet()
        {
            var item = new ClipboardItem { Kind = "sheet", Text = "a\tb" };
            Assert.Equal(ClipExportKind.Spreadsheet, ClipExport.KindOf(item, null));
        }

        [Fact]
        public void Prepare_SheetWithoutFormats_OffersCsv()
        {
            var item = new ClipboardItem { Kind = "sheet", Text = "a\tb" };
            var result = ClipExport.Prepare(item, null, "auto");
            Assert.True(result.Ok);
            Assert.Equal(".csv", result.Extension);
        }

        // ---- H4: a Text clip whose body is a grid ----------------------------------------------

        [Fact]
        public void Prepare_SheetsStyleTextClip_ExplicitCsvSucceeds()
        {
            // Google Sheets: HTML formats, a TSV body, no Biff — KindOf stays Text.
            var item = new ClipboardItem
            {
                Kind = "text",
                Text = "Region\tRevenue\r\nNorth\t1200\r\nSouth\t900\r\n"
            };
            var formats = new List<string> { "HTML Format", "text/html" };

            Assert.Equal(ClipExportKind.Text, ClipExport.KindOf(item, formats));
            var result = ClipExport.Prepare(item, formats, "csv");

            Assert.True(result.Ok, result.Error);
            Assert.Equal(ClipExportKind.Text, result.Kind);
            Assert.Equal(".csv", result.Extension);
            Assert.Equal(Bom, new System.ArraySegment<byte>(result.Bytes, 0, Bom.Length).ToArray());
            string body = Body(result.Bytes);
            Assert.Contains("Region", body);
            Assert.Contains("Revenue", body);
            Assert.Contains("North", body);
            Assert.Equal(4, body.Split("\r\n").Length); // three records + the trailing CRLF
        }

        [Fact]
        public void Prepare_TextClipOverTheTextOnlyLimit_ExplicitCsvStillWorks()
        {
            var sb = new StringBuilder(300_020);
            sb.Append("Id\tName\r\n");
            for (int row = 1; sb.Length < 300_005; row++)
                sb.Append(row).Append('\t').Append("Row ").Append(row).Append("\r\n");
            var item = new ClipboardItem { Kind = "text", Text = sb.ToString() };
            Assert.True(item.Text.Length > 300_000);

            // The >200k capture path stores text only: no formats at all.
            var result = ClipExport.Prepare(item, new List<string>(), "csv");

            Assert.True(result.Ok, result.Error);
            Assert.Equal(".csv", result.Extension);
            Assert.True(result.Bytes.Length > item.Text.Length);
        }

        [Fact]
        public void Prepare_AutoForATabularTextClip_StaysText()
        {
            // Existing behaviour is frozen: only an explicit csv request changes the extension.
            var item = new ClipboardItem { Kind = "text", Text = "a\tb\r\nc\td\r\n" };
            var result = ClipExport.Prepare(item, new List<string>(), "auto");

            Assert.True(result.Ok);
            Assert.Equal(".txt", result.Extension);
        }

        [Fact]
        public void Prepare_ProseWithOneTabButNoGrid_IsStillRefused()
        {
            var item = new ClipboardItem { Kind = "text", Text = "Hello\tworld" };
            var result = ClipExport.Prepare(item, new List<string>(), "csv");

            Assert.False(result.Ok);
            Assert.Contains(".txt or .md", result.Error);
        }

        [Fact]
        public void Prepare_OneColumnSheetKind_SavesAsCsv()
        {
            // A captured one-column Excel range is kind "text" until SaveEditor; the kind is the proof.
            var item = new ClipboardItem { Kind = "sheet", Text = "Name\r\nAlice\r\nBob" };
            var result = ClipExport.Prepare(item, new List<string>(), "csv");

            Assert.True(result.Ok, result.Error);
            Assert.Equal(".csv", result.Extension);
            Assert.Equal("Name\r\nAlice\r\nBob\r\n", Body(result.Bytes));
        }
    }
}
