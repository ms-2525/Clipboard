using System;
using System.Collections.Generic;

namespace Clip.Core
{
    /// <summary>
    /// Step 1 search grammar: whitespace-separated words are ANDed, a known <c>tag:</c> filters by the
    /// tags <see cref="ClipTags"/> derives, and a leading <c>-</c> excludes. Pure (no IO, no state); the
    /// per-row match is allocation-free and the query is parsed once per request.
    /// </summary>
    public static class ClipSearch
    {
        /// <summary>Every tag <see cref="ClipTags"/> can emit as a language; <c>code:</c> means any of them.</summary>
        static readonly string[] LanguageTags =
        {
            "csharp", "javascript", "typescript", "python", "rust", "php", "go", "java", "shell"
        };

        /// <summary>
        /// Splits a query into positive text terms, excluded text terms (a leading '-' is kept in
        /// <see cref="ClipSearchQuery.Terms"/>), included tags, excluded tags and tag-shaped names that
        /// are not known tags (those still search as text, so nothing the user typed is ignored).
        /// </summary>
        public static ClipSearchQuery Parse(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return ClipSearchQuery.Empty;

            var terms = new List<string>();
            var include = new List<string>();
            var exclude = new List<string>();
            var unknown = new List<string>();
            int i = 0;
            while (i < query.Length)
            {
                while (i < query.Length && char.IsWhiteSpace(query[i])) i++;
                if (i >= query.Length) break;

                bool negate = false;
                // "-1" / "-500" / "-.5" are negative amounts to find, not exclusions (AUDIT M5).
                if (query[i] == '-' && i + 1 < query.Length && !char.IsWhiteSpace(query[i + 1]) && !IsNumberAt(query, i + 1))
                {
                    negate = true;
                    i++;
                }

                if (query[i] == '"')
                {
                    i++;
                    int start = i;
                    while (i < query.Length && query[i] != '"') i++;
                    string phrase = query.Substring(start, i - start);
                    if (i < query.Length) i++; // closing quote
                    if (phrase.Length > 0) terms.Add(negate ? "-" + phrase : phrase);
                    continue;
                }

                int tokenStart = i;
                while (i < query.Length && !char.IsWhiteSpace(query[i])) i++;
                string token = query.Substring(tokenStart, i - tokenStart);
                if (token.Length == 0) continue;

                if (TryTagToken(token, out string tag))
                {
                    if (negate) exclude.Add(tag);
                    else include.Add(tag);
                }
                else
                {
                    // Bare "tag:" is an empty filter: it opens the dropdown and shows all rows,
                    // and is not a tag named "tag".
                    if (token.Equals("tag:", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) && token.Length > 4)
                        AddUnknown(unknown, token.Substring(4));
                    terms.Add(negate ? "-" + token : token);
                }
            }

            return new ClipSearchQuery(Freeze(terms), Freeze(include), Freeze(exclude), Freeze(unknown));
        }

        /// <summary>
        /// True when every text term is present (or every excluded one absent) and every included tag
        /// is present while every excluded tag is absent. Text comparison is the same ordinal,
        /// case-insensitive substring <see cref="SearchService.Filter"/> uses.
        /// </summary>
        public static bool Matches(ClipboardItem item, IReadOnlyList<string> tags, ClipSearchQuery query)
        {
            if (query == null) return true;

            for (int i = 0; i < query.Terms.Length; i++)
            {
                string term = query.Terms[i];
                bool negated = IsExcluded(term);
                bool found = Contains(item, term.AsSpan(negated ? 1 : 0));
                if (negated ? found : !found) return false;
            }

            for (int i = 0; i < query.Include.Length; i++)
                if (!HasTag(tags, query.Include[i])) return false;
            for (int i = 0; i < query.Exclude.Length; i++)
                if (HasTag(tags, query.Exclude[i])) return false;
            return true;
        }

        /// <summary>
        /// How a <see cref="ClipSearchQuery.Terms"/> entry carries its sign: a leading '-' means "must not
        /// occur", unless a number follows it ("-1" is the literal text the parser kept).
        /// shortcut: a negated quoted phrase starting with a digit (-"1 x") reads back as literal text; give
        /// Terms a separate sign if that ever matters.
        /// </summary>
        public static bool IsExcluded(string term) => term.Length > 1 && term[0] == '-' && !IsNumberAt(term, 1);

