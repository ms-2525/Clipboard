using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Clip.Interop;

namespace Clip.Core
{
    /// <summary>What a stored clip can be saved as. Decided once from kind + the format names it carries.</summary>
    public enum ClipExportKind
    {
        Text,
        Spreadsheet,
        Image,
        Files
    }

    /// <summary>
    /// One export decision: the extension to offer, the exact bytes to write, or the sentence explaining why
    /// this clip cannot be saved. The host owns the dialog and the path; this object is pure data.
    /// </summary>
    public sealed class ClipExportResult
    {
        public ClipExportKind Kind { get; init; }
        /// <summary>Lower-case extension including the dot: ".txt", ".md", ".csv" or ".png". Null on error.</summary>
        public string Extension { get; init; }
        /// <summary>Null only when <see cref="Error"/> is set.</summary>
        public byte[] Bytes { get; init; }
        /// <summary>Null on success. A file list is the expected non-error case that still has nothing to save.</summary>
        public string Error { get; init; }
        public bool Ok => Error == null;
    }

    /// <summary>
    /// Converts one clip to the bytes "Export" writes. Frozen rules (STEP-PLAN export, 25/11/2026):
    /// text is UTF-8 without a BOM; markdown is the same bytes except a TSV grid or rich HTML
    /// becomes a pipe table; a spreadsheet exports as CSV from the
    /// clipboard's tab-separated text, UTF-8 WITH a BOM and never a "sep=" line; an image is the stored PNG
    /// untouched; a file list has nothing to save. No IO here except <see cref="Write"/>.
    /// </summary>
    public static class ClipExport
    {
        /// <summary>
        /// Cap on the offered name's stem. MAX_PATH is 260 including the folder the user picked, so 80 leaves
        /// well over 100 characters of headroom and stays under the 255-character NTFS name limit.
        /// </summary>
        public const int MaxStem = 80;

        static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        // Text is UTF-8 WITHOUT a BOM (frozen for this step); the CSV encoder below prepends EF BB BF.
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };
        static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        // ---- kind ----------------------------------------------------------------------------

        /// <summary>
        /// Files first (a dropped list also carries text), then a real image, then a spreadsheet proven by its
        /// native formats, else text. <paramref name="formats"/> is the row's format-name list; when null the
        /// item's own tuples are used, so a harness can pass a bare ClipboardItem.
        /// </summary>
        public static ClipExportKind KindOf(ClipboardItem item, IReadOnlyList<string> formats)
        {
            bool fileDrop = false, spreadsheet = false;
            if (formats != null)
            {
                for (int i = 0; i < formats.Count; i++) ScanFormat(formats[i], ref fileDrop, ref spreadsheet);
            }
            else if (item?.Formats != null)
            {
                foreach (var format in item.Formats) ScanFormat(format.Item1, ref fileDrop, ref spreadsheet);
            }

            if (fileDrop || string.Equals(item?.Kind, "files", StringComparison.OrdinalIgnoreCase)) return ClipExportKind.Files;
            if (string.Equals(item?.Kind, "image", StringComparison.OrdinalIgnoreCase) ||
                (item?.Image != null && item.Image.Length > 0)) return ClipExportKind.Image;
            // An edited grid outlives its Biff blobs (dropped on save as stale): the kind carries it.
            if (string.Equals(item?.Kind, "sheet", StringComparison.OrdinalIgnoreCase)) return ClipExportKind.Spreadsheet;
            return spreadsheet ? ClipExportKind.Spreadsheet : ClipExportKind.Text;
        }

