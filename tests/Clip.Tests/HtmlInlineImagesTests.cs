using System;
using System.IO;
using System.Text;
using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Word puts a copied picture at a temp file and points the HTML at it with file://.
    /// The inbox and the editor can only paint data: images, so those local files must be
    /// copied into the HTML before the offsets are handed to the page.
    /// </summary>
    public class HtmlInlineImagesTests : IDisposable
    {
        readonly string _root;
        readonly string _png;

        public HtmlInlineImagesTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "msohtmlclip-test", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _png = Path.Combine(_root, "clip_image001.png");
            File.WriteAllBytes(_png, Png());
        }

        public void Dispose()
        {
            try { Directory.Delete(Path.Combine(Path.GetTempPath(), "msohtmlclip-test"), true); }
            catch (IOException) { /* the temp folder is already gone, or a file in it is still open */ }
        }

        [Fact]
        public void Inline_WordFileImage_BecomesDataUriInsideTheHtmlOffsets()
        {
            string src = new Uri(_png).AbsoluteUri;
            string html = Envelope($"<p>Hello before.</p><img src=\"{src}\"><p>Hello after.</p>");
            string result = HtmlInlineImages.Inline(html);

            string body = Slice(result);
            Assert.Contains("data:image/png;base64,", body);
            Assert.Contains("Hello before.", body);
            Assert.Contains("Hello after.", body);
            Assert.DoesNotContain("file:", body);
        }

        [Fact]
        public void Inline_KeepsFifteenPicturesAndLeavesTheSixteenth()
        {
            var fragment = new StringBuilder();
            string src = new Uri(_png).AbsoluteUri;
            for (int i = 0; i < 16; i++) fragment.Append("<img src=\"").Append(src).Append("\">");
            string body = Slice(HtmlInlineImages.Inline(Envelope(fragment.ToString())));
            int kept = 0;
            int at = 0;
            while ((at = body.IndexOf("data:image/png;base64,", at, StringComparison.Ordinal)) >= 0)
            {
                kept++;
                at += 1;
            }
            Assert.Equal(15, kept);
            Assert.Contains("file:", body);
        }

        [Fact]
        public void Inline_FileOutsideOfficeTemp_IsLeftAlone()
        {
            string outside = Path.Combine(Path.GetTempPath(), "clip-not-office-" + Guid.NewGuid().ToString("N") + ".png");
            File.WriteAllBytes(outside, Png());
            try
            {
                string src = new Uri(outside).AbsoluteUri;
                string html = $"<p>Words</p><img src=\"{src}\">";
                Assert.Equal(html, HtmlInlineImages.Inline(html));
            }
            finally
            {
                try { File.Delete(outside); } catch { }
            }
        }

        [Fact]
        public void Inline_VmlHiddenInAComment_ImgIsOutsideTheComment()
        {
            string src = new Uri(_png).AbsoluteUri;
            string html = Envelope("<p>Caption</p><!--[if gte vml 1]><v:imagedata src=\"" + src + "\"/><![endif]-->");
            string body = Slice(HtmlInlineImages.Inline(html));
            string visible = System.Text.RegularExpressions.Regex.Replace(body, @"<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.Contains("<img ", visible);
            Assert.Contains("data:image/png;base64,", visible);
            Assert.Contains("Caption", visible);
        }

        [Fact]
        public void Inline_VmlOnlyImage_GainsAnImgThePageCanShow()
        {
            string src = new Uri(_png).AbsoluteUri;
            string html = Envelope($"<p>Caption</p><v:imagedata src=\"{src}\"/>");
            string body = Slice(HtmlInlineImages.Inline(html));
            Assert.Contains("<img ", body);
            Assert.Contains("data:image/png;base64,", body);
            Assert.Contains("Caption", body);
        }

        [Fact]
        public void Inline_SingleQuotedImgAlreadyPresent_NoDuplicatePromoted()
        {
            string src = new Uri(_png).AbsoluteUri;
            string html = Envelope($"<p>Caption</p><img src='{src}'><v:imagedata src=\"{src}\"/>");
            string body = Slice(HtmlInlineImages.Inline(html));
            int at = 0, imgs = 0;
            while ((at = body.IndexOf("<img", at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                imgs++;
                at += 1;
            }
            Assert.Equal(1, imgs);
            Assert.Contains("data:image/png;base64,", body);
        }

        [Fact]
        public void Inline_BomPrefixedEnvelope_InlinesAndRewritesOffsets()
        {
            string src = new Uri(_png).AbsoluteUri;
            string html = BomEnvelope($"<p>Hello before.</p><img src=\"{src}\"><p>Hello after.</p>");
            string result = HtmlInlineImages.Inline(html);

            string body = Slice(result);
            Assert.Contains("data:image/png;base64,", body);
            Assert.Contains("Hello before.", body);
            Assert.Contains("Hello after.", body);
            Assert.DoesNotContain("file:", body);
        }

        static string BomEnvelope(string fragment)
        {
            const string header = "\uFEFFVersion:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            const string open = "<html><body><!--StartFragment-->";
            const string close = "<!--EndFragment--></body></html>";
            int headerLength = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0, 0, 0));
            int startFragment = headerLength + Encoding.UTF8.GetByteCount(open);
            int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
            int endHtml = endFragment + Encoding.UTF8.GetByteCount(close);
            return string.Format(header, headerLength, endHtml, startFragment, endFragment) + open + fragment + close;
        }

        static string Envelope(string fragment)
        {
            const string header = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            const string open = "<html><body><!--StartFragment-->";
            const string close = "<!--EndFragment--></body></html>";
            int headerLength = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0, 0, 0));
            int startFragment = headerLength + Encoding.UTF8.GetByteCount(open);
            int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
            int endHtml = endFragment + Encoding.UTF8.GetByteCount(close);
            return string.Format(header, headerLength, endHtml, startFragment, endFragment) + open + fragment + close;
        }

        /// <summary>The same StartHTML/EndHTML byte slice the page uses.</summary>
        static string Slice(string cfHtml)
        {
            int start = Offset(cfHtml, "StartHTML");
            int end = Offset(cfHtml, "EndHTML");
            byte[] bytes = Encoding.UTF8.GetBytes(cfHtml);
            return Encoding.UTF8.GetString(bytes, start, end - start);
        }

        static int Offset(string cfHtml, string name)
        {
            int line = cfHtml.IndexOf(name + ":", StringComparison.Ordinal);
            int value = line + name.Length + 1;
            return int.Parse(cfHtml.Substring(value, 10));
        }

        static byte[] Png()
        {
            // 1×1 red PNG.
            return Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        }
    }
}
