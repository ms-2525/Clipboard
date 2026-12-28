using System.Collections.Generic;

namespace Clip.Core
{
    /// <summary>
    /// One home for the large-clip rules: a CA copying 50k-10L Excel rows must never freeze
    /// Excel or Clip. Two tiers: text-only (skip every expensive render) and too-large (skip
    /// storage entirely, the clipboard itself still holds the data for a direct paste).
    /// Pure functions so a scratch harness can assert them without a live clipboard.
    /// </summary>
    public static class LargeClipPolicy
    {
        /// <summary>
        /// Above this many chars the copy keeps only native spreadsheet formats (when present) and skips
        /// every rendered format: HTML/RTF/images make Excel render on its UI thread the moment we ask for
        /// them (measured 237ms even for a small range after OLE plumbing was dropped), so a 50k-row range
        /// would hitch Excel for seconds. Biff12 still pastes exact cells; otherwise TSV text pastes as a grid.
        /// </summary>
        public const int TextOnlyChars = 200_000;

        /// <summary>The toast never parses the whole body: TextGrid.ParseRows allocates per cell.</summary>
        public const int ToastSampleChars = 20_000;

        /// <summary>Power Query style: the UI never renders the whole body, only the head.</summary>
        public const int PreviewRows = 500;

        /// <summary>Row cap alone lets a 5M-char one-liner through whole; the head is char-capped too.</summary>
        public const int PreviewChars = TextOnlyChars;

        /// <summary>Grid preview shows at most this many source lines; the rest is a summary.</summary>
        public const int ToastSampleLines = 50;

        /// <summary>UTF-16 bytes are ~2x chars: cheap pre-Trim check without a GetByteCount scan.</summary>
        public static bool IsTooLarge(string text, long maxTextBytes) =>
            text != null && (long)text.Length * 2 > maxTextBytes;

        /// <summary>
        /// Conservative lower bound for the TSV text of one non-empty Excel cell: one UTF-16 code unit (2 bytes)
        /// plus its tab separator (2 bytes); CRLF is per row, not per cell. A selection past the text budget is
        /// refused WITHOUT reading the clipboard, because even asking for the byte size forces Excel to render
        /// the delayed formats on its UI thread (10-15 s freeze on a multi-million-cell range); a lower bound
        /// avoids refusing short-ID sheets. Division form: never overflows, even on a whole-sheet selection.
        /// </summary>
        public const long ExcelLowerBoundBytesPerCell = 4;

        /// <summary>
        /// Conservative area estimate for an Excel area, not a strict lower bound: it assumes an empty cell costs
        /// a 2-byte tab separator, but Excel trims trailing empty cells per row, so a sparse range can emit fewer
        /// bytes. Used only for the scan-cap area fallback, never for non-empty cell counts.
        /// </summary>
        public const long ExcelAreaLowerBoundBytesPerCell = 2;

        /// <summary>Counting non-empty cells above this area can freeze Excel, so the guard checks the O(1) area first.</summary>
        public const long ExcelGuardScanCapCells = 4_000_000;

        public static bool IsExcelSelectionTooLarge(long cells, long maxTextBytes) =>
            cells > 0 && cells > maxTextBytes / ExcelLowerBoundBytesPerCell;

        /// <summary>
        /// An area above the scan cap is never handed to CountA/Subtotal; it is refused only when the blank-inclusive
        /// area lower bound alone already exceeds the budget (large sparse formatted ranges within budget proceed normally).
        /// </summary>
        public static bool IsExcelAreaTooLarge(long areaCells, long maxTextBytes) =>
            areaCells > ExcelGuardScanCapCells && areaCells > maxTextBytes / ExcelAreaLowerBoundBytesPerCell;

        public static bool IsTextOnly(string text) =>
            text != null && text.Length > TextOnlyChars;

        public static string TextTooLargeWarning(long maxTextBytes) =>
            $"This copy was not saved: it is over the {(maxTextBytes / 1048576.0).ToString("0.#")} MB text limit. It is still on the clipboard, so Ctrl+V still pastes it.";

        /// <summary>User notice when only part of a copy was stored: names dropped formats, or explains a forced plain-text save.</summary>
        public static string PartialWarning(IReadOnlyList<string> dropped, bool plainLoss, long maxItemBytes)
        {
            if (dropped != null && dropped.Count > 0)
                return $"Part of this copy was not saved: formats {string.Join(", ", dropped)} did not fit the " +
                       $"{(maxItemBytes / 1048576.0).ToString("0.#")} MB budget, so pasting it may lose formatting.";
            return plainLoss
                ? "Part of this copy was not saved: it was too large for formatted capture, so only plain text was saved."
                : null;
        }

        public static bool IsToastLarge(string text) =>
            text != null && text.Length > ToastSampleChars;