        // One home for format-name scanning: ClipTags classification shares this too.
        internal static void ScanFormat(string name, ref bool fileDrop, ref bool spreadsheet)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (name.Equals("FileDrop", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("CF_HDROP", StringComparison.OrdinalIgnoreCase))
                fileDrop = true;
            else if (name.Equals("Biff12", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("Biff8", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("Biff5", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("XML Spreadsheet", StringComparison.OrdinalIgnoreCase))
                spreadsheet = true;
        }

        // ---- bytes ---------------------------------------------------------------------------

        /// <summary>
        /// The bytes for <paramref name="format"/>: "auto" picks the kind's one natural extension, or a concrete
        /// "txt"/"md"/"csv"/"png" (a leading dot and any case are accepted). A request that contradicts the
        /// kind is refused here, before the dialog or the file system is touched.
        /// </summary>
        public static ClipExportResult Prepare(ClipboardItem item, IReadOnlyList<string> formats, string format)
        {
            var kind = KindOf(item, formats);
            string requested = (format ?? "auto").Trim().TrimStart('.').ToLowerInvariant();
            if (requested != "auto" && requested != "txt" && requested != "md" &&
                requested != "csv" && requested != "png")
                return Fail(kind, "Clip cannot export \u201c" + format + "\u201d files. Use .txt, .md, .csv or .png.");

            switch (kind)
            {
                case ClipExportKind.Files:
                    return Fail(kind, "This clip is a list of files, not a document: there is nothing to save.");

                case ClipExportKind.Image:
                    if (requested != "auto" && requested != "png")
                        return Fail(kind, "This clip is an image; save it as .png.");
                    if (item?.Image == null || item.Image.Length == 0)
                        return Fail(kind, "This image is no longer stored.");
                    if (!IsPng(item.Image))
                        return Fail(kind, "The stored image is not a PNG file.");
                    return Ok(kind, ".png", item.Image);

                case ClipExportKind.Spreadsheet:
                    if (requested != "auto" && requested != "csv")
                        return Fail(kind, "This spreadsheet clip saves as .csv.");
                    if (string.IsNullOrEmpty(item?.Text))
                        return Fail(kind, "This spreadsheet clip has no copied cell text to save.");
                    return Ok(kind, ".csv", CsvBytes(item.Text));

                default:
                    if (requested == "png")
                        return Fail(kind, "This clip is text; save it as .txt or .md.");
                    if (requested == "csv")
                    {
                        // A tabular text clip (a Google Sheets copy, or an Excel range over the
                        // text-only size) has no Biff format to prove it, but its TSV body is the
                        // same grid the list renders. "auto" stays .txt on purpose; only an
                        // explicit csv request takes this path. IsTabular is one linear pass
                        // that allocates per cell, so Prepare parses at most twice (check + encode).
                        if (!TextGrid.IsTabular(item?.Text))
                            return Fail(kind, "This clip is text; save it as .txt or .md.");
                        return Ok(kind, ".csv", CsvBytes(item.Text));
                    }
                    string ext = requested == "md" ? ".md" : ".txt";
                    if (requested == "md")
                    {
                        // A rich clip keeps its structure in .md; a TSV grid becomes a pipe table;
                        // other plain text falls through unchanged.
                        string markdown = RichMarkdown(item);
                        if (markdown != null) return Ok(kind, ext, Utf8.GetBytes(markdown));
                    }
                    if (string.IsNullOrEmpty(item?.Text))
                        return Fail(kind, "This clip has no text to save.");
                    // .txt is always the stored text, exactly as copied.
                    return Ok(kind, ext, Utf8.GetBytes(item.Text));
            }
        }

        static ClipExportResult Ok(ClipExportKind kind, string extension, byte[] bytes) =>
            new ClipExportResult { Kind = kind, Extension = extension, Bytes = bytes };

        static ClipExportResult Fail(ClipExportKind kind, string error) =>
            new ClipExportResult { Kind = kind, Error = error };

        /// <summary>Rich HTML as Markdown for ".md" exports; a table fragment keeps its HTML
        /// formatting, otherwise a TSV grid beats prose paragraphs (a grid whose HTML lost its
        /// &lt;table&gt; would otherwise save as a vertical list); null when neither exists.</summary>
        static string RichMarkdown(ClipboardItem item)
        {
            string htmlMd = ConvertHtmlMarkdown(item?.Html);
            string tsvMd = TsvToMarkdown(item?.Text);
            // Table HTML keeps bold/spans; a grid without a table tag is more faithful as a pipe table.
            if (TryOpenHtmlFragment(item?.Html) != null)
                return !string.IsNullOrWhiteSpace(htmlMd) ? htmlMd : tsvMd;
            return tsvMd ?? htmlMd;
        }

        /// <summary>Open-in-app Markdown: a table fragment converts, else the TSV pipe table wins over
        /// prose paragraphs; spreadsheets never take this path (tables open as .html, the rest as
        /// .csv for Excel). Null when another path owns it.</summary>
        internal static string TryOpenMarkdown(string html, string text, IReadOnlyList<string> formats, string kind)
        {
            if (KindOf(new ClipboardItem { Kind = kind }, formats) == ClipExportKind.Spreadsheet) return null;
            string htmlMd = ConvertHtmlMarkdown(html);
            string tsvMd = TsvToMarkdown(text);
            if (TryOpenHtmlFragment(html) != null)
                return !string.IsNullOrWhiteSpace(htmlMd) ? htmlMd : tsvMd;
            return tsvMd ?? htmlMd;
        }

        /// <summary>Open-in-app decision for EVERY kind, in one testable place (Host only writes the bytes).
        /// Table → styled .html (browser fidelity); spreadsheet without a table → .csv so the grid
        /// survives (never a vertical .md/.html list); prose rich → .md; RTF-only → .rtf; a leftover
        /// non-table fragment → plain .html so nothing is lost; otherwise the exact Save-as auto
        /// bytes (.txt / .csv / .png), so refusals (files, empty, wrong kind) match Save exactly.</summary>
        internal static ClipExportResult ResolveOpen(ClipboardItem item, IReadOnlyList<string> formats)
        {
            string table = TryOpenHtmlFragment(item?.Html);
            if (table != null) return Ok(KindOf(item, formats), ".html", Utf8.GetBytes(WrapHtml(table)));
            // A grid whose HTML lost its table must open as .csv, not as a vertical div list.
            if (KindOf(item, formats) == ClipExportKind.Spreadsheet) return Prepare(item, formats, "auto");
            string md = TryOpenMarkdown(item?.Html, item?.Text, formats, item?.Kind);
            if (md != null) return Ok(KindOf(item, formats), ".md", Utf8.GetBytes(md));
            if (!string.IsNullOrEmpty(item?.Rtf)) return Ok(KindOf(item, formats), ".rtf", Utf8.GetBytes(item.Rtf));
            // Re-extracted (not reused) on purpose: the helpers above swallow hostile offsets as
            // null, but here even a hostile fragment must survive visibly rather than vanish.
            string fragment = null;
            try { fragment = HtmlFragment.Extract(item?.Html ?? ""); }
            catch { fragment = null; }
            if (!string.IsNullOrEmpty(fragment)) return Ok(KindOf(item, formats), ".html", Utf8.GetBytes(WrapHtml(fragment)));
            return Prepare(item, formats, "auto");
        }

        /// <summary>Temp-file HTML shell: the fragment plus the minimum CSS for a readable grid.</summary>
        internal static string WrapHtml(string fragment) =>
            "<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n"
            // Copied HTML is untrusted: no script-src means a <script> in the fragment never runs in the browser.
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data: https:\">\n<title>" + ProductStem + "</title>\n"
            + "<style>body{font-family:sans-serif}table{border-collapse:collapse}td,th{border:1px solid #999;padding:4px 8px;vertical-align:top}</style>\n"
            + "</head>\n<body>\n" + fragment + "\n</body>\n</html>";

        /// <summary>Open-in-app HTML: the extracted fragment when it carries a real table, else null.
        /// Grid data opens in the browser exactly as the editor renders it; Markdown pipe tables
        /// are fragile for wide $-prefixed sheets (viewer math/mark modes, no wrapping), so tables
        /// never go through .md. Prose rich text still uses <see cref="TryOpenMarkdown"/>.</summary>
        internal static string TryOpenHtmlFragment(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            string fragment;
            try { fragment = HtmlFragment.Extract(html); }
            catch { return null; } // sloppy producer offsets: the .md/auto path below still opens
            if (string.IsNullOrWhiteSpace(fragment)) return null;
            return fragment.IndexOf("<table", System.StringComparison.OrdinalIgnoreCase) >= 0 ? fragment : null;
        }

        static string ConvertHtmlMarkdown(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            string fragment;
            try { fragment = HtmlFragment.Extract(html); }
            catch { return null; } // sloppy producer offsets: the caller falls through
            if (string.IsNullOrEmpty(fragment)) return null;
            string markdown = null;
            try { markdown = HtmlToMarkdown.Convert(fragment); }
            catch { markdown = null; } // a hostile fragment must not break the save
            return string.IsNullOrWhiteSpace(markdown) ? null : markdown;
        }

        /// <summary>Tab-separated text as a Markdown pipe table; null when it is not a grid.</summary>
        internal static string TsvToMarkdown(string tsv)
        {
            if (string.IsNullOrEmpty(tsv) || tsv.IndexOf('\t') < 0) return null;
            var rows = ParseRows(tsv);
            if (rows.Count < 2) return null;
            bool grid = false;
            int cols = 1;
            foreach (var row in rows)
            {
                if (row.Count > cols) cols = row.Count;
                int filled = 0;
                foreach (string cell in row) if (cell.Length > 0) filled++;
                if (filled >= 2) grid = true;
            }
            if (!grid || cols == 0) return null;
            var sb = new StringBuilder(tsv.Length + 32);
            for (int i = 0; i < rows.Count; i++)
            {
                sb.Append("| ");
                for (int c = 0; c < cols; c++)
                {
                    if (c > 0) sb.Append(" | ");
                    sb.Append(c < rows[i].Count ? MarkdownCell(rows[i][c]) : "");
                }
                sb.Append(" |\n");
                if (i == 0)
                {
                    sb.Append("| ");
                    for (int c = 0; c < cols; c++)
                    {
                        if (c > 0) sb.Append(" | ");
                        sb.Append("---");
                    }
                    sb.Append(" |\n");
                }
            }
            return sb.ToString();
        }

        static string MarkdownCell(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool space = true; // trims the edges the same way it collapses the middle
            foreach (char c in s)
            {
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f') { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(c == '|' ? "\\|" : c.ToString());
            }
            return sb.ToString();
        }

        static bool IsPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < PngSignature.Length) return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (bytes[i] != PngSignature[i]) return false;
            return true;
        }

        // ---- file name -----------------------------------------------------------------------

        /// <summary>
        /// The name the Save dialog offers: first line of the text, every character Windows rejects (and every
        /// control) turned into a space, surrounding spaces/dots trimmed, capped at <see cref="MaxStem"/>
        /// characters on a code-point boundary, reserved device names prefixed "_", and the fixed extension for
        /// the kind appended. Empty, whitespace-only and image clips fall back to "<product> yyyy-MM-dd HH-mm".
        /// </summary>
        public static string SuggestedName(string text, string extension, DateTime capturedAt)
        {
            if (!string.IsNullOrEmpty(extension) && extension[0] != '.') extension = "." + extension;
            string stem = Clean(FirstLine(text));
            if (stem.Length == 0)
                stem = ProductStem + " " + capturedAt.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
            return stem + extension;
        }

        /// <summary>Assembly name, like the data folder: one rename hook, never a product literal.</summary>
        internal static string ProductStem => Assembly.GetEntryAssembly()?.GetName().Name ?? "Clip";

        static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            int start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
            int end = start;
            while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
            return text.Substring(start, end - start);
        }

