using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Clip.Interop;

namespace Clip.StressDb
{
    /// <summary>
    /// Excel-style range copies with accounting values. The text is the TSV Excel puts on CF_UNICODETEXT;
    /// HTML / RTF / CSV mirror the same cells so a rich paste-back has real content to work with.
    /// </summary>
    internal static class Tables
    {
        static readonly string[] BaseHeaders =
        {
            "Date", "Voucher No", "Invoice No", "Party Name", "GSTIN", "HSN", "Qty", "Rate",
            "Taxable Value", "CGST", "SGST", "IGST", "Total", "Ledger", "Narration"
        };

        static readonly string[] Parties =
        {
            "Sharma Traders", "Gupta & Sons", "Mehta Exports Pvt Ltd", "Reliance Retail", "Patel Agencies",
            "Kumar Steel Works", "Iyer Associates", "Singh Logistics", "Desai Textiles", "Rao Pharma",
            "Bansal Enterprises", "Kapoor Hardware", "Nair Spices", "Joshi Electricals", "Verma Foods"
        };

        static readonly string[] Ledgers = { "Sales", "Purchase", "Freight", "Rent", "Salary", "Bank Charges", "Cash", "Debtors" };

        static readonly string[] StateCodes = { "07", "27", "29", "33", "24", "09", "19", "06" };

        public static string Header(int col) =>
            col < BaseHeaders.Length ? BaseHeaders[col] : BaseHeaders[col % BaseHeaders.Length] + " " + (col / BaseHeaders.Length + 1);

        /// <summary>One cell; the column decides its type, the seed keeps every copy distinct.</summary>
        static string Cell(Random r, int row, int col, int seed)
        {
            switch (col % BaseHeaders.Length)
            {
                case 0: return new DateTime(2025, 4, 1).AddDays((row + seed) % 365).ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
                case 1: return "JV/" + seed + "/" + (row + 1);
                case 2: return "INV-" + (2025000 + seed * 37 + row);
                case 3: return Parties[(row + col) % Parties.Length];
                case 4: return StateCodes[row % StateCodes.Length] + "AAB" + "CDEFGHJK"[row % 8] + (1000 + r.Next(9000)) + "Q1Z" + r.Next(10);
                case 5: return (8400 + r.Next(1500)).ToString(CultureInfo.InvariantCulture);
                case 6: return r.Next(1, 500).ToString(CultureInfo.InvariantCulture);
                case 13: return Ledgers[(row + seed) % Ledgers.Length];
                case 14: return "Being " + Ledgers[row % Ledgers.Length].ToLowerInvariant() + " for " + (row % 12 + 1) + "/25";
                default: return (r.Next(100, 9_999_999) / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The cell grid (header row first). Rows/cols are the copied range's shape.</summary>
        public static string[][] Grid(int rows, int cols, int seed)
        {
            var r = new Random(seed);
            var grid = new string[rows][];
            grid[0] = new string[cols];
            for (int c = 0; c < cols; c++) grid[0][c] = Header(c);
            for (int y = 1; y < rows; y++)
            {
                var line = new string[cols];
                for (int c = 0; c < cols; c++) line[c] = Cell(r, y, c, seed);
                grid[y] = line;
            }
            return grid;
        }

        /// <summary>Excel's CF_UNICODETEXT: tab-separated cells, CRLF after every row including the last.</summary>
        public static string Tsv(string[][] grid)
        {
            var sb = new StringBuilder(grid.Length * grid[0].Length * 10);
            foreach (var line in grid) sb.Append(string.Join('\t', line)).Append("\r\n");
            return sb.ToString();
        }

        public static string CfHtml(string[][] grid)
        {
            var sb = new StringBuilder(grid.Length * grid[0].Length * 24);
            sb.Append("<table border=0 cellpadding=0 cellspacing=0 style='border-collapse:collapse'>");
            for (int y = 0; y < grid.Length; y++)
            {
                sb.Append("<tr height=20 style='height:15.0pt'>");
                foreach (var cell in grid[y]) sb.Append(y == 0 ? "<td class=xl65>" : "<td>").Append(Escape(cell)).Append("</td>");
                sb.Append("</tr>");
            }
            sb.Append("</table>");
            return HtmlFragment.Wrap(sb.ToString());
        }

        public static string Rtf(string[][] grid)
        {
            int cols = grid[0].Length;
            var rowDef = new StringBuilder("\\trowd\\trgaph30");
            for (int c = 1; c <= cols; c++) rowDef.Append("\\cellx").Append(c * 1200);
            string def = rowDef.ToString();
            var sb = new StringBuilder(grid.Length * (def.Length + cols * 16));
            sb.Append("{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fswiss Calibri;}}\\f0\\fs22 ");
            foreach (var line in grid)
            {
                sb.Append(def);
                foreach (var cell in line) sb.Append("\\pard\\intbl ").Append(cell.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")).Append("\\cell");
                sb.Append("\\row\r\n");
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static string Csv(string[][] grid)
        {
            var sb = new StringBuilder(grid.Length * grid[0].Length * 10);
            foreach (var line in grid)
            {
                for (int c = 0; c < line.Length; c++)
                {
                    if (c > 0) sb.Append(',');
                    string v = line[c];
                    sb.Append(v.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v);
                }
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        /// <summary>
        /// The formats Excel publishes, in its enumeration order, after ClipboardFormats.Snapshot's own
        /// filters (OLE plumbing and the Biff8/Biff5/SYLK/DIF/XML/DIB duplicates are never read for a sheet).
        /// Biff12 is left out on purpose: it cannot be synthesised faithfully, and a fake blob would break a
        /// real paste into Excel during perf tests. Bytes are what GetClipboardData returns (NUL-terminated).
        /// </summary>
        public static List<(string fmt, byte[] bytes)> ExcelFormats(string tsv, string cfHtml, string rtf, string csv)
        {
            var ansi = Encoding.GetEncoding(1252);
            var oem = Encoding.GetEncoding(437);
            return new List<(string fmt, byte[] bytes)>
            {
                ("HTML Format", Nul(Encoding.UTF8.GetBytes(cfHtml), 1)),
                ("Csv", Nul(ansi.GetBytes(csv), 1)),
                ("Rich Text Format", Nul(ansi.GetBytes(rtf), 1)),
                ("UnicodeText", Nul(Encoding.Unicode.GetBytes(tsv), 2)),
                ("Text", Nul(ansi.GetBytes(tsv), 1)),
                ("Locale", BitConverter.GetBytes(0x4009)), // en-IN
                ("OemText", Nul(oem.GetBytes(tsv), 1)),
            };
        }

        static byte[] Nul(byte[] bytes, int width)
        {
            var result = new byte[bytes.Length + width];
            Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
            return result;
        }

        /// <summary>
        /// ClipboardFormats.Snapshot's budget rule, in enumeration order: a blob that would push the running
        /// total past MaxItemBytes is dropped (and named), the rest are kept.
        /// </summary>
        public static List<(string fmt, byte[] bytes)> ApplyBudget(List<(string fmt, byte[] bytes)> formats, long maxBytes, List<string> dropped)
        {
            var kept = new List<(string fmt, byte[] bytes)>();
            long total = 0;
            foreach (var f in formats)
            {
                if (total + f.bytes.Length > maxBytes) { dropped.Add(f.fmt); continue; }
                total += f.bytes.Length;
                kept.Add(f);
            }
            return kept;
        }
    }
}
