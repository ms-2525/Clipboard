using System;
using System.Globalization;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    // CultureInfo.CurrentCulture is process-wide state: this collection may not run beside any other test.
    [CollectionDefinition("CultureSensitive", DisableParallelization = true)]
    public sealed class CultureSensitiveCollection { }

    [Collection("CultureSensitive")]
    public sealed class TimestampCultureTests
    {
        static readonly object Gate = new object();

        [Theory]
        [InlineData("en-US")]
        [InlineData("th-TH")]
        [InlineData("ar-SA")]
        [InlineData("fa-IR")]
        public void Stamp_NonGregorianUserCulture_StoresGregorianLocalYear(string cultureName)
        {
            lock (Gate)
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                var original = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = culture;
                    int gregorianYear = DateTime.Now.Year;

                    string stamp = ClipboardItem.Stamp();

                    Assert.Equal(4, stamp.Substring(0, 4).Length);
                    Assert.Equal(gregorianYear, int.Parse(stamp.Substring(0, 4), CultureInfo.InvariantCulture));
                    Assert.True(
                        DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed),
                        $"{cultureName} stamp '{stamp}' does not round-trip as invariant Gregorian.");
                    Assert.Equal(gregorianYear, parsed.Year);

                    // The exact failure H1 reported: the user-calendar year leaking into the stored stamp.
                    Assert.DoesNotContain("2569", stamp.Substring(0, 4));
                    Assert.DoesNotContain("1448", stamp.Substring(0, 4));
                    Assert.DoesNotContain("1405", stamp.Substring(0, 4));

                    // Prove this culture really is the hazard: its own "yyyy" disagrees with Gregorian
                    // (except for en-US, which shares the Gregorian calendar).
                    if (culture.DateTimeFormat.Calendar is not GregorianCalendar)
                    {
                        Assert.NotEqual(
                            DateTime.Now.ToString("yyyy", culture),
                            stamp.Substring(0, 4));
                    }
                }
                finally
                {
                    CultureInfo.CurrentCulture = original;
                }
            }
        }

        [Fact]
        public void Stamp_ShapeStaysLocalIsoWithMilliseconds()
        {
            string stamp = ClipboardItem.Stamp();
            Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}$", stamp);
            var parsed = DateTime.ParseExact(
                stamp, ClipboardItem.StampFormat, CultureInfo.InvariantCulture);
            Assert.Equal(DateTimeKind.Unspecified, parsed.Kind);
        }
    }
}
