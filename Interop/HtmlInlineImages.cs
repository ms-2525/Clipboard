using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Clip.Interop
{
    /// <summary>
    /// Word and Outlook store a copied picture as a file under their temp clip folder and
    /// point the HTML at it with <c>file://</c> (an <c>img</c>, or only a <c>v:imagedata</c>).
    /// The page never reads local files and never loads a remote image, so a picture the inbox
    /// and the editor can show has to be a <c>data:image</c> payload. Offsets in a CF_HTML
    /// header are rewritten because those byte counts are how the page finds the body.
    /// </summary>
    public static class HtmlInlineImages
    {
        const int MaxBytes = 1_500_000;
        const int MaxImages = 15;

        static readonly Regex Src = new Regex(
            @"\bsrc\s*=\s*(?:""(?<u>[^""]+)""|'(?<u>[^']+)'|(?<u>[^\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex Vml = new Regex(
            @"<v:imagedata\b[^>]*\bsrc\s*=\s*(?:""(?<u>data:image/[^""]+)""|'(?<u>data:image/[^']+)')[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static string Inline(string html)
        {
            if (string.IsNullOrEmpty(html) || html.IndexOf("file:", StringComparison.OrdinalIgnoreCase) < 0)
                return html;

            if (!TrySplit(html, out string header, out string body, out int startHtml))
                return Finish(html);

            string done = Finish(body);
            if (done == body) return html;

            int endHtml = startHtml + Encoding.UTF8.GetByteCount(done);
            header = Patch(header, "EndHTML", endHtml);
            const string endMark = "<!--EndFragment-->";
            int marker = done.IndexOf(endMark, StringComparison.Ordinal);
            if (marker >= 0)
                header = Patch(header, "EndFragment", startHtml + Encoding.UTF8.GetByteCount(done.Substring(0, marker + endMark.Length)));
            return header + done;
        }

        static string Finish(string html)
        {
            int left = MaxImages;
            string officeDir = OfficeDir(html);
            string inlined = Src.Replace(html, match =>
            {
                if (left <= 0) return match.Value;
                string url = match.Groups["u"].Value;
                if (!TryRead(url, officeDir, out byte[] bytes, out string mime)) return match.Value;
                left--;
                string data = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
                return match.Value.Replace(url, data);
            });
            return Promote(inlined);
        }

        static readonly Regex Comment = new Regex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>
        /// A VML-only picture is not an img, and it often sits inside a Word conditional comment
        /// the page deletes. Put a real img just before the fragment end so it stays on screen.
        /// </summary>
        static string Promote(string html)
        {
            if (html.IndexOf("<v:imagedata", StringComparison.OrdinalIgnoreCase) < 0) return html;
            string visible = Comment.Replace(html, "");
            var extra = new StringBuilder();
            foreach (Match match in Vml.Matches(html))
            {
                string url = match.Groups["u"].Value;
                if (visible.IndexOf("src=\"" + url + "\"", StringComparison.Ordinal) >= 0
                    && visible.IndexOf("<img", StringComparison.OrdinalIgnoreCase) >= 0
                    && HasImg(visible, url)) continue;
                if (extra.ToString().IndexOf(url, StringComparison.Ordinal) >= 0) continue;
                extra.Append("<img src=\"").Append(url).Append("\" alt=\"\">");
            }
            if (extra.Length == 0) return html;
            const string endMark = "<!--EndFragment-->";
            int marker = html.IndexOf(endMark, StringComparison.Ordinal);
            return marker >= 0 ? html.Substring(0, marker) + extra + html.Substring(marker) : extra + html;
        }

        static bool HasImg(string html, string url) =>
            html.IndexOf("<img src=\"" + url + "\"", StringComparison.Ordinal) >= 0
            || html.IndexOf("<img src='" + url + "'", StringComparison.Ordinal) >= 0;

        static bool TryRead(string url, string officeDir, out byte[] bytes, out string mime)
        {
            bytes = null;
            mime = null;
            if (string.IsNullOrEmpty(url) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return false;
            if (url.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) return false;
            string path = null;
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.IsFile)
                path = uri.LocalPath;
            else if (!string.IsNullOrEmpty(officeDir) && url.IndexOf(':') < 0 && url.IndexOf("//", StringComparison.Ordinal) < 0)
                path = Path.Combine(officeDir, url.Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(path)) return false;
            try { path = Path.GetFullPath(path); }
            catch (Exception) { return false; }
            if (!IsOfficeTemp(path)) return false;
            mime = Mime(path);
            if (mime == null) return false;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxBytes) return false;
                bytes = File.ReadAllBytes(path);
                return bytes.Length > 0 && bytes.Length <= MaxBytes;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static string OfficeDir(string html)
        {
            foreach (Match match in Src.Matches(html))
            {
                string url = match.Groups["u"].Value;
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || !uri.IsFile) continue;
                string path;
                try { path = Path.GetFullPath(uri.LocalPath); }
                catch (Exception) { continue; }
                if (!IsOfficeTemp(path)) continue;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return null;
        }

        static bool IsOfficeTemp(string full)
        {
            if (!UnderTemp(full)) return false;
            return full.IndexOf("msohtmlclip", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Content.MSO", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Content.Word", StringComparison.OrdinalIgnoreCase) >= 0
                || full.IndexOf("Content.Outlook", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool UnderTemp(string full)
        {
            if (Under(full, Path.GetTempPath())) return true;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) return false;
            return Under(full, Path.Combine(local, "Temp"))
                || Under(full, Path.Combine(local, "Microsoft", "Windows", "INetCache"));
        }

        static bool Under(string full, string root)
        {
            if (string.IsNullOrEmpty(root)) return false;
            try { root = Path.GetFullPath(root); }
            catch (Exception) { return false; }
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                root += Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        static string Mime(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                default: return null;
            }
        }

        static bool TrySplit(string html, out string header, out string body, out int startHtml)
        {
            header = null;
            body = null;
            startHtml = -1;
            if (!html.StartsWith("Version:", StringComparison.Ordinal)) return false;
            int headerChars = html.IndexOf('<');
            if (headerChars < 0) return false;
            foreach (string line in html.Substring(0, headerChars).Split('\n'))
            {
                int colon = line.IndexOf(':');
                if (colon < 0 || !int.TryParse(line.Substring(colon + 1).Trim(), out int value)) continue;
                if (line.Substring(0, colon).Trim().Equals("StartHTML", StringComparison.OrdinalIgnoreCase) && value >= 0)
                    startHtml = value;
            }
            if (startHtml < 0) return false;
            byte[] bytes = Encoding.UTF8.GetBytes(html);
            if (startHtml >= bytes.Length) return false;
            header = Encoding.UTF8.GetString(bytes, 0, startHtml);
            body = Encoding.UTF8.GetString(bytes, startHtml, bytes.Length - startHtml);
            return true;
        }

        static string Patch(string header, string name, int value)
        {
            string key = name + ":";
            int at = header.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return header;
            int num = at + key.Length;
            if (num + 10 > header.Length) return header;
            return header.Substring(0, num) + value.ToString("D10") + header.Substring(num + 10);
        }
    }
}
