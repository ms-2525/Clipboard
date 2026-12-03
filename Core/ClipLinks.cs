using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Clip.Core
{
    /// <summary>One link inside a rich clip: the words it sits on and the address behind them.</summary>
    public sealed record ClipLink(string Text, string Href);

    /// <summary>
    /// The web and mail addresses behind the words of a rich (HTML) clip. A copied hyperlink shows its
    /// words, so the row chip, "Copy link address" and the editor need the address; this is its one home.
    /// Only http, https and mailto count: a relative, page-anchor, file or script address is never offered
    /// for copying or opening. Each address is listed once, in document order.
    /// </summary>
    public static partial class ClipLinks
    {
        /// <summary>A copied web page can hold hundreds of links; the menu shows ten and "Copy all" needs every one.</summary>
        const int MaxLinks = 500;

        // Lazy body up to the first </a>: anchors do not nest in valid HTML, and the timeout bounds a broken one.
        // Whitespace before href, not a word boundary: data-href and similar attributes are not the address.
        [GeneratedRegex(
            @"<a\b[^>]*?\shref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))[^>]*>(.*?)</a\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, 2000)]
        private static partial Regex AnchorRe();

        [GeneratedRegex(@"<[^>]*>", RegexOptions.CultureInvariant)]
        private static partial Regex TagRe();

        [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
        private static partial Regex SpaceRe();

        public static IReadOnlyList<ClipLink> Extract(string html)
        {
            var links = new List<ClipLink>();
            if (string.IsNullOrEmpty(html) || html.IndexOf("href", StringComparison.OrdinalIgnoreCase) < 0) return links;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (Match m in AnchorRe().Matches(html))
                {
                    string raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                    string href = WebUtility.HtmlDecode(raw).Trim();
                    if (!IsWebAddress(href) || !seen.Add(href)) continue;
                    string text = SpaceRe().Replace(WebUtility.HtmlDecode(TagRe().Replace(m.Groups[4].Value, " ")), " ").Trim();
                    links.Add(new ClipLink(text.Length == 0 ? href : text, href));
                    if (links.Count == MaxLinks) break;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Malformed multi-MB markup: the links found so far stand; a missing link is the allowed failure.
            }
            return links;
        }

        /// <summary>True only for an absolute http, https or mailto address: the only kinds Clip copies or opens.</summary>
        public static bool IsWebAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address) || !Uri.TryCreate(address, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme == Uri.UriSchemeMailto) return uri.AbsoluteUri.Length > "mailto:".Length;
            return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;
        }
    }
}