        /// <summary>
        /// One search term as an FTS5 MATCH expression over <c>items_fts</c>, or null when the term has no
        /// word the index can express (pure symbols like "C:"), so the caller uses the exact body scan for
        /// it. A single word becomes a prefix query ("budg"* finds "budget"); a phrase stays a quoted phrase.
        /// Only letters and digits pass through: anything else (a hyphen, a dot, an apostrophe) changes
        /// tokenisation, and the exact scan stays correct where the index would guess.
        /// </summary>
        public static string ToFtsTerm(string term)
        {
            if (string.IsNullOrWhiteSpace(term)) return null;
            var words = new List<string>();
            int i = 0;
            while (i < term.Length)
            {
                while (i < term.Length && char.IsWhiteSpace(term[i])) i++;
                if (i >= term.Length) break;
                int start = i;
                while (i < term.Length && !char.IsWhiteSpace(term[i]))
                {
                    if (!char.IsLetterOrDigit(term[i])) return null;
                    i++;
                }
                words.Add(term.Substring(start, i - start));
            }
            if (words.Count == 0) return null;
            string phrase = string.Join(" ", words); // quote-free: only letters and digits passed
            return words.Count == 1 ? "\"" + phrase + "\"*" : "\"" + phrase + "\"";
        }

        /// <summary>
        /// For a term <see cref="ToFtsTerm"/> cannot express ("a@gmail.com", "C:\x", "foo_bar"): an FTS AND of the
        /// words that are certainly whole index tokens in any matching text, so the exact scan only runs over
        /// those candidates instead of every long body. A word preceded by a symbol inside the term is a
        /// token start; followed by a symbol it is a whole token, at the term's end a token prefix. The
        /// leading word can sit mid-token ("ail.com" in "gmail.com"), so it never filters. Null = no safe
        /// word: the caller scans everything, exactly as before.
        /// </summary>
        public static string ToFtsPrefilter(string term)
        {
            if (string.IsNullOrEmpty(term)) return null;
            var parts = new List<string>();
            int i = 0;
            while (i < term.Length)
            {
                if (!IsTokenChar(term[i])) { i++; continue; }
                int start = i;
                while (i < term.Length && IsTokenChar(term[i])) i++;
                if (start == 0) continue; // may be the tail of a longer token
                string word = term.Substring(start, i - start);
                parts.Add(i == term.Length ? "\"" + word + "\"*" : "\"" + word + "\"");
            }
            return parts.Count == 0 ? null : string.Join(" AND ", parts);
        }

        // unicode61 keeps letters, numbers (incl. ² ½ Ⅷ), marks, private-use and non-BMP characters inside a
        // token; everything else separates. Erring towards "token" only merges words, which keeps the filter safe.
        static bool IsTokenChar(char c) =>
            char.IsLetterOrDigit(c) || char.IsSurrogate(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is
                System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark or System.Globalization.UnicodeCategory.OtherNumber
                or System.Globalization.UnicodeCategory.LetterNumber or System.Globalization.UnicodeCategory.PrivateUse;

        // ---- grammar ----------------------------------------------------------------------------

        /// <summary>A digit, or '.' then a digit, at <paramref name="i"/>: the start of an amount.</summary>
        static bool IsNumberAt(string s, int i) =>
            i < s.Length && (char.IsDigit(s[i]) || (s[i] == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])));

