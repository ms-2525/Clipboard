using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Clip.Core;

namespace Clip.StressDb
{
    /// <summary>One stored image as the capture path would have built it (PNG + thumb + hash), or a skip reason.</summary>
    internal sealed class Photo
    {
        public string PngPath;
        public string ThumbPath;
        public string Hash;
        public long PngBytes;
        public string Skip;
    }

    /// <summary>
    /// Real photos from picsum.photos (Unsplash, free, no key), cached under testdata\photos so a rerun never
    /// re-downloads. The JPEG is what a browser shows; the PNG is what "Copy image" puts on the clipboard and
    /// what Clip stores. Downloads stop at the owner's byte cap; later slots reuse a cached photo with a
    /// small crop so every stored image still has its own hash (dedupe would otherwise merge them).
    /// </summary>
    internal static class Photos
    {
        // Size mix: mostly full-HD-class photos, some larger, some smaller, all typical of a browser copy.
        static (int w, int h) SizeFor(int slot) => (slot % 10) switch
        {
            0 => (1920, 1280),
            1 or 2 or 3 => (1600, 1067),
            4 or 5 or 6 => (1280, 853),
            _ => (1024, 683),
        };

        public static async Task<List<string>> DownloadAsync(string dir, int count, long capBytes)
        {
            Directory.CreateDirectory(dir);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("StressDb/1.0");

            var ids = new List<string>();
            for (int page = 1; page <= 12 && ids.Count < count; page++)
            {
                string json = await http.GetStringAsync($"https://picsum.photos/v2/list?page={page}&limit=100");
                using var doc = JsonDocument.Parse(json);
                foreach (var e in doc.RootElement.EnumerateArray()) ids.Add(e.GetProperty("id").GetString());
            }

            long total = Directory.EnumerateFiles(dir, "*.jpg").Sum(f => new FileInfo(f).Length);
            var files = new string[Math.Min(count, ids.Count)];
            using var gate = new SemaphoreSlim(6);
            var tasks = new List<Task>();
            for (int i = 0; i < files.Length; i++)
            {
                int slot = i;
                var (w, h) = SizeFor(slot);
                string path = Path.Combine(dir, $"{ids[slot]}_{w}x{h}.jpg");
                if (File.Exists(path)) { files[slot] = path; continue; }
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        if (Interlocked.Read(ref total) >= capBytes) return; // owner's hard cap on photo bytes
                        byte[] bytes;
                        try { bytes = await http.GetByteArrayAsync($"https://picsum.photos/id/{ids[slot]}/{w}/{h}.jpg"); }
                        catch (HttpRequestException) { return; } // a retired picsum id: the slot is filled by reuse
                        if (Interlocked.Add(ref total, bytes.Length) > capBytes) { Interlocked.Add(ref total, -bytes.Length); return; }
                        await File.WriteAllBytesAsync(path, bytes);
                        files[slot] = path;
                    }
                    finally { gate.Release(); }
                }));
            }
            await Task.WhenAll(tasks);
            Console.WriteLine($"photos: {files.Count(f => f != null)} downloaded/cached, {total / 1048576.0:0.0} MB on disk");
            return files.Where(f => f != null).ToList();
        }

        /// <summary>
        /// Builds slot <paramref name="slot"/>'s PNG/thumb exactly as CaptureService does for a PNG on the
        /// clipboard: size limit, header bomb check, decode, 96 px thumb, SHA-256. Cached on disk by slot.
        /// </summary>
        public static Photo Build(string cacheDir, List<string> jpegs, int slot, long maxImageBytes)
        {
            if (jpegs.Count == 0) throw new InvalidOperationException("no photos could be downloaded or cached");
            string png = Path.Combine(cacheDir, $"{slot:D4}.png");
            string thumb = Path.Combine(cacheDir, $"{slot:D4}.thumb.png");
            if (!File.Exists(png) || !File.Exists(thumb))
            {
                string source = jpegs[slot % jpegs.Count];
                int variant = slot / jpegs.Count; // 0 for a first use; >0 crops a few px for a distinct hash
                BitmapSource src = Decode(File.ReadAllBytes(source));
                if (variant > 0)
                    src = new CroppedBitmap(src, new Int32Rect(variant, variant, src.PixelWidth - 2 * variant, src.PixelHeight - 2 * variant));
                if (src.CanFreeze) src.Freeze();
                File.WriteAllBytes(png, CaptureService.EncodePng(src));
                File.WriteAllBytes(thumb, CaptureService.EncodePng(CaptureService.Thumbnail(src, 96)));
            }

            byte[] bytes = File.ReadAllBytes(png);
            var photo = new Photo { PngPath = png, ThumbPath = thumb, PngBytes = bytes.Length };
            // The capture's own guards, in its order.
            if (bytes.Length > maxImageBytes) photo.Skip = "over MaxImageBytes";
            else if (CaptureService.HeaderTooLarge(bytes, out var reason)) photo.Skip = reason;
            else photo.Hash = Convert.ToHexString(SHA256.HashData(bytes));
            return photo;
        }

        static BitmapSource Decode(byte[] bytes)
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
    }
}
