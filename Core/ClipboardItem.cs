using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Clip.Core
{
    public class ClipboardItem
    {
        public long Id { get; set; }
        public string Kind { get; set; }
        public string Text { get; set; }
        /// <summary>Length of the stored body in SQLite code points (never UTF-16 units); 0 when this object
        /// already carries the whole body. <see cref="IsTruncated"/> is the only test that reads it.</summary>
        public long TextLength { get; set; }
        public string Html { get; set; }
        public string Rtf { get; set; }
        public byte[] Image { get; set; }
        public byte[] Thumb { get; set; }
        /// <summary>
        /// Precomputed SHA-256 (hex) of <see cref="Image"/>. Capture hashes on a worker thread; the store
        /// falls back to hashing when it is null, so nothing else has to know.
        /// </summary>
        public string ImageHash { get; set; }
        /// <summary>
        /// Precomputed rows/cols shape for a large toast, computed on the capture thread and never persisted;
        /// null for small text, images and preview items that did not compute it.
        /// </summary>
        public (int rows, int cols)? ToastShape { get; set; }
        /// <summary>
        /// True for a large text-only clip saved with no format blobs, computed on the capture thread and never
        /// persisted; default false so images, files, small text and large clips with native sheets are not mislabelled.
        /// </summary>
        public bool ToastPlainText { get; set; }
        /// <summary>Newline-joined URI/path list for kind "files"; also mirrored into Text so search works.</summary>
        public string Uris { get; set; }
        /// <summary>Caller loads via ClipboardStore.GetFormats(id); restored as every original format on paste.</summary>
        public List<(string fmt, byte[] bytes)> Formats { get; set; }
        public string AppName { get; set; }
        public string WindowTitle { get; set; }
        public string CapturedAt { get; set; }
        public long SizeBytes { get; set; }
        /// <summary>Whole clip: UTF-8 Text + Html + Rtf + format blobs + Image (Thumb excluded).</summary>
        public long ComputeSizeBytes()
        {
            long bytes = Encoding.UTF8.GetByteCount(Text ?? "") + Encoding.UTF8.GetByteCount(Html ?? "")
                + Encoding.UTF8.GetByteCount(Rtf ?? "");
            if (Formats != null) foreach (var (_, blob) in Formats) bytes += blob?.Length ?? 0;
            return bytes + (Image?.Length ?? 0);
        }
        /// <summary>Container (Pinned or a custom tab) the item currently sits in; null = main history.</summary>
        public long? TabId { get; set; }

        /// <summary>
        /// True when a list row carries only the first <see cref="ClipboardStore.PreviewChars"/> code points
        /// of the stored body. The test must use the stored length: comparing <see cref="TextLength"/> to
        /// <c>Text.Length</c> mixes SQLite code points with UTF-16 units, so a preview dense in emoji can be
        /// LONGER in UTF-16 than the whole body and the clip looks complete (AUDIT P0). Paste, edit and
        /// search must load the full body whenever this is true.
        /// </summary>
        public bool IsTruncated => TextLength > ClipboardStore.PreviewChars;

        /// <summary>Stored code points past the preview; 0 unless <see cref="IsTruncated"/>.</summary>
        public long RemainingChars => IsTruncated ? TextLength - ClipboardStore.PreviewChars : 0;

        /// <summary>Toast clock shape: "HH:mm" or "h:mm tt", set from config.</summary>
        public static string ClockFormat = "HH:mm";

        /// <summary>
        /// Display/grouping timestamp shape. List order is <c>sort_seq DESC, id DESC</c> (a monotonic key), never
        /// this string, because a DST fall-back makes wall-clock time go backwards. Milliseconds keep the footer
        /// truthful when two clips land in the same second.
        /// </summary>
        internal const string StampFormat = "yyyy-MM-ddTHH:mm:ss.fff";

        /// <summary>
        /// Local wall-clock time, always Gregorian: the current culture's calendar (th-TH 2569, ar-SA 1448,
        /// fa-IR 1405) must never leak into a stored stamp the page and the export parse as Gregorian.
        /// </summary>
        internal static string Stamp() => DateTime.Now.ToString(StampFormat, CultureInfo.InvariantCulture);
    }
}
