using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clip.Core;

namespace Clip.Host
{
    /// <summary>List-row picture: the stored image scaled so its long side is at most a given size. Reader-thread safe (frozen bitmaps only).</summary>
    internal static class ImagePreview
    {
        /// <summary>JPEG for opaque pictures (about a tenth of the PNG), PNG when the source has transparency; null when undecodable.</summary>
        public static byte[] Make(byte[] stored, int maxPx)
        {
            try
            {
                using var input = new MemoryStream(stored, false);
                var frame = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var small = CaptureService.Thumbnail(frame, maxPx);
                if (small == null) return null;
                bool alpha = small.Format.Masks.Count == 4; // B, G, R and an alpha mask
                BitmapEncoder enc = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 85 };
                enc.Frames.Add(BitmapFrame.Create(alpha ? small : new FormatConvertedBitmap(small, PixelFormats.Bgr24, null, 0)));
                using var output = new MemoryStream();
                enc.Save(output);
                return output.ToArray();
            }
            catch (Exception)
            {
                return null; // an undecodable image falls back to its stored thumb
            }
        }
    }
}
