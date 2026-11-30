using System;
using System.Globalization;
using System.Text;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    // CurrentCulture is per-thread but flow-sensitive state: keep this class off every parallel test.
    [CollectionDefinition("CsvCulture", DisableParallelization = true)]
    public sealed class CsvCultureCollection { }

    /// <summary>
    /// The CSV delimiter follows the user's regional list separator. de-DE/fr-FR Excel expects ';',
    /// so a hardcoded ',' put the whole row in column A and quoted a decimal comma ("1,5") as text.
    /// These tests pin the delimiter, the RFC 4180 quoting for the active delimiter, and the frozen
    /// bytes around it: UTF-8 BOM first, CRLF records, never a "sep=" line.
    /// </summary>
    [Collection("CsvCulture")]
    public sealed class CsvLocaleTests
    {
        static readonly object Gate = new object();
        static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        /// <summary>Runs one export under <paramref name="cultureName"/> and returns the body after the BOM.</summary>
        static string Csv(string tsv, string cultureName)
        {
            lock (Gate)
            {
                var original = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
                    var result = ClipExport.Prepare(new ClipboardItem { Kind = "sheet", Text = tsv }, null, "csv");

                    Assert.True(result.Ok, result.Error);
                    Assert.Equal(".csv", result.Extension);
                    Assert.True(result.Bytes.Length > Bom.Length, "The CSV carries no body.");
                    Assert.Equal(Bom, new ArraySegment<byte>(result.Bytes, 0, Bom.Length).ToArray());

                    string body = Encoding.UTF8.GetString(result.Bytes, Bom.Length, result.Bytes.Length - Bom.Length);
                    AssertCrLfOnly(body);
                    return body;
                }
                finally
                {
                    CultureInfo.CurrentCulture = original;
                }
            }
        }

        static void AssertCrLfOnly(string body)
        {
            for (int i = 0; i < body.Length; i++)
            {
                if (body[i] == '\n') Assert.True(i > 0 && body[i - 1] == '\r', "A LF was not part of CRLF.");
                else if (body[i] == '\r') Assert.True(i + 1 < body.Length && body[i + 1] == '\n', "A CR was not part of CRLF.");
            }
        }

        [Fact]
        public void GermanCulture_UsesSemicolon_AndKeepsDecimalCommaNumeric()
        {
            string body = Csv("Preis\tMenge\r\n1,5\t00042\r\n", "de-DE");

            // The verified broken body quoted this row as "Preis,Menge" / "\"1,5\",00042".
            Assert.Equal("Preis;Menge\r\n1,5;00042\r\n", body);
            Assert.DoesNotContain("\"1,5\"", body);
        }

        [Fact]
        public void GermanCulture_QuotesTheActiveDelimiterInsideACell()
        {
            string body = Csv("Preis\tNotiz\r\n1,5\ta;b\r\n", "de-DE");

            Assert.Equal("Preis;Notiz\r\n1,5;\"a;b\"\r\n", body);
        }

        [Fact]
        public void UsCulture_StillUsesComma_AndRfcQuoting()
        {
            string body = Csv("a,b\tc\"d\r\n e \tf\r\n", "en-US");

            Assert.Equal("\"a,b\",\"c\"\"d\"\r\n\" e \",f\r\n", body);
        }

        [Fact]
        public void LocaleDoesNotChangeTheBomOrTheRecordEndings()
        {
            string tsv = "a\tb\r\nc\td\r\n";

            Assert.Equal("a;b\r\nc;d\r\n", Csv(tsv, "de-DE"));
            Assert.Equal("a,b\r\nc,d\r\n", Csv(tsv, "en-US"));
        }
    }
}
