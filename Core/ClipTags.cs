using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clip.Core
{
    /// <summary>
    /// DESIGN-language.md §3.1: tags are derived at read time and only from a positive test. A
    /// heuristic that can be wrong returns nothing; a missing tag is acceptable, a wrong one is not.
    /// Allocation-light: the list calls this for up to 1,000 rows and a tagged row allocates one
    /// short list plus the returned array.
    /// <para>
    /// Every pattern here is a <see cref="GeneratedRegexAttribute"/> partial method: the matcher is
    /// emitted as source at build time instead of as dynamic IL on first use. Pattern text and
    /// options are unchanged by that swap. This is the whole point of the slice: classification runs
    /// over every visible row, so the old dynamic-IL compile cost landed on the first list render.
    /// </para>
    /// </summary>
    public static partial class ClipTags
    {
        // ---- text shapes ----------------------------------------------------------------------

        [GeneratedRegex(
            @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex EmailRe();

        // No whitespace is allowed: a path with a space is indistinguishable from prose that starts
        // with a path ("C:\x.txt. Then read it"), and a missing tag is the allowed failure.
        [GeneratedRegex(
            @"^(?:[A-Za-z]:\\[^\s<>:""|?*]+|\\\\[^\\/\s]+\\[^\\/\s]+(?:\\[^\s<>:""|?*]*)?)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex PathRe();

        [GeneratedRegex(
            @"^(?:#[0-9A-Fa-f]{3}|#[0-9A-Fa-f]{6}|(?:rgb|hsl)\(\s*[0-9.%+\-\s,/]+\))$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex ColorRe();

        [GeneratedRegex(
            @"^\s*<(?:!doctype\s+html|(?:html|head|body|div|span|p|a|table|thead|tbody|tr|td|th|ul|ol|li|h[1-6]|b|i|strong|em|br|img|script|style|meta|link|title|section|article|header|footer|nav|form|input|button|svg)(?:\s[^>]*)?)>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex HtmlRe();

        // A bare verb is too easy to meet in prose ("Delete from the list"), so the statement shape is
        // part of the proof. A query this strict can miss terse SQL, which is the allowed failure.
        // DDL needs its terminator: "Drop table reservations, please." is prose, not SQL.
        [GeneratedRegex(
            @"^\s*(?:SELECT\s+(?:\*|[\w.$]+(?:\s*,\s*[\w.$]+)*)\s+FROM\s+[\w.$]+|INSERT\s+INTO\s+[\w.$]+\s*(?:\(|VALUES\b|SELECT\b)|UPDATE\s+[\w.$]+\s+SET\s+[\w.$]+\s*=|DELETE\s+FROM\s+[\w.$]+\s*(?:WHERE\b|;|$)|(?:CREATE\s+(?:OR\s+REPLACE\s+)?(?:TABLE|VIEW|INDEX|DATABASE)|ALTER\s+TABLE|DROP\s+(?:TABLE|VIEW|INDEX|DATABASE))\s+[\w.$]+[^;\r\n]*;)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex SqlRe();

        [GeneratedRegex(
            @"^\s*<\?xml\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex XmlRe();

        /// <summary>
        /// Tags that are only proven by the whole body. A list row carries PreviewChars, and a cut
        /// tail can turn a path followed by prose into "a path" or a partial JSON object into JSON.
        /// The prefix shapes (html, xml, sql) and the line-anchored language rules survive a preview.
        /// </summary>
        static readonly string[] WholeTextTags =
        {
            "link", "email", "path", "color", "number", "json"
        };

        /// <summary>True when this tag may only be emitted for a row that carries the whole body.</summary>
        static bool NeedsWholeText(string tag)
        {
            for (int i = 0; i < WholeTextTags.Length; i++)
                if (string.Equals(WholeTextTags[i], tag, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// The shape rules in §3.1 order; the first proven tag wins. Every entry is a method group:
        /// the generated <see cref="Regex"/> is reached through a named predicate rather than a
        /// closure, so nothing is allocated to build the table.
        /// </summary>
        static readonly (string Tag, Func<string, bool> Test)[] ShapeRules =
        {
            ("link", IsSingleUrl),
            ("email", IsEmail),
            ("path", IsPath),
            ("color", IsColor),
            ("number", IsNumber),
            ("json", IsJson),
            ("html", IsHtml),
            ("sql", IsSql),
            ("xml", IsXml),
        };

        // ---- language signatures --------------------------------------------------------------
        // A tag needs code shape, not code words: "Cheque status: void" and "This function
        // (callback) runs" are ordinary prose, so a keyword or a vocabulary word is never proof on
        // its own. A snippet these rules miss is the allowed failure (§3.1), a prose sentence they
        // tag is not.
        //
        // Python's `from X import Y` is the one shape that is genuinely ambiguous: a single bare
        // module name plus a single bare symbol — "from bank import statement" — is
        // indistinguishable from an English sentence, so it is not proof. A dotted module
        // ("os.path"), an underscored one ("my_module"), a parenthesised list, a second symbol, an
        // `as` alias or a star is code shape, and is. The cost, plainly: a one-line
        // "from bank import reconcile" snippet now goes untagged. Missing is allowed, wrong is not.

        [GeneratedRegex(
            @"(?m)^[ \t]*using\s+System(?:\.\w+)*[ \t]*;|^[ \t]*namespace\s+[A-Z]\w*(?:\.[A-Za-z_]\w*)*|^[ \t]*(?:public|internal)[ \t]+(?:(?:sealed|static|abstract|partial)[ \t]+)*(?:class|record|struct|interface)\s+[A-Z]\w*|\bConsole\.WriteLine\s*\(",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
        private static partial Regex CSharpRe();

        [GeneratedRegex(
            @"\binterface\s+[A-Z]\w*(?:[ \t]*<[^<>\r\n]+>)?[ \t]*\{|\benum\s+[A-Z]\w*[ \t]*\{|^[ \t]*(?:export[ \t]+)?type\s+[A-Z]\w*(?:[ \t]*<[^<>\r\n]+>)?[ \t]*=|\bimplements\s+[A-Z]\w*|:[ \t]*Promise[ \t]*<|:[ \t]*(?:string|number|boolean)[ \t]*\[\]|\bas[ \t]+const\b|^[ \t]*import\s+[^;\r\n]*[ \t]+from[ \t]+['""][^'""\r\n]+['""]|\b(?:class|function|const|let|var)\s+[A-Za-z_$][\w$]*[ \t]*<[A-Z]\w*(?:\s+extends\s+[^<>\r\n]+)?>[ \t]*[({=]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
        private static partial Regex TypeScriptRe();

        [GeneratedRegex(
            @"\bfunction\s*(?:[A-Za-z_$][\w$]*[ \t]*)?\([^)\r\n]*\)[ \t]*\{|=>[ \t]*[{(]|\b(?:const|let|var)\s+[A-Za-z_$][\w$]*[ \t]*=[ \t]*require\s*\(|\bconsole\.log\s*\(|\bdocument\.(?:getElementById|querySelector|querySelectorAll|addEventListener|createElement|body|head|write)\b|\baddEventListener\s*\(",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex JavaScriptRe();

        [GeneratedRegex(
            @"(?m)^[ \t]*def\s+[A-Za-z_]\w*[ \t]*\([^)\r\n]*\)[ \t]*(?:->[^:\r\n]+)?:[ \t]*\r?\n[ \t]+\S|^[ \t]*if\s+__name__\s*==\s*['""]__main__['""]|\bself\.|^[ \t]*import\s+[a-z_][\w.]*(?:\s*,\s*[a-z_][\w.]*)*\s*(?:#.*)?$|^[ \t]*from[ \t]+(?:(?:[a-z][\w.]*[._][\w.]*|_[\w.]*)[ \t]+import[ \t]+(?:\([ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*[ \t]*,?[ \t]*\)|\*|[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?)|[a-z][a-z0-9]*[ \t]+import[ \t]+(?:\([ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*[ \t]*,?[ \t]*\)|\*|[A-Za-z_]\w*[ \t]+as[ \t]+[A-Za-z_]\w*|[A-Za-z_]\w*[ \t]*,[ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?))[ \t]*(?:#.*)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
        private static partial Regex PythonRe();

        [GeneratedRegex(
            @"\bfn\s+main\s*\(|\bfn\s+[a-z_]\w*\s*\([^)\r\n]*\)\s*->|\buse\s+std::",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex RustRe();

        [GeneratedRegex(
            @"<\?php\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex PhpRe();

        [GeneratedRegex(
            @"(?m)^[ \t]*package\s+main\b|\bfunc\s+main\s*\(|\bfunc\s+[a-z_]\w*\s*\(|^[ \t]*import[ \t]+\(",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
        private static partial Regex GoRe();

        [GeneratedRegex(
            @"\bimport\s+java\.|\bpublic\s+static\s+void\s+main\s*\(|\bSystem\.out\.println\s*\(",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex JavaRe();

        [GeneratedRegex(
            @"\A#!.*\b(?:bash|zsh|ksh|dash|sh)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant)]
        private static partial Regex ShellRe();

        /// <summary>
        /// The language rules in the §3.1 priority order; the first match is the tag. Method groups
        /// again, so the table holds no closures and a generated matcher is reached by name.
        /// </summary>
        static readonly (string Tag, Func<string, bool> Test)[] LanguageRules =
        {
            ("csharp", IsCSharp),
            ("typescript", IsTypeScript),
            ("javascript", IsJavaScript),
            ("python", IsPython),
            ("rust", IsRust),
            ("php", IsPhp),
            ("go", IsGo),
            ("java", IsJava),
            ("shell", IsShell),
        };

        /// <summary>
        /// The canonical language tags ClipTags can emit, in rule order; one home for the rule gate
        /// and <see cref="ClipSearch"/>'s language tag filters.
        /// </summary>
        internal static readonly string[] LanguageTags = LanguageRuleTags();

        static string[] LanguageRuleTags()
        {
            var tags = new string[LanguageRules.Length];
            for (int i = 0; i < tags.Length; i++) tags[i] = LanguageRules[i].Tag;
            return tags;
        }

        /// <summary>True when <paramref name="tag"/> is a language tag ClipTags can emit.</summary>
        internal static bool IsLanguageTag(string tag)
        {
            for (int i = 0; i < LanguageTags.Length; i++)
                if (string.Equals(LanguageTags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// A canonical language name or shell alias ("bash", "sh", "powershell") → its canonical tag.
        /// Shared with <see cref="ClipSearch"/> so filtering and classification use one vocabulary.
        /// </summary>
        internal static bool TryLanguageTag(string name, out string tag)
        {
            if (string.Equals(name, "bash", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "sh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "powershell", StringComparison.OrdinalIgnoreCase))
            {
                tag = "shell";
                return true;
            }
            for (int i = 0; i < LanguageTags.Length; i++)
            {
                if (!string.Equals(LanguageTags[i], name, StringComparison.OrdinalIgnoreCase)) continue;
                tag = LanguageTags[i];
                return true;
            }
            tag = null;
            return false;
        }

        /// <summary>
        /// One pass over prose instead of nine, so it can only answer "no language matches"; the
        /// ordered rules above still decide which tag. The list calls this for up to 1,000 rows; a
        /// regex per language would spend the 50 ms search budget on rows that carry no code at all.
        /// <para>
        /// The pattern is the literal concatenation of the nine rule patterns in
        /// <see cref="LanguageRules"/> order, because <see cref="GeneratedRegexAttribute"/> needs a
        /// constant and the earlier build folded the table into one at run time. The duplication is
        /// checked by <see cref="VerifyLanguageGate"/> against <see cref="LanguageSamples"/>: a rule
        /// whose pattern does not reach this literal fails, by language name, instead of silently
        /// never firing. <c>NonBacktracking</c> is load-bearing — it forbids
        /// lookarounds, so a rule added to the table must stay free of them or this literal stops
        /// matching its own sample.
        /// </para>
        /// </summary>
        [GeneratedRegex(
            @"(?:"
            + @"(?m)^[ \t]*using\s+System(?:\.\w+)*[ \t]*;|^[ \t]*namespace\s+[A-Z]\w*(?:\.[A-Za-z_]\w*)*|^[ \t]*(?:public|internal)[ \t]+(?:(?:sealed|static|abstract|partial)[ \t]+)*(?:class|record|struct|interface)\s+[A-Z]\w*|\bConsole\.WriteLine\s*\("
            + @")|(?:"
            + @"\binterface\s+[A-Z]\w*(?:[ \t]*<[^<>\r\n]+>)?[ \t]*\{|\benum\s+[A-Z]\w*[ \t]*\{|^[ \t]*(?:export[ \t]+)?type\s+[A-Z]\w*(?:[ \t]*<[^<>\r\n]+>)?[ \t]*=|\bimplements\s+[A-Z]\w*|:[ \t]*Promise[ \t]*<|:[ \t]*(?:string|number|boolean)[ \t]*\[\]|\bas[ \t]+const\b|^[ \t]*import\s+[^;\r\n]*[ \t]+from[ \t]+['""][^'""\r\n]+['""]|\b(?:class|function|const|let|var)\s+[A-Za-z_$][\w$]*[ \t]*<[A-Z]\w*(?:\s+extends\s+[^<>\r\n]+)?>[ \t]*[({=]"
            + @")|(?:"
            + @"\bfunction\s*(?:[A-Za-z_$][\w$]*[ \t]*)?\([^)\r\n]*\)[ \t]*\{|=>[ \t]*[{(]|\b(?:const|let|var)\s+[A-Za-z_$][\w$]*[ \t]*=[ \t]*require\s*\(|\bconsole\.log\s*\(|\bdocument\.(?:getElementById|querySelector|querySelectorAll|addEventListener|createElement|body|head|write)\b|\baddEventListener\s*\("
            + @")|(?:"
            + @"(?m)^[ \t]*def\s+[A-Za-z_]\w*[ \t]*\([^)\r\n]*\)[ \t]*(?:->[^:\r\n]+)?:[ \t]*\r?\n[ \t]+\S|^[ \t]*if\s+__name__\s*==\s*['""]__main__['""]|\bself\.|^[ \t]*import\s+[a-z_][\w.]*(?:\s*,\s*[a-z_][\w.]*)*\s*(?:#.*)?$|^[ \t]*from[ \t]+(?:(?:[a-z][\w.]*[._][\w.]*|_[\w.]*)[ \t]+import[ \t]+(?:\([ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*[ \t]*,?[ \t]*\)|\*|[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?)|[a-z][a-z0-9]*[ \t]+import[ \t]+(?:\([ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*[ \t]*,?[ \t]*\)|\*|[A-Za-z_]\w*[ \t]+as[ \t]+[A-Za-z_]\w*|[A-Za-z_]\w*[ \t]*,[ \t]*[A-Za-z_]\w*(?:[ \t]*,[ \t]*[A-Za-z_]\w*)*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?))[ \t]*(?:#.*)?$"
            + @")|(?:"
            + @"\bfn\s+main\s*\(|\bfn\s+[a-z_]\w*\s*\([^)\r\n]*\)\s*->|\buse\s+std::"
            + @")|(?:"
            + @"<\?php\b"
            + @")|(?:"
            + @"(?m)^[ \t]*package\s+main\b|\bfunc\s+main\s*\(|\bfunc\s+[a-z_]\w*\s*\(|^[ \t]*import[ \t]+\("
            + @")|(?:"
            + @"\bimport\s+java\.|\bpublic\s+static\s+void\s+main\s*\(|\bSystem\.out\.println\s*\("
            + @")|(?:"
            + @"\A#!.*\b(?:bash|zsh|ksh|dash|sh)\b"
            + @")",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Multiline | RegexOptions.IgnoreCase)]
        private static partial Regex AnyLanguageRe();

        /// <summary>
        /// One short sample that the matching language rule above is known to match, in the same
        /// order. Used only by the one-time gate check.
        /// </summary>
        static readonly (string Tag, string Sample)[] LanguageSamples =
        {
            ("csharp", "using System;"),
            ("typescript", "interface Foo {"),
            ("javascript", "console.log(1)"),
            ("python", "import os"),
            ("rust", "fn main() { }"),
            ("php", "<?php echo 1; ?>"),
            ("go", "func main() { }"),
            ("java", "import java.util.List;"),
            ("shell", "#!/bin/bash"),
        };

        // Set once by VerifyLanguageGate. A plain bool rather than Lazy<T>: the work is bounded, the
        // worst outcome of a race is doing it twice, and a torn read is impossible for a bool.
        static bool languageGateVerified;

        /// <summary>
        /// <see cref="AnyLanguageRe"/> is a hand-written literal, because [GeneratedRegex] needs a
        /// constant pattern so it can no longer be folded out of <see cref="LanguageRules"/> at run
        /// time. That makes the two able to drift, and drift here is silent: this regex is the gate in
        /// front of the ordered rules, so a language whose pattern is missing from it is never tagged
        /// at all — no exception, just a tag that quietly stops appearing.
        /// <para>
        /// So the drift is made loud: every language must still match its own short sample, and the
        /// failure names the language. This is the same guarantee the old comment promised ("a rule
        /// added must stay free of lookarounds or the type initializer throws"), spelled out per
        /// language instead of as a whole-pattern exception.
        /// </para>
        /// <para>
        /// It runs on the first call that reaches the language pass, not in a static constructor:
        /// constructing the gate decompiles to one-time construction cost, and an image row or a
        /// shape-tagged row never consults it. Measured: from a static constructor the image path pays
        /// that cost too; from here only the first prose row does.
        /// </para>
        /// </summary>
        static void VerifyLanguageGate()
        {
            if (languageGateVerified) return;

            if (LanguageSamples.Length != LanguageRules.Length)
                throw new InvalidOperationException(
                    "ClipTags: LanguageSamples (" + LanguageSamples.Length + ") and LanguageRules ("
                    + LanguageRules.Length + ") disagree; every language rule needs one positive sample so "
                    + "AnyLanguageRe can be checked against it.");

            for (int i = 0; i < LanguageSamples.Length; i++)
            {
                string tag = LanguageSamples[i].Tag;
                string sample = LanguageSamples[i].Sample;

                if (!string.Equals(LanguageRules[i].Tag, tag, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "ClipTags: LanguageSamples and LanguageRules are out of order at index " + i
                        + " ('" + tag + "' vs '" + LanguageRules[i].Tag + "'); the samples have to line up "
                        + "with the §3.1 priority order.");

                if (AnyLanguageRe().IsMatch(sample)) continue;

                throw new InvalidOperationException(
                    "ClipTags.AnyLanguageRe does not match the '" + tag + "' language sample \"" + sample
                    + "\". Its pattern is missing from the generated alternation (or the rule gained a "
                    + "construct NonBacktracking rejects), so the '" + tag + "' rule in LanguageRules can "
                    + "never fire through the gate.");
            }

            languageGateVerified = true;
        }

        // ---- classify -------------------------------------------------------------------------

        /// <summary>
        /// Returns proven camelCase tags in the §3.1 order, or an empty shared array when unsure.
        /// <paramref name="formats"/> is the format-name list a list row already carries; when null,
        /// the item's own format tuples are used.
        /// </summary>
        public static string[] Classify(ClipboardItem item, IReadOnlyList<string> formats)
        {
            if (item == null) return Array.Empty<string>();

            // An image is a picture, whatever its OCR text says. The rules below describe text the user copied;
            // an incidental word in a screenshot must never mint link/path/number/language, and formats on an
            // image row (DIB, PNG) prove nothing about its content.
            if (string.Equals(item.Kind, "image", StringComparison.OrdinalIgnoreCase) ||
                (item.Image != null && item.Image.Length > 0))
                return new[] { "image" };

            List<string> tags = null;

            bool fileDrop = false, spreadsheet = false;
            if (formats != null)
            {
                for (int i = 0; i < formats.Count; i++)
                    ClipExport.ScanFormat(formats[i], ref fileDrop, ref spreadsheet);
            }
            else if (item.Formats != null)
            {
                foreach (var format in item.Formats)
                    ClipExport.ScanFormat(format.Item1, ref fileDrop, ref spreadsheet);
            }

            if (fileDrop) tags = Add(tags, "files");
            if (spreadsheet) tags = Add(tags, "spreadsheet");
            // An edited grid outlives its Biff blobs (dropped on save as stale): the kind carries it.
            if (string.Equals(item.Kind, "sheet", StringComparison.OrdinalIgnoreCase))
                tags = Add(tags, "spreadsheet");

            // A list row carries only PreviewChars of the body. Whole-text shapes are skipped on a
            // preview because its cut tail can mint a path or a JSON document that the full body does
            // not prove; formats, the image payload, the prefix shapes and the line-anchored
            // language rules are still safe. Missing is allowed, a wrong tag is not.
            if (string.IsNullOrWhiteSpace(item.Text)) return Result(tags);
            string text = item.Text.Trim();
            bool shape = false;

            for (int i = 0; i < ShapeRules.Length; i++)
            {
                if (item.IsTruncated && NeedsWholeText(ShapeRules[i].Tag)) continue;
                if (!ShapeRules[i].Test(text)) continue;
                tags = Add(tags, ShapeRules[i].Tag);
                shape = true;
                break;
            }

            // One language only: a snippet is one language, and a structural tag already explains the
            // text (an HTML page with a script is html, not javascript).
            if (!shape)
            {
                string language = Language(text);
                if (language != null) tags = Add(tags, language);
            }

            return Result(tags);
        }

        static bool IsSingleUrl(string text)
        {
            // Cheap prefix gate first: Uri.TryCreate would build a Uri for every prose row.
            if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 0; i < text.Length; i++)
                if (char.IsWhiteSpace(text[i])) return false;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
            return uri.Host.Length > 0 &&
                (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
        }

        static bool IsEmail(string text)
        {
            if (!EmailRe().IsMatch(text)) return false;
            // Reasonable-people guards: no consecutive dots, no leading/trailing dot in local part.
            if (text.Contains("..")) return false;
            int at = text.IndexOf('@');
            if (at <= 0 || text[0] == '.' || text[at - 1] == '.') return false;
            if (text.IndexOf("@-", StringComparison.Ordinal) >= 0) return false;
            return true;
        }

        static bool IsNumber(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
            double.IsFinite(value);

        // The regex-backed shape predicates. Each is a plain method so the rule tables above can
        // take a method group; the pattern itself lives on the generated partial method.

        static bool IsPath(string text) => PathRe().IsMatch(text);

        static bool IsColor(string text) => ColorRe().IsMatch(text);

        static bool IsHtml(string text) => HtmlRe().IsMatch(text);

        static bool IsSql(string text) => SqlRe().IsMatch(text);

        static bool IsXml(string text) => XmlRe().IsMatch(text);

        // The regex-backed language predicates, one per row of LanguageRules.

        static bool IsCSharp(string text) => CSharpRe().IsMatch(text);

        static bool IsTypeScript(string text) => TypeScriptRe().IsMatch(text);

        static bool IsJavaScript(string text) => JavaScriptRe().IsMatch(text);

        static bool IsPython(string text) => PythonRe().IsMatch(text);

        static bool IsRust(string text) => RustRe().IsMatch(text);

        static bool IsPhp(string text) => PhpRe().IsMatch(text);

        static bool IsGo(string text) => GoRe().IsMatch(text);

        static bool IsJava(string text) => JavaRe().IsMatch(text);

        static bool IsShell(string text) => ShellRe().IsMatch(text);

        /// <summary>
        /// Only an object or array counts. A raw number/string is valid JSON too, but tagging "42" as
        /// json would call a number a document; number/colour already own those shapes.
        /// </summary>
        static bool IsJson(string text)
        {
            if (text.Length < 2 || (text[0] != '{' && text[0] != '[')) return false;
            try
            {
                using var doc = JsonDocument.Parse(text);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        static string Language(string text)
        {
            VerifyLanguageGate();
            if (!AnyLanguageRe().IsMatch(text)) return null;
            for (int i = 0; i < LanguageRules.Length; i++)
                if (LanguageRules[i].Test(text)) return LanguageRules[i].Tag;
            return null;
        }

        static List<string> Add(List<string> tags, string tag)
        {
            (tags ??= new List<string>(4)).Add(tag);
            return tags;
        }

        static string[] Result(List<string> tags) => tags == null ? Array.Empty<string>() : tags.ToArray();
    }
}
