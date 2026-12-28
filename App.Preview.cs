using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Clip
{
    public partial class App
    {
        /// <summary>Generated gradient PNG for the image-toast preview; cached, no test files needed.</summary>
    static byte[] _previewPng;

    static byte[] SamplePreviewPng()
    {
        if (_previewPng != null) return _previewPng;
        const int w = 640, h = 400;
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        int stride = w * 4;
        var px = new byte[h * stride];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                px[i] = (byte)(x * 255 / w);
                px[i + 1] = (byte)(y * 255 / h);
                px[i + 2] = (byte)(128 - x * 100 / w + y * 60 / h);
                px[i + 3] = 255;
            }
        wb.WritePixels(new Int32Rect(0, 0, w, h), px, stride, 0);
        wb.Freeze();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        _previewPng = ms.ToArray();
        return _previewPng;
    }
    }
}
