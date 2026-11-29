using System;
using System.Collections.Generic;
using System.Text;

namespace Clip.Core
{
    /// <summary>
    /// Renders a tabular clipboard payload (Excel's CF_UNICODETEXT: cells joined by TAB, rows by CRLF)
    /// as a fixed-width text grid, so a notification can show the cells the user actually copied.
    ///
    /// Why this exists at all: a WPF TextBlock reaches a tab through fixed 48 px tab stops that have no
    /// relationship to the sheet's columns. Measured on the owner's own capture 51, the header row landed
    /// its columns at x = 48 / 96 / 192 while every data row landed at 48 / 144 / 240 — one stop out —
    /// and a cell wider than one stop shifted the whole rest of its row. Padding each column to its own
    /// width in a monospace face is the only way plain text can line values up under their headers.
    ///
    /// Faithfulness rules this type keeps (it may only change PRESENTATION, never content):
    ///  - Rows are split on CRLF (or a lone CR/LF), ONE tab is ONE cell: empty cells are real cells, and a
    ///    blank cell keeps its column. Nothing is TrimEnd'ed, so a trailing empty cell cannot vanish.
    ///  - A cell that carries its own line break (Excel quotes such cells) stays ONE cell: its extra lines
    ///    are laid out inside that column and the row grows, instead of becoming a new row.
    ///  - Long rows are capped to the toast's line budget by dropping whole rows, never by cutting a row
    ///    mid-way (which used to drop every cell after the cut).
    ///  - Widths are measured in code points and East-Asian wide clusters count two cells, so a CJK or
    ///    emoji cell does not skew the columns that follow it.
    /// </summary>
    public static class TextGrid
    {
        /// <summary>Blank columns used to separate two cells (a monospace space is one cell wide).</summary>
        const string Gap = "  ";

        /// <summary>
        /// True when this payload is a grid of cells rather than prose that happens to hold a tab.
        ///
        /// Two tests, both on the payload's own shape:
        ///  - two or more rows, so a single tabbed sentence is not mistaken for a table;
        ///  - at least one row holds two or more NON-EMPTY cells. A sheet always has such a row; pure
        ///    tab indentation (a tab, then one word, on every line) never does, which is what keeps an
        ///    indented code snippet as text.
        ///
        /// Raggedness is deliberately NOT a test: <see cref="FormatRows"/> pads a short row to the widest
        /// column count, and an uneven selection is still a grid. Cells are counted through
        /// <see cref="ParseRows"/>, not by splitting the raw text on newlines, because Excel quotes a cell
        /// that holds a line break and a raw split would see that one cell as two rows.
        ///
        /// This mirrors UI\web\src\tsvTable.ts isTableText, so the toast, the list rows and the editor all
        /// agree on what counts as a table.
        /// </summary>
        public static bool IsTabular(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\t') < 0) return false;
            var rows = ParseRows(text);
            if (rows.Count < 2) return false;
            foreach (var row in rows)
            {
                int filled = 0;
                foreach (string cell in row) if (cell.Length > 0) filled++;
                if (filled >= 2) return true;
            }
            return false;
        }

        /// <summary>
        /// The grid body as toast lines: at most <paramref name="maxLines"/> lines, whole rows only.
        /// Returns null when the payload is not tabular, so the caller keeps its existing text path.
        /// </summary>
        public static string Format(string text, int maxLines)
        {
            if (!IsTabular(text)) return null;
            return FormatRows(ParseRows(text), maxLines);
        }

        /// <summary>
        /// The payload's rows of cells. <see cref="ClipExport.ParseRows"/> already carries Excel's quoting rule
        /// (a cell is quoted only when it holds a tab or a line break, so a cell with its own line break stays
        /// ONE cell); reusing it keeps this renderer and CSV export reading the payload identically.
        /// </summary>
        internal static List<List<string>> ParseRows(string text) => ClipExport.ParseRows(text);