        /// <summary>
        /// A tag token is exactly the explicit prefix plus a known name ("tag:image").
        /// Bare "image:" is plain text, never a filter: one syntax only, so a URL, a path or
        /// a drive ("C:") can never silently become a filter either.
        /// </summary>
        static bool TryTagToken(string token, out string tag)
        {
            tag = null;
            // One syntax only: `tag:name`. Bare `image:` is text (Q10 full switch).
            if (!token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase)) return false;
            string body = token.Substring(4);
            if (body.Length == 0) return false;
            return TryCanonical(body, out tag);
        }

        /// <summary>The known ids <see cref="ClipTags"/> emits, plus the aliases the step plan promises.</summary>
        static bool TryCanonical(string name, out string tag)
        {
            string lower = name.ToLowerInvariant();
            switch (lower)
            {
                case "image":
                case "img":
                case "pic":
                case "photo":
                case "screenshot":
                    tag = "image";
                    return true;

                case "files":
                case "file":
                case "attachment":
                    tag = "files";
                    return true;

                case "spreadsheet":
                case "excel":
                case "sheet":
                case "xls":
                case "csv":
                    tag = "spreadsheet";
                    return true;

                case "link":
                case "url":
                case "website":
                    tag = "link";
                    return true;

                case "code":
                    tag = "code";
                    return true;

                case "email":
                    tag = "email";
                    return true;

                case "path":
                    tag = "path";
                    return true;

                case "color":
                case "colour":
                    tag = "color";
                    return true;

                case "number":
                case "json":
                case "html":
                case "sql":
                case "xml":
                case "csharp":
                case "javascript":
                case "typescript":
                case "python":
                case "rust":
                case "php":
                case "go":
                case "java":
                case "shell":
                case "powershell":
                case "bash":
                case "sh":
                    tag = lower == "powershell" || lower == "bash" || lower == "sh" ? "shell" : lower;
                    return true;

                default:
                    tag = null;
                    return false;
            }
        }

        static void AddUnknown(List<string> unknown, string name)
        {
            for (int i = 0; i < unknown.Count; i++)
                if (string.Equals(unknown[i], name, StringComparison.OrdinalIgnoreCase)) return;
            unknown.Add(name.ToLowerInvariant());
        }

        // ---- matching ---------------------------------------------------------------------------

        /// <summary>The value is a span so a "-" exclusion never allocates a stripped copy per row.</summary>
        static bool Contains(ClipboardItem item, ReadOnlySpan<char> value)
        {
            if (item == null) return false;
            if (item.Text != null && SearchService.Contains(item.Text.AsSpan(), value)) return true;
            // AppName is searchable in the existing SearchService.Filter too.
            if (item.AppName != null && SearchService.Contains(item.AppName.AsSpan(), value)) return true;
            // An image (or a legacy row) has no text; its file list and window title are what it has.
            // Empty string means "no text", not "text that blocks the fallback" (AUDIT F14).
            if (string.IsNullOrEmpty(item.Text))
            {
                if (item.Uris != null && SearchService.Contains(item.Uris.AsSpan(), value)) return true;
                if (item.WindowTitle != null && SearchService.Contains(item.WindowTitle.AsSpan(), value)) return true;
            }
            return false;
        }

        static bool HasTag(IReadOnlyList<string> tags, string tag)
        {
            if (tags == null) return false;
            if (string.Equals(tag, "code", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < tags.Count; i++)
                    if (IsLanguage(tags[i])) return true;
                return false;
            }
            for (int i = 0; i < tags.Count; i++)
                if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool IsLanguage(string tag)
        {
            for (int i = 0; i < LanguageTags.Length; i++)
                if (string.Equals(LanguageTags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string[] Freeze(List<string> list) => list.Count == 0 ? Array.Empty<string>() : list.ToArray();
    }

    /// <summary>
    /// A parsed query. <see cref="Terms"/> keeps its order and sign: "foo" must occur, "-foo" must not.
    /// <see cref="Include"/> / <see cref="Exclude"/> hold canonical tag ids ("excel:" appears as
    /// "spreadsheet"); <see cref="UnknownTags"/> holds lower-case names, without the colon, for a hint.
    /// </summary>
    public sealed class ClipSearchQuery
    {
        public string[] Terms { get; }
        public string[] Include { get; }
        public string[] Exclude { get; }
        public string[] UnknownTags { get; }

        internal ClipSearchQuery(string[] terms, string[] include, string[] exclude, string[] unknownTags)
        {
            Terms = terms;
            Include = include;
            Exclude = exclude;
            UnknownTags = unknownTags;
        }

        internal static readonly ClipSearchQuery Empty = new ClipSearchQuery(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
    }
}
