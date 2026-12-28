using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clip.Interop;

namespace Clip.Core
{
    internal sealed partial class CaptureService
    {
        // Research: reject before decoding anything a bomb could allocate. Format name lives with
        // the clipboard code that reads and writes it (ClipboardFormats.PngFormat).
        const long MaxPixels = 50_000_000;
        const int MaxDimension = 16384;
        // Raw CF_DIB is uncompressed pixel data, not the stored-PNG limit: a 4K screenshot is ~25 MB raw but
        // a few MB as PNG. Bound it by the largest allowed pixel grid (32 bpp) plus header slack instead.
        const long MaxRawDibBytes = 50_000_000L * 4 + 1_048_576;
        const int ThumbMaxPx = 96;
        // Toast preview size, larger side in pixels: covers the 900 DIP maximum toast width at 200 % DPI (1800 px).
        const int ToastMaxPx = 1800;

        /// <summary>An over-limit size rounded up to one decimal, so 15,728,641 bytes never reads "15 MB, over the 15 MB limit".</summary>
        string MegabytesUp(long bytes) => (Math.Ceiling(bytes / BytesPerMb * 10) / 10).ToString("0.#");

        /// <summary>
        /// Inside the open clipboard session: PNG, else CF_DIB, else CF_DIBV5 as a .bmp image, copied out and nothing else.
        /// A lower choice is sized only when the higher ones are absent, so an unused format is not rendered.
        /// Refusals are decided from declared sizes and the DIB header, before any pixel is touched. Null = nothing to store.
        /// </summary>
        byte[] ReadImageBytes(List<FormatSize> seen)
        {
            long png = ClipboardFormats.SizeOpen(ClipboardFormats.PngId());
            if (png > 0) ClipboardFormats.Note(seen, ClipboardFormats.PngFormat, png);
            // Zero for the formats not sized yet: a positive PNG wins regardless, and this does not render them.
            if (ImageChoice.Choose(png, 0, 0) == ChosenImage.Png)
            {
                // GlobalSize can include stale tail bytes: trust the real PNG length, not the declared capacity.
                var bytes = ClipboardFormats.ReadOpenCapped(ClipboardFormats.PngId(), _cfg.MaxImageBytes + 1);
                int actual = PngFile.Length(bytes);
                if (actual > 0)
                {
                    if (actual > _cfg.MaxImageBytes)
                    {
                        Skipped?.Invoke($"This image was not saved: it is {MegabytesUp(actual)} MB, over the {Megabytes(_cfg.MaxImageBytes)} MB limit.");
                        return null;
                    }
                    return actual == bytes.Length ? bytes : bytes[..actual];
                }
                if (png > _cfg.MaxImageBytes)
                {
                    Skipped?.Invoke($"This image was not saved: it is {MegabytesUp(png)} MB, over the {Megabytes(_cfg.MaxImageBytes)} MB limit.");
                    return null;
                }
                if (HasPngSignature(bytes)) return bytes; // incomplete/undecodable: BuildImage refuses it consistently
            }
            long dib = ClipboardFormats.SizeOpen(ClipboardFormats.DibId);
            if (dib > 0) ClipboardFormats.Note(seen, "DeviceIndependentBitmap", dib);
            long v5 = dib > 0 ? 0 : ClipboardFormats.SizeOpen(ClipboardFormats.DibV5Id);
            if (v5 > 0) ClipboardFormats.Note(seen, "DeviceIndependentBitmapV5", v5);
            var choice = ImageChoice.Choose(0, dib, v5);
            if (choice == ChosenImage.None) return null; // intentional: the clipboard holds no image
            long declared = choice == ChosenImage.Dib ? dib : v5;
            if (declared > MaxRawDibBytes)
            {
                Skipped?.Invoke("This image was not saved: it is too large to decode.");
                return null;
            }
            var raw = ClipboardFormats.ReadOpen(choice == ChosenImage.Dib ? ClipboardFormats.DibId : ClipboardFormats.DibV5Id);
            if (!DibFile.TryDimensions(raw, out int w, out int h)) { Skipped?.Invoke("This image was not saved: it could not be read. Copy it again."); return null; }
            if (w > MaxDimension || h > MaxDimension || (long)w * h > MaxPixels) { Skipped?.Invoke("This image was not saved: it has too many pixels."); return null; }
            int dibLength = DibFile.TrimmedLength(raw);
            if (dibLength < raw.Length) raw = raw[..dibLength];
            var bmp = DibFile.ToBmp(raw);
            if (bmp == null) Skipped?.Invoke("This image was not saved: it could not be read. Copy it again.");
            return bmp;
        }