        /// <summary>
        /// The rendered grid. Each row is padded per column to the widest line that column holds, in the
        /// whole payload, so every row shares one set of column starts. Rows past the budget are dropped
        /// whole; the last kept row is not cut.
        /// </summary>
        internal static string FormatRows(List<List<string>> rows, int maxLines)
        {
            if (rows.Count == 0) return string.Empty;

            // A cell may itself hold line breaks; count the columns from the whole payload first.
            int columns = 0;
            foreach (var row in rows) if (row.Count > columns) columns = row.Count;

            var widths = new int[columns];
            foreach (var row in rows)
            {
                for (int c = 0; c < columns; c++)
                {
                    // A cell that holds its own line break contributes each of its lines to its column.
                    string value = c < row.Count ? row[c] : string.Empty;
                    foreach (string line in value.Split('\n'))
                    {
                        int width = WidthOf(line);
                        if (width > widths[c]) widths[c] = width;
                    }
                }
            }

            var body = new StringBuilder();
            int lines = 0;
            int cap = maxLines <= 0 ? int.MaxValue : maxLines;
            foreach (var row in rows)
            {
                var rowLines = RenderRow(row, columns, widths);
                // Whole rows only: a row that would cross the budget is dropped instead of cut, because
                // cutting it would omit the cells on its remaining lines. The first row is always kept
                // whole, so a tall cell can never leave the toast empty.
                if (lines > 0 && lines + rowLines.Count > cap) break;
                foreach (var line in rowLines)
                {
                    if (body.Length > 0) body.Append('\n');
                    body.Append(line);
                    lines++;
                }
            }
            return body.ToString();
        }

        /// <summary>
        /// One logical row laid out as its visual lines: a cell holding several lines makes the row tall,
        /// and the other cells stay in their own columns on the first of those lines.
        /// </summary>
        static List<string> RenderRow(List<string> row, int columns, int[] widths)
        {
            var cellLines = new List<string[]>(columns);
            int height = 1;
            for (int c = 0; c < columns; c++)
            {
                string value = c < row.Count ? row[c] : string.Empty;
                string[] parts = value.Split('\n');
                cellLines.Add(parts);
                if (parts.Length > height) height = parts.Length;
            }

            var lines = new List<string>(height);
            for (int line = 0; line < height; line++)
            {
                var sb = new StringBuilder();
                for (int c = 0; c < columns; c++)
                {
                    string[] parts = cellLines[c];
                    string value = line < parts.Length ? parts[line] : string.Empty;
                    if (c > 0) sb.Append(Gap);
                    // The last column is never padded: its own trailing width carries no alignment.
                    sb.Append(c == columns - 1 ? value : PadTo(value, widths[c]));
                }
                lines.Add(sb.ToString());
            }
            return lines;
        }

        /// <summary>Pads with spaces until the value occupies <paramref name="cells"/> terminal cells.</summary>
        static string PadTo(string value, int cells)
        {
            int have = WidthOf(value);
            if (have >= cells) return value;
            return value + new string(' ', cells - have);
        }

        /// <summary>
        /// Terminal-cell width of one string: an East-Asian wide cluster (CJK, a full-width form) is two
        /// cells, a combining mark adds nothing, everything else one. Surrogate pairs count once. This is
        /// only used for padding, so an approximation for exotic scripts cannot corrupt any cell's text.
        /// </summary>
        internal static int WidthOf(string value)
        {
            int width = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsLowSurrogate(c)) continue;   // already counted with its high half
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    width += 2;                          // an emoji cluster is a double-cell glyph
                    i++;
                    continue;
                }
                if (IsCombining(c)) continue;            // a diacritic rides its base character
                width += IsWide(c) ? 2 : 1;
            }
            return width;
        }

        static bool IsCombining(char c) =>
            (c >= '\u0300' && c <= '\u036F') ||   // combining diacritical marks
            (c >= '\u1AB0' && c <= '\u1AFF') ||
            (c >= '\u1DC0' && c <= '\u1DFF') ||
            (c >= '\u20D0' && c <= '\u20FF') ||
            (c >= '\uFE20' && c <= '\uFE2F');

        /// <summary>East-Asian Wide/Fullwidth ranges (Unicode EastAsianWidth W/F), the ones a sheet holds.</summary>
        static bool IsWide(char c) =>
            (c >= '\u1100' && c <= '\u115F') ||   // Hangul Jamo initial
            (c >= '\u2E80' && c <= '\u303E') ||   // CJK radicals, punctuation, Hiragana, Katakana
            (c >= '\u3041' && c <= '\u33FF') ||
            (c >= '\u3400' && c <= '\u4DBF') ||   // CJK Unified Ideographs Extension A
            (c >= '\u4E00' && c <= '\u9FFF') ||   // CJK Unified Ideographs
            (c >= '\uA000' && c <= '\uA4CF') ||   // Yi
            (c >= '\uAC00' && c <= '\uD7A3') ||   // Hangul syllables
            (c >= '\uF900' && c <= '\uFAFF') ||   // CJK Compatibility Ideographs
            (c >= '\uFE30' && c <= '\uFE4F') ||   // CJK Compatibility Forms
            (c >= '\uFF00' && c <= '\uFF60') ||   // Fullwidth forms
            (c >= '\uFFE0' && c <= '\uFFE6');
    }
}
