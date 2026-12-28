using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using Clip.Interop;

namespace Clip.Core
{
    internal sealed partial class CaptureService
    {
        // Windows' history opt-outs are DWORDs, not markers: 0 = keep out, 1 = explicitly allowed.
        static bool IsDwordOptOut(string format) =>
            format == "CanIncludeInClipboardHistory" || format == "CanUploadToCloudClipboard";

        /// <summary>Clipboard open: true when a configured DWORD opt-out format is present and holds 0.</summary>
        bool OptedOutOpen()
        {
            foreach (var format in _cfg.IgnoreFormats)
            {
                if (!IsDwordOptOut(format)) continue;
                uint id = NativeMethods.RegisterClipboardFormat(format);
                if (!IsClipboardFormatAvailable(id)) continue;
                var value = ClipboardFormats.ReadOpen(id);
                if (value == null || value.Length < 4)
                {
                    DiagLog.Write("capture", $"not saved: {format} present but unreadable, treated as the app's opt-out");
                    return true; // privacy first: an app that set the marker most likely meant "keep out"
                }
                if (BitConverter.ToUInt32(value, 0) == 0) return true;
            }
            return false;
        }

        ClipboardItem NewItem(string kind, string text)
        {
            var (app, title) = ForegroundApp.Get();
            var item = new ClipboardItem
            {
                Kind = kind,
                Text = text,
                AppName = app,
                WindowTitle = title,
                CapturedAt = ClipboardItem.Stamp()
            };
            SetSourceMonitor(item, _sourceMonitor);
            return item;
        }

        static void SetSourceMonitor(ClipboardItem item, MonitorPlacement.Monitor monitor)
        {
            item.SourceMonitorLeft = monitor.WorkLeft;
            item.SourceMonitorTop = monitor.WorkTop;
            item.SourceMonitorWidth = monitor.WorkWidth;
            item.SourceMonitorHeight = monitor.WorkHeight;
            item.SourceMonitorScale = monitor.Scale;
            item.SourceMonitorDevice = monitor.Device;
        }

        /// <summary>Write + toast hand-off, all on the capture thread; the store takes its own lock.</summary>
        void Save(ClipboardItem item, BitmapSource toastImage, List<string> dropped, bool plainLoss)
        {
            // Raised after the capture toast so the warning is the last card on screen, not overwritten by it.
            string partialWarning = LargeClipPolicy.PartialWarning(dropped, plainLoss, _cfg.MaxItemBytes);
            bool partial = partialWarning != null;
            var write = DiagLog.Step("capture", "database write", 0);
            bool republished = false;
            bool deduped = false;
            bool storedKept = false;
            long recoveriesBefore = _store.RecoveryCount;
            bool recovered;
            try
            {
                // A data page that opens but fails on write recovers once inside the store instead of crash-looping (AUDIT P1).
                _store.WriteWithRecovery(() =>
                {
                    republished = false; // a retry after recovery must not inherit the failed attempt's result
                    deduped = false;
                    storedKept = false;
                    // Exact match already in history: that row takes the fresh snapshot and moves to the top instead of a second copy.
                    // Newest main-history row BEFORE the write: the last copy, or the clip Clip itself just pasted/copied.
                    var top = _store.GetRecent(1);
                    long newest = top.Count > 0 ? top[0].Id : 0;
                    var hashes = _store.HashesOf(item);
                    // Precompute on the capture thread so ToastEcho never hashes a large body on the UI thread.
                    item.TextHash = hashes.text;
                    var result = _store.DedupeMoveToTop(item, keepStoredBody: partial, hashes);
                    storedKept = result == DedupeResult.KeptStoredBody; // suppress the warning only when the stored body really stayed
                    deduped = result != DedupeResult.Miss;
                    republished = deduped && item.Id == newest;
                    if (!deduped) _store.InsertWithFormats(item, hashes);
                    _store.EnforceCap(_cfg.MaxItems);
                });
                recovered = _store.RecoveryCount != recoveriesBefore;
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                DiagLog.Write("capture", "database write FAILED (busy/read-only)");
                Skipped?.Invoke("This copy was not saved: the Clip history file is busy. Copy it again.");
                if (_store.RecoveryCount != recoveriesBefore) CorruptionRecovered?.Invoke();
                return;
            }
            finally { write.Dispose(); }
            if (storedKept) partialWarning = null; // nothing was lost: the complete stored body stayed
            if (item.Kind == "image") item.Republished = deduped; // image dedupe hits still toast; NotificationWindow uses this to bypass echo
            if (republished && item.Kind != "image")
            {
                // Same content as the clip already at the top: Outlook and Office re-publish their copy when the
                // selection changes or on paste (OleFlushClipboard), also after Clip's own Enter-paste or Ctrl+C.
                // The row is refreshed; a second toast would announce nothing new. Identical screenshots are the
                // exception: each capture still shows its toast and page notice.
                DiagLog.Write("capture", $"id {item.Id} re-published by its source: refreshed silently, no toast");
                if (partialWarning != null) Partial?.Invoke(partialWarning);
                if (recovered) CorruptionRecovered?.Invoke();
                return;
            }
            // Already stored: toast/page never read these blobs (paste loads by id); keeping them held the heap after a burst.
            int formats = item.Formats?.Count ?? 0;
            item.Formats = null;
            item.Html = null;
            item.Rtf = null;
            DiagLog.Write("capture", $"stored id {item.Id} {item.Kind}, {item.SizeBytes:N0} bytes, {formats} formats, " +
                $"{(item.Text?.Length ?? 0):N0} chars | copy-to-saved {DiagLog.Ms(_changedAt)} ms");
            Captured?.Invoke(item, toastImage);
            if (partialWarning != null) Partial?.Invoke(partialWarning);
            if (recovered) CorruptionRecovered?.Invoke();

            // After the commit, never inside it: a slow or failed OCR pass can neither delay the capture nor lose the picture.
            // Only a newly inserted image row needs OCR: a dedupe hit/republish keeps the existing row and its OCR result.
            if (item.Kind == "image" && !deduped && item.Image != null)
                _ocr.Enqueue(item.Id, item.Image, (id, text) =>
                {
                    try { _store.SetOcrText(id, text); }
                    catch (Exception) { } // image stays stored; OCR text is optional enrichment
                });
        }

        static string Megabytes(long bytes) => (bytes / BytesPerMb).ToString("0.#");
    }
}