        /// <summary>
        /// Off the clipboard: decode once, then PNG (for a DIB), 96 px thumb, SHA-256 and the frozen toast bitmap at toast size.
        /// The toast never decodes a full-size PNG on the UI thread. Null when the image is refused (the reason is raised).
        /// </summary>
        ClipboardItem BuildImage(byte[] raw, out BitmapSource toast)
        {
            toast = null;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            byte[] png = raw;
            if (HasPngSignature(raw) && HeaderTooLarge(raw, out var reason)) { Skipped?.Invoke(reason); return null; }
            var src = DecodePng(raw);
            if (src == null) { Skipped?.Invoke("This image was not saved: it could not be read. Copy it again."); return null; }
            if (!HasPngSignature(raw))
            {
                png = EncodePng(src);
                if (!WithinLimit(png, _cfg.MaxImageBytes))
                {
                    Skipped?.Invoke($"This image was not saved: it is {MegabytesUp(png?.Length ?? 0)} MB, over the {Megabytes(_cfg.MaxImageBytes)} MB limit.");
                    return null;
                }
            }
            var (app, title) = ForegroundApp.Get();
            var item = new ClipboardItem
            {
                Kind = "image",
                Image = png,
                Thumb = EncodePng(Thumbnail(src, ThumbMaxPx)) ?? png,
                ImageHash = Convert.ToHexString(SHA256.HashData(png)),
                AppName = app,
                WindowTitle = title,
                CapturedAt = ClipboardItem.Stamp(),
                SizeBytes = png.Length
            };
            SetSourceMonitor(item, _sourceMonitor);
            toast = ToastBitmap(src);
            DiagLog.Write("capture", $"image build (decode/encode/thumb/hash/toast bitmap) in {DiagLog.Ms(start)} ms");
            return item;
        }

        /// <summary>Pixels cached at toast size and frozen: the lazy scale would otherwise decode the full image on the UI thread at render.</summary>
        static BitmapSource ToastBitmap(BitmapSource src)
        {
            var small = Thumbnail(src, ToastMaxPx);
            if (small == null) return null;
            var cached = new CachedBitmap(small, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            cached.Freeze();
            return cached;
        }

        /// <summary>Frozen toast-size preview for an image not built by capture (Settings preview).</summary>
        internal static BitmapSource ToastPreview(byte[] bytes) => ToastBitmap(DecodePng(bytes));

        internal static bool WithinLimit(byte[] png, long maxBytes) => png != null && png.Length <= maxBytes;

        /// <summary>Header check only: BitmapDecoder with no caching reads the frame size without decoding pixels.</summary>
        internal static bool HeaderTooLarge(byte[] png, out string reason)
        {
            reason = null;
            try
            {
                using var ms = new MemoryStream(png);
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var frame = decoder.Frames[0];
                if (frame.PixelWidth > MaxDimension || frame.PixelHeight > MaxDimension ||
                    (long)frame.PixelWidth * frame.PixelHeight > MaxPixels)
                {
                    reason = "This image was not saved: it has too many pixels.";
                    return true;
                }
            }
            catch
            {
                reason = "This image was not saved: it could not be read. Copy it again.";
                return true;
            }
            return false;
        }

        static bool HasPngSignature(byte[] bytes) =>
            bytes != null && bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

        /// <summary>Decodes PNG or BMP bytes to a frozen bitmap; null when they are not an image.</summary>
        static BitmapSource DecodePng(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; } // not a decodable image; the caller treats it as "no image"
        }

        internal static byte[] EncodePng(BitmapSource src)
        {
            if (src == null) return null;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        /// <summary>Aspect-preserving downscale so the LARGER dimension fits max; never upscales.</summary>
        internal static BitmapSource Thumbnail(BitmapSource src, int max)
        {
            if (src == null || src.PixelWidth <= 0 || src.PixelHeight <= 0) return null;
            if (src.CanFreeze) src.Freeze();
            int larger = Math.Max(src.PixelWidth, src.PixelHeight);
            if (larger <= max) return src;
            double scale = (double)max / larger;
            var scaled = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            scaled.Freeze();
            return scaled;
        }
    }
}