        /// <summary>
        /// First lines/chars for toast + grid detection: no per-cell allocation past the cap.
        /// Line breaks count uniformly (\r, \n, \r\n), so a lone-CR body still samples 50 rows.
        /// </summary>
        public static string SampleForToast(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= ToastSampleChars) return text;
            int lines = 0, cut = text.Length;
            int max = System.Math.Min(text.Length, ToastSampleChars + 500);
            for (int i = 0; i < max; i++)
            {
                char c = text[i];
                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < max && text[i + 1] == '\n') i++;
                    if (++lines >= ToastSampleLines) { cut = i + 1; break; }
                }
            }
            if (cut > ToastSampleChars)
            {
                cut = ToastSampleChars;
                int nl = text.LastIndexOfAny(new char[] { '\r', '\n' }, cut);
                if (nl > ToastSampleChars / 2) cut = nl + 1; // end on a row, never mid-cell
                if (cut < text.Length && text[cut - 1] == '\r' && text[cut] == '\n') cut++; // keep CRLF whole
                if (cut < text.Length && cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--; // never halve an emoji
            }
            return text.Substring(0, cut);
        }

        /// <summary>
        /// Cheap shape for the "N rows x M columns" summary. A plain O(n) char scan is exact
        /// only when no cell is quoted; an Excel header cell with its own line break (Alt+Enter,
        /// e.g. "Additions 1st Half\n(upto 03/10)") is quoted, and its embedded newline is data,
        /// not a new row. Counting it naively inflated rows (18 logical rows showing as 20) and
        /// read columns from the first fragment only (5 instead of 8). Quoted payloads are walked
        /// with the same row/cell rules as the toast/export parser, without allocating per cell,
        /// so all three agree on what a row is.
        /// </summary>
        public static (int rows, int cols) Shape(string text)
        {
            if (string.IsNullOrEmpty(text)) return (0, 0);
            if (text.IndexOf('"') < 0)
            {
                // No quoted cells: still O(n) with no allocation, but the width is the WIDEST
                // line, not the first. Excel trims trailing empty cells per row, so the first
                // line is often shorter than the sheet (a title row, or empties Excel dropped);
                // reading only it undercounted 10 columns as 5.
                int lineCount = 1, tabsThisLine = 0, maxTabs = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (tabsThisLine > maxTabs) maxTabs = tabsThisLine;
                        tabsThisLine = 0;
                        lineCount++;
                        if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    }
                    else if (c == '\t') tabsThisLine++;
                }
                // A single trailing line break ends the last row; it does not start a new one.
                char last = text[text.Length - 1];
                if (last == '\n' || last == '\r') lineCount--;
                else if (tabsThisLine > maxTabs) maxTabs = tabsThisLine;
                return (lineCount, maxTabs > 0 ? maxTabs + 1 : 1);
            }
            // Quoted payloads (Excel cell line breaks, quoted CSV): the same row/cell rules as ParseRows, walked
            // without allocating a string per cell — a multi-MB table must be countable on the UI thread.
            int rowCount = 0, maxCols = 0, cells = 0;
            bool fieldEmpty = true, rowHasContent = false;
            for (int i = 0; i < text.Length;)
            {
                char c = text[i];
                if (c == '"' && fieldEmpty)
                {
                    int close = ClipExport.ClosingQuoteIndex(text, i);
                    if (close >= 0)
                    {
                        i = close + 1;
                        fieldEmpty = false;
                        rowHasContent = true;
                        continue;
                    }
                }
                if (c == '\t')
                {
                    cells++;
                    fieldEmpty = true;
                    rowHasContent = true;
                    i++;
                    continue;
                }
                if (c == '\r' || c == '\n')
                {
                    cells++;
                    if (cells > maxCols) maxCols = cells;
                    rowCount++;
                    cells = 0;
                    fieldEmpty = true;
                    rowHasContent = false;
                    i += (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') ? 2 : 1;
                    continue;
                }
                fieldEmpty = false;
                rowHasContent = true;
                i++;
            }
            // A single trailing line break ends the last row; it does not add an empty one.
            if (rowHasContent || !fieldEmpty || cells > 0)
            {
                cells++;
                if (cells > maxCols) maxCols = cells;
                rowCount++;
            }
            return (rowCount, maxCols == 0 ? 1 : maxCols);
        }

        /// <summary>
        /// Power Query head: the first maxRows LOGICAL rows, ending on a row boundary.
        /// The naive cut stopped at the maxRows-th physical newline, so a quoted header cell
        /// with its own line break split the preview mid-cell. Quoted payloads are scanned
        /// quote-aware instead, so the head never ends inside a cell. The full body stays in
        /// the DB for paste/export/Open — only the display is capped.
        /// Stops at the maxRows-th row instead of scanning the whole 50k-row body, so opening
        /// the editor costs the head only. Also capped at PreviewChars, cut between code points.
        /// </summary>
        public static string TakeTopRows(string text, int maxRows)
        {
            string head = HeadRows(text, maxRows);
            if (head.Length <= PreviewChars) return head;
            int cut = PreviewChars;
            if (char.IsHighSurrogate(head[cut - 1])) cut--; // never halve an emoji
            return head.Substring(0, cut);
        }

        private static string HeadRows(string text, int maxRows)
        {
            if (string.IsNullOrEmpty(text) || maxRows <= 0) return string.Empty;
            if (text.IndexOf('"') < 0)
            {
                int lines = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                        if (++lines >= maxRows)
                            return text.Substring(0, i + 1);
                    }
                }
                return text;
            }
            int found = 0, i2 = 0;
            bool atFieldStart = true;
            while (i2 < text.Length)
            {
                char c = text[i2];
                if (c == '"' && atFieldStart && ClipExport.HasClosingQuote(text, i2))
                {
                    i2++; // past the opening quote; the closer below ends the skip
                    while (i2 < text.Length)
                    {
                        if (text[i2] == '"')
                        {
                            if (i2 + 1 < text.Length && text[i2 + 1] == '"') { i2 += 2; continue; }
                            i2++; // closing quote
                            break;
                        }
                        i2++;
                    }
                    atFieldStart = false;
                    continue;
                }
                if (c == '\t') { atFieldStart = true; i2++; continue; }
                if (c == '\r' || c == '\n')
                {
                    int step = (c == '\r' && i2 + 1 < text.Length && text[i2 + 1] == '\n') ? 2 : 1;
                    i2 += step;
                    if (++found >= maxRows) return text.Substring(0, i2);
                    atFieldStart = true;
                    continue;
                }
                atFieldStart = false;
                i2++;
            }
            return text;
        }
    }
}
