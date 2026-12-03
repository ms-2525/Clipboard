using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// ClipLinks.Extract: the addresses behind the words of a rich clip, as the row chip, the
    /// "Copy link address" menu and getItem show them. Expected values are literals on purpose.
    /// </summary>
    public class ClipLinksTests
    {
        [Fact]
        public void OneLink_GivesItsWordsAndAddress()
        {
            var links = ClipLinks.Extract("<p><a href=\"https://docs.google.com/d/1\">Quarterly report</a></p>");
            var link = Assert.Single(links);
            Assert.Equal("Quarterly report", link.Text);
            Assert.Equal("https://docs.google.com/d/1", link.Href);
        }

        [Fact]
        public void Paragraph_KeepsDocumentOrder_AndListsARepeatedAddressOnce()
        {
            const string html =
                "<p>File on the <a href='https://www.gst.gov.in/'>GST portal</a>, papers in the " +
                "<a href=\"https://drive.google.com/x\">client folder</a>, again the " +
                "<a href=\"https://www.gst.gov.in/\">portal</a>, mail <a href=mailto:a@b.in>a@b.in</a>.</p>";
            var links = ClipLinks.Extract(html);
            Assert.Equal(3, links.Count);
            Assert.Equal(("GST portal", "https://www.gst.gov.in/"), (links[0].Text, links[0].Href));
            Assert.Equal(("client folder", "https://drive.google.com/x"), (links[1].Text, links[1].Href));
            Assert.Equal(("a@b.in", "mailto:a@b.in"), (links[2].Text, links[2].Href));
        }

        [Fact]
        public void InnerMarkupAndEntities_BecomePlainWords()
        {
            var link = Assert.Single(ClipLinks.Extract(
                "<a class=x href=\"https://a.in/?p=1&amp;q=2\"><b>Invoice</b>\r\n  &amp; <i>bill</i></a>"));
            Assert.Equal("Invoice & bill", link.Text);
            Assert.Equal("https://a.in/?p=1&q=2", link.Href);
        }

        [Fact]
        public void LookAlikeAttribute_IsNotTheAddress()
        {
            // A tracking attribute that ends in "href" must not stand in for the real one.
            var link = Assert.Single(ClipLinks.Extract("<a data-href=\"https://track.example/x\" href=\"https://a.in/real\">Real</a>"));
            Assert.Equal("https://a.in/real", link.Href);
        }

        [Fact]
        public void EmptyWords_FallBackToTheAddress()
            => Assert.Equal("https://a.in/", Assert.Single(ClipLinks.Extract("<a href=\"https://a.in/\"><img src=x></a>")).Text);

        [Theory]
        [InlineData("<a href=\"#_Toc1\">Contents</a>")]
        [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
        [InlineData("<a href=\"file:///C:/x.txt\">x</a>")]
        [InlineData("<a href=\"/relative/page\">x</a>")]
        [InlineData("<a name=\"anchor\">x</a>")]
        [InlineData("<p>no links at all</p>")]
        [InlineData("")]
        [InlineData(null)]
        public void NonWebAddresses_AreNotLinks(string html) => Assert.Empty(ClipLinks.Extract(html));

        [Theory]
        [InlineData("https://a.in/x", true)]
        [InlineData("HTTP://A.IN", true)]
        [InlineData("mailto:a@b.in", true)]
        [InlineData("javascript:alert(1)", false)]
        [InlineData("file:///C:/Windows/system32/calc.exe", false)]
        [InlineData("C:\\Windows\\notepad.exe", false)]
        [InlineData("https://", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsWebAddress_AllowsOnlyWebAndMail(string address, bool expected)
            => Assert.Equal(expected, ClipLinks.IsWebAddress(address));
    }
}
