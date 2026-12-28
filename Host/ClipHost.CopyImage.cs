using System;
using System.Text.Json;
using System.Threading.Tasks;
using Clip.Core;
using Clip.Interop;

namespace Clip.Host
{
    internal sealed partial class ClipHost
    {
        /// <summary>
        /// The editor's "Copy image": the picture goes on the clipboard as an image only, and capture is
        /// allowed to store it. A normal Copy opts out of history, which would leave no image clip.
        /// </summary>
        void BeginCopyImage(string id, JsonElement p)
        {
            string encoded = String(p, "png") ?? "";
            if (encoded.Length == 0)
            {
                Reply(Error(id, new ArgumentException("This picture could not be copied.")));
                return;
            }
            // Base64 inflates by 4/3: reject an oversized payload before decoding it on the UI thread.
            if (encoded.Length > ((_cfg.MaxImageBytes + 2) / 3) * 4)
            {
                Reply(Error(id, new ArgumentException("This picture is too large to copy.")));
                return;
            }
            byte[] png;
            try
            {
                png = Convert.FromBase64String(encoded);
            }
            catch (FormatException)
            {
                Reply(Error(id, new ArgumentException("This picture could not be copied.")));
                return;
            }
            if (png == null || png.Length < 8 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47)
            {
                Reply(Error(id, new ArgumentException("This picture could not be copied.")));
                return;
            }
            if (png.Length > _cfg.MaxImageBytes)
            {
                Reply(Error(id, new ArgumentException("This picture is too large to copy.")));
                return;
            }
            var item = new ClipboardItem { Kind = "image", Image = png };
            // Queued on the UI thread after the PNG checks, so it keeps its place in the clipboard order with copy/paste.
            _clipboardActions.Enqueue(() => Task.Run(async () =>
            {
                ClipboardPriority.BeginWrite();
                try
                {
                    byte[] dib = PasteInjector.BuildDib(png); // decode off the writer STA, as paste does
                    await WriteClipboardAsync(item, false, dib, "copyImage", CaptureRetry.WriteBackoffMs, true);
                    OnUi(() => Reply(Ok(id, new { copied = true })));
                }
                catch (Exception ex)
                {
                    DiagLog.Write("copyImage", "FAILED: " + ex.Message);
                    OnUi(() => Reply(Ok(id, new { copied = false, error = PasteInjector.ClipboardWriteError })));
                }
                finally { ClipboardPriority.EndWrite(); }
            }));
        }
    }
}
