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
                if (stored == null || maxPx <= 0) return null;
                // Header-only probe: dimensions without decoding a multi-MB photo.
                using var input = new MemoryStream(stored, false);
                var probe = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (probe.Frames.Count == 0) return null;
                var frame = probe.Frames[0];
                int width = frame.PixelWidth, height = frame.PixelHeight;
                if (width <= 0 || height <= 0) return null;
                bool srcAlpha = frame.Format.Masks.Count == 4; // B, G, R and an alpha mask
                double scale = Math.Min(1.0, (double)maxPx / Math.Max(width, height));
                // Decode at the target size: WIC scales during decode, so a 1600 px photo never materialises
                // at full size just to be shrunk afterwards.
                input.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = input;
                if (scale < 1.0)
                {
                    if (width >= height) bmp.DecodePixelWidth = Math.Max(1, (int)Math.Round(width * scale));
                    else bmp.DecodePixelHeight = Math.Max(1, (int)Math.Round(height * scale));
                }
                bmp.EndInit();
                bmp.Freeze();
                bool alpha = srcAlpha || bmp.Format.Masks.Count == 4; // B, G, R and an alpha mask
                BitmapEncoder enc = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 85 };
                enc.Frames.Add(BitmapFrame.Create(alpha ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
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
