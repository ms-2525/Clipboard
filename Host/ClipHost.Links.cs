using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using Clip.Core;
using Clip.Interop;

namespace Clip.Host
{
    /// <summary>
    /// Link actions from the row menu and the editor's link card: copy a link address (or the "Copy all links"
    /// list) as plain text, and open a web or mail address in the user's default app. The page got the addresses
    /// from getItem (<see cref="ClipLinks"/>); this side re-checks them, because the bridge is a trust boundary.
    /// </summary>
    internal sealed partial class ClipHost
    {
        /// <summary>"Copy all links" of a 500-link page is a few tens of KB; anything far larger is not a link list.</summary>
        const int MaxCopyTextChars = 1_000_000;

        /// <summary>
        /// Writes plain text on the clipboard STA and replies when it lands. The window stays open (the user is
        /// mid-task in the menu or editor), and, like Copy, the write is not captured back as a new clip.
        /// </summary>
        void BeginCopyText(string id, JsonElement p)
        {
            string text = String(p, "text");
            if (string.IsNullOrEmpty(text) || text.Length > MaxCopyTextChars)
            {
                Reply(Error(id, new ArgumentException("There is nothing to copy, or the text is too long (limit " + MaxCopyTextChars + " characters).")));
                return;
            }
            // Queued on the UI thread so a copy-address requested beside a paste keeps its clipboard order.
            _clipboardActions.Enqueue(() => Task.Run(async () =>
            {
                ClipboardPriority.BeginWrite();
                try
                {
                    var item = new ClipboardItem { Kind = "text", Text = text };
                    uint seq = await WriteClipboardAsync(item, true, null, "copyText", CaptureRetry.WriteBackoffMs);
                    // Suppression is set before priority drops, so a deferred capture never stores our own write.
                    SuppressCapture?.Invoke(seq);
                    OnUi(() => Reply(Ok(id, new { copied = true })));
                }
                catch (Exception ex)
                {
                    DiagLog.Write("copyText", "FAILED: " + ex.Message);
                    OnUi(() => Reply(Ok(id, new { copied = false, error = PasteInjector.ClipboardWriteError })));
                }
                finally { ClipboardPriority.EndWrite(); }
            }));
        }

        object OpenLink(JsonElement p)
        {
            string href = String(p, "href");
            if (!ClipLinks.IsWebAddress(href)) throw new ArgumentException("Clip can only open web and email links.");
            Process.Start(new ProcessStartInfo(href) { UseShellExecute = true });
            return new { opened = true };
        }
    }
}