        static string Clean(string line)
        {
            if (string.IsNullOrEmpty(line)) return string.Empty;

            var sb = new StringBuilder(line.Length);
            foreach (char c in line)
            {
                // One space per bad character keeps the words apart: "a/b" -> "a b", not "ab".
                if (char.IsControl(c) || Array.IndexOf(InvalidNameChars, c) >= 0)
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                    continue;
                }
                sb.Append(c);
            }

            string s = sb.ToString().Trim().Trim('.', ' ');

            // The cap is on code points, so a surrogate pair (an emoji) is dropped whole, never halved.
            if (s.Length > MaxStem)
            {
                int cut = MaxStem;
                if (char.IsHighSurrogate(s[cut - 1])) cut--;
                s = s.Substring(0, cut).TrimEnd('.', ' ');
            }

            if (s.Length == 0) return string.Empty;

            // Windows reserves a device name with ANY extension: "CON.txt" is still CON.
            int dot = s.IndexOf('.');
            string stem = dot < 0 ? s : s.Substring(0, dot);
            if (ReservedNames.Contains(stem.TrimEnd(' '))) s = "_" + s;
            return s;
        }

        // ---- write ---------------------------------------------------------------------------

        /// <summary>
        /// Writes the chosen path. The caller must already hold the user's confirmation (Save dialog returned
        /// true, overwrite prompt answered) — this method never asks and never picks a path itself.
        /// </summary>
        public static void Write(string path, byte[] bytes)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A save path is required.");
            if (bytes == null) throw new ArgumentException("There is nothing to write.");
            File.WriteAllBytes(path, bytes);
        }

        // ---- spreadsheet TSV -> CSV ----------------------------------------------------------

        /// <summary>Clipboard TSV -> RFC 4180 CSV with a UTF-8 BOM. Never writes a "sep=" line (it defeats the BOM in Excel).</summary>
        static byte[] CsvBytes(string tsv)
        {
            string csv = TsvToCsv(tsv, CsvDelimiter());
            byte[] body = Utf8.GetBytes(csv);
            var bytes = new byte[Bom.Length + body.Length];
            Buffer.BlockCopy(Bom, 0, bytes, 0, Bom.Length);
            Buffer.BlockCopy(body, 0, bytes, Bom.Length, body.Length);
            return bytes;
        }

        /// <summary>
        /// The field separator the user's Excel expects: Windows' regional list separator, so
        /// de-DE/fr-FR Excel reads ';' instead of putting the whole row in column A. Trimmed;
        /// anything that is not one usable character (empty, multi-character, quote, line break,
        /// whitespace) falls back to ','. Read per call so a changed locale is honoured.
        /// </summary>
        static char CsvDelimiter()
        {
            string separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator?.Trim();
            if (string.IsNullOrEmpty(separator) || separator.Length != 1) return ',';
            char c = separator[0];
            return c == '"' || c == '\r' || c == '\n' || char.IsWhiteSpace(c) ? ',' : c;
        }

        static string TsvToCsv(string tsv, char delimiter)
        {
            if (string.IsNullOrEmpty(tsv)) return string.Empty;
            var rows = ParseRows(tsv);
            var sb = new StringBuilder(tsv.Length + 32);
            foreach (var row in rows)
            {
                for (int i = 0; i < row.Count; i++)
                {
                    if (i > 0) sb.Append(delimiter);
                    AppendField(sb, row[i], delimiter);
                }
                sb.Append("\r\n"); // every record, including the last; trailing empty cells stay
            }
            return sb.ToString();
        }

        /// <summary>
        /// RFC 4180 quoting: the delimiter, quote, CR, LF and TAB are quoted (a tab would otherwise be
        /// mistaken for the TSV separator), and the quotes are doubled. Edge spaces are quoted too so a
        /// reader that trims unquoted fields cannot silently drop the padding. A decimal comma is
        /// therefore unquoted in a ';' locale, which is what lets Excel read it as a number.
        /// </summary>
        static void AppendField(StringBuilder sb, string field, char delimiter)
        {
            bool quote = field.Length > 0 && (field[0] == ' ' || field[field.Length - 1] == ' ');
            if (!quote)
            {
                for (int i = 0; i < field.Length; i++)
                {
                    char c = field[i];
                    if (c == delimiter || c == '"' || c == '\r' || c == '\n' || c == '\t') { quote = true; break; }
                }
            }
            if (!quote) { sb.Append(field); return; }

            sb.Append('"');
            for (int i = 0; i < field.Length; i++)
            {
                if (field[i] == '"') sb.Append('"');
                sb.Append(field[i]);
            }
            sb.Append('"');
        }

        /// <summary>
        /// True when the quote at <paramref name="open"/> opens a quoted field. Excel only quotes a field that
        /// contains a tab or a line break (an in-cell break is a bare LF), so the FIRST unescaped quote must close
        /// it and be followed by a tab, line break or the end. A span holding both a tab and a CR crosses a row
        /// end, so the opener was literal data (two ditto-mark cells); stopping there keeps the scan O(row).
        /// </summary>
        internal static bool HasClosingQuote(string s, int open) => ClosingQuoteIndex(s, open) >= 0;

        /// <summary>
        /// Index of the closing quote for the quote at <paramref name="open"/>, or -1 when that quote is literal
        /// data (the same rule as <see cref="HasClosingQuote"/>). Lets allocation-free callers skip a quoted cell
        /// without building its text.
        /// </summary>
        internal static int ClosingQuoteIndex(string s, int open)
        {
            bool quotedContent = false, tab = false, cr = false;
            for (int i = open + 1; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\t') tab = true;
                if (c == '\r') cr = true;
                if (tab && cr) return -1;
                if (c == '\t' || c == '\r' || c == '\n') quotedContent = true;
                if (c != '"') continue;
                if (i + 1 < s.Length && s[i + 1] == '"') { i++; continue; }
                return quotedContent && (i + 1 == s.Length || s[i + 1] == '\t' || s[i + 1] == '\r' || s[i + 1] == '\n')
                    ? i : -1;
            }
            return -1;
        }

        /// <summary>
        /// Clipboard TSV -> rows of cells. Quoting is Excel's own: a cell is quoted only when it holds a tab or
        /// a line break, so a cell with its own line break stays ONE cell (a leading quote without one is
        /// literal data). Shared with <see cref="TextGrid"/>, which renders the same payload as a toast grid.
        /// </summary>
        internal static List<List<string>> ParseRows(string s)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            int i = 0;
            bool rowHasContent = false;

            while (i < s.Length)
            {
                char c = s[i];
                if (c == '"' && field.Length == 0 && HasClosingQuote(s, i))
                {
                    // Quoted field: consumes to the closing quote; "" is a literal quote.
                    i++;
                    while (i < s.Length)
                    {
                        if (s[i] == '"')
                        {
                            if (i + 1 < s.Length && s[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                            i++; // closing quote
                            break;
                        }
                        field.Append(s[i]);
                        i++;
                    }
                    rowHasContent = true;
                    continue;
                }

                if (c == '\t')
                {
                    row.Add(field.ToString());
                    field.Clear();
                    rowHasContent = true;
                    i++;
                    continue;
                }

                if (c == '\r' || c == '\n')
                {
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = new List<string>();
                    rowHasContent = false;
                    i += (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') ? 2 : 1;
                    continue;
                }

                field.Append(c);
                rowHasContent = true;
                i++;
            }

            // A single trailing line break ends the last row; it does not add an empty one.
            if (rowHasContent || field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows;
        }
    }
}
