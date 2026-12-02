using System;
using System.Text;

namespace Clip.StressDb
{
    /// <summary>Everyday copies: one-liners, paragraphs and a few long notes. Distinct per seed.</summary>
    internal static class PlainText
    {
        static readonly string[] Lines =
        {
            "Please find attached the GST reconciliation for the quarter.",
            "Payment of Rs. 1,25,000 received via NEFT, UTR noted in the bank book.",
            "TDS under section 194J deducted at 10 percent on professional fees.",
            "Kindly share the purchase register and the 2B statement for matching.",
            "Audit observation: fixed asset register not updated for additions.",
            "Meeting with the client at 4 pm to discuss the ITR filing timeline.",
            "Closing stock valued at lower of cost or net realisable value.",
            "E-way bill generated for the dispatch from Bhiwandi warehouse.",
            "Bank reconciliation shows three cheques issued but not presented.",
            "Advance tax instalment due on 15th; compute and inform the client.",
        };

        public static string Make(int seed)
        {
            var r = new Random(seed);
            string tag = $" [ref {seed + 1:D4}]";
            switch (seed % 10)
            {
                case < 5: // one-liners: the bulk of real copies
                    return Lines[r.Next(Lines.Length)] + tag;
                case < 9: // a paragraph
                {
                    var sb = new StringBuilder();
                    for (int i = 0, n = r.Next(4, 10); i < n; i++) sb.Append(Lines[r.Next(Lines.Length)]).Append(' ');
                    return sb.Append(tag).ToString();
                }
                default: // a long note, a few hundred lines
                {
                    var sb = new StringBuilder();
                    for (int i = 0, n = r.Next(200, 600); i < n; i++)
                        sb.Append(i + 1).Append(". ").Append(Lines[r.Next(Lines.Length)]).Append("\r\n");
                    return sb.Append(tag).ToString();
                }
            }
        }
    }
}
