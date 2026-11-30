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
        /// Above this many chars the copy is stored as plain UnicodeText only: no RTF/HTML read
        /// and no format snapshot. Excel renders each extra format on its own UI thread the moment
        /// we ask for it (measured 237ms even for a small range after OLE plumbing was dropped),
        /// so a 50k-row range would hitch Excel for seconds. TSV text still pastes back as a grid.
        /// </summary>
        public const int TextOnlyChars = 200_000;

        /// <summary>The toast never parses the whole body: TextGrid.ParseRows allocates per cell.</summary>
        public const int ToastSampleChars = 20_000;

        /// <summary>Power Query style: the UI never renders the whole body, only the head.</summary>
        public const int PreviewRows = 500;

        /// <summary>Grid preview shows at most this many source lines; the rest is a summary.</summary>
        public const int ToastSampleLines = 50;

        /// <summary>UTF-16 bytes are ~2x chars: cheap pre-Trim check without a GetByteCount scan.</summary>
        public static bool IsTooLarge(string text, long maxTextBytes) =>
            text != null && (long)text.Length * 2 > maxTextBytes;

        /// <summary>Native CF_UNICODETEXT size (UTF-16 bytes incl. NUL) without copying the string.</summary>
        public static bool IsTooLargePeek(long peekUtf16Bytes, long maxTextBytes) =>
            peekUtf16Bytes >= 0 && peekUtf16Bytes > maxTextBytes;

        /// <summary>
        /// Excel pre-render estimate: ~20 UTF-16 bytes per cell (10 chars average). A selection far
        /// past the text budget is refused WITHOUT reading the clipboard, because even asking for the
        /// byte size forces Excel to render the delayed formats on its UI thread (10-15 s freeze on a
        /// multi-million-cell range). Division form: never overflows, even on a whole-sheet selection.
        /// </summary>
        public const long ExcelBytesPerCellEstimate = 20;

        public static bool IsExcelSelectionTooLarge(long cells, long maxTextBytes) =>
            cells > 0 && cells > maxTextBytes / ExcelBytesPerCellEstimate;

        public static bool IsTextOnly(string text) =>
            text != null && text.Length > TextOnlyChars;

        public static bool IsToastLarge(string text) =>
            text != null && text.Length > ToastSampleChars;

        /// <summary>First lines/chars for toast + grid detection: no per-cell allocation past the cap.</summary>
        public static string SampleForToast(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= ToastSampleChars) return text;
            int lines = 0, cut = text.Length;
            int max = System.Math.Min(text.Length, ToastSampleChars + 500);
            for (int i = 0; i < max; i++)
            {
                if (text[i] == '\n')
                {
                    if (++lines >= ToastSampleLines) { cut = i + 1; break; }
                }
            }
            if (cut > ToastSampleChars)
            {
                cut = ToastSampleChars;
                int nl = text.LastIndexOf('\n', cut);
                if (nl > ToastSampleChars / 2) cut = nl + 1; // end on a row, never mid-cell
            }
            return text.Substring(0, cut);
        }

        /// <summary>Cheap shape for the "N rows x M columns" summary: one O(n) char scan, no splits.</summary>
        public static (int rows, int cols) Shape(string text)
        {
            if (string.IsNullOrEmpty(text)) return (0, 0);
            int rows = 1, cols = 1, firstTabs = 0;
            bool firstLine = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n') { rows++; firstLine = false; }
                else if (c == '\t' && firstLine) firstTabs++;
            }
            // A trailing newline does not start a new row.
            if (text[text.Length - 1] == '\n') rows--;
            cols = firstTabs > 0 ? firstTabs + 1 : 1;
            return (rows, cols);
        }

        /// <summary>
        /// Power Query head: the first maxRows physical lines, ending on a row boundary.
        /// Stops at the maxRows-th newline instead of scanning the whole 50k-row body, so opening
        /// the editor costs the head only. The full body stays in the DB for paste/export/Open.
        /// </summary>
        public static string TakeTopRows(string text, int maxRows)
        {
            if (string.IsNullOrEmpty(text) || maxRows <= 0) return string.Empty;
            int lines = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' && ++lines >= maxRows)
                    return text.Substring(0, i + 1);
            }
            return text;
        }
    }
}
