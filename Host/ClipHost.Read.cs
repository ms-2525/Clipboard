using System;
using System.Collections.Generic;
using System.Text.Json;
using Clip.Core;
using Clip.Interop;

namespace Clip.Host
{
    internal sealed partial class ClipHost
    {
        // ---- deferred reads -------------------------------------------------------------------

        /// <summary>Reads params on the UI thread, then lets <see cref="_reads"/> do every row read and tag pass.</summary>
        void Queue(string method, string id, JsonElement p)
        {
            int maxItems = _cfg.MaxItems;
            switch (method)
            {
                case "init":
                {
                    // Counts and tabs take the store lock, which a big capture can hold: read them on the
                    // reader thread with the page, never on the UI thread.
                    // Settings values are copied here; the Startup-shortcut tick is filled in on the reader thread.
                    var configOf = ConfigSnapshot();
                    // Each part logs when it is slow, so a slow start names its step instead of one "ran N ms".
                    _reads.Post(method, ReadLane.List, () => Finish(id, () =>
                    {
                        object counts, tabs, config;
                        PageResult page;
                        // The last known tick (filled at app start); a blocking shell read only when none exists yet.
                        using (DiagLog.Step("reads", "init: config", 50)) config = configOf(Autostart.Known ?? Autostart.ReadAsync().GetAwaiter().GetResult());
                        using (DiagLog.Step("reads", "init: counts (incl. store lock wait)", 50)) counts = Counts();
                        using (DiagLog.Step("reads", "init: tabs (incl. store lock wait)", 50)) tabs = Tabs();
                        using (DiagLog.Step("reads", "init: first page (open read connection + rows + tags)", 50))
                            page = ReadPage(_dbPath, _pinnedTabId, maxItems, null, 0, 200, null, 0);
                        return new { counts, tabs, config, items = page.Items };
                    }));
                    return;
                }

                // The page asks for both after every capture, exactly when the next capture may hold the store lock.
                case "counts":
                    _reads.Post(method, ReadLane.List, () => Finish(id, Counts));
                    return;

                case "listTabs":
                    _reads.Post(method, ReadLane.List, () => Finish(id, () => ListTabs(_store, _pinnedTabId)));
                    return;

                case "getItems":
                {
                    long? tabId = Tab(p);
                    int offset = Int(p, "offset", 0);
                    int limit = Int(p, "limit", 200);
                    string query = String(p, "query");
                    // A query's total comes from its hits; an unfiltered page needs one count (store lock: reader thread).
                    _reads.Post(method, ReadLane.List, () => Finish(id, () =>
                        ReadPage(_dbPath, _pinnedTabId, maxItems, tabId, offset, limit, query,
                            string.IsNullOrWhiteSpace(query) ? Total(tabId) : 0)));
                    return;
                }

                case "search":
                {
                    long? tabId = Tab(p);
                    int offset = Int(p, "offset", 0);
                    int limit = Int(p, "limit", 200);
                    string query = String(p, "query");
                    // A count probe (limit 1) never replaces a real search; a real one replaces the waiting one of its view.
                    string key = limit > 1 ? "search:" + (tabId?.ToString() ?? "main") : null;
                    // Count probes (the tag dropdown's ~20 at once) wait behind the search the user is typing.
                    var lane = limit > 1 ? ReadLane.Search : ReadLane.Blob;
                    _reads.Post(method, lane, () => Finish(id, () =>
                        ReadSearch(_dbPath, _pinnedTabId, maxItems, tabId, offset, limit, query)),
                        key, () => OnUi(() => Reply(Error(id, new OperationCanceledException("replaced by a newer search")))));
                    return;
                }

                case "getItem":
                {
                    long itemId = Long(p, "id");
                    string db = _dbPath;
                    _reads.Post(method, ReadLane.Body, () => Finish(id, () =>
                    {
                        string text = ReadTextAt(db, itemId);
                        if (text == null)
                        {
                            // A null body with no rich/image row is a missing row; an image row legitimately
                            // has null text, so confirm via the image read before refusing.
                            var (kind, image) = ReadImageAt(db, itemId);
                            if (kind == null && image == null)
                            {
                                var (h2, r2) = ReadRichAt(db, itemId);
                                if (h2 == null && r2 == null) throw new ArgumentException("That clip no longer exists.");
                            }
                        }
                        var (html, rtf) = ReadRichAt(db, itemId);
                        // Word's picture is a temp file named from the HTML. Fold it in on the way
                        // to the page so a clip copied before this build still shows the picture
                        // while that file is there. Capture already stores the folded HTML.
                        html = HtmlInlineImages.Inline(html);
                        var meta = ReadMetaAt(db, new List<long> { itemId });
                        meta.TryGetValue(itemId, out var info);
                        return new
                        {
                            text,
                            html,
                            rtf,
                            // The addresses behind the words: the row chip and "Copy link address" read these.
                            links = ClipLinks.Extract(html),
                            formats = info?.Formats ?? new List<string>()
                        };
                    }));
                    return;
                }

                case "getItemPreview":
                {
                    // Power Query head: top N rows + exact totals, never the full multi-MB body over the bridge.
                    long itemId = Long(p, "id");
                    int maxRows = Int(p, "maxRows", LargeClipPolicy.PreviewRows);
                    maxRows = Math.Clamp(maxRows, 50, 2000);
                    string db = _dbPath;
                    _reads.Post(method, ReadLane.Body, () => Finish(id, () =>
                    {
                        string full = ReadTextAt(db, itemId);
                        if (full == null) throw new ArgumentException("That clip no longer exists.");
                        var (rows, cols) = LargeClipPolicy.Shape(full);
                        string preview = LargeClipPolicy.TakeTopRows(full, maxRows);
                        var (previewRows, _) = LargeClipPolicy.Shape(preview);
                        return new
                        {
                            text = preview,
                            totalChars = full.Length,
                            totalRows = rows,
                            totalCols = cols,
                            previewRows,
                            truncated = full.Length > preview.Length
                        };
                    }));
                    return;
                }

                case "getThumb":
                {
                    long itemId = Long(p, "id");
                    string db = _dbPath;
                    _reads.Post(method, ReadLane.Blob, () => Finish(id, () =>
                    {
                        byte[] thumb = ReadThumbAt(db, itemId);
                        return thumb == null ? null : Convert.ToBase64String(thumb);
                    }));
                    return;
                }

                case "getImage":
                {
                    long itemId = Long(p, "id");
                    string db = _dbPath;
                    _reads.Post(method, ReadLane.Blob, () => Finish(id, () =>
                    {
                        var (_, image) = ReadImageAt(db, itemId);
                        return image == null ? null : Convert.ToBase64String(image);
                    }));
                    return;
                }

                case "getImagePreview":
                {
                    // The list's picture: a ~520 px copy decoded here once, so a row never pulls a multi-MB PNG.
                    long itemId = Long(p, "id");
                    string db = _dbPath;
                    _reads.Post(method, ReadLane.Blob, () => Finish(id, () =>
                    {
                        byte[] preview = ReadImagePreviewAt(db, itemId);
                        return preview == null ? null
                            : (preview[0] == 0x89 ? "data:image/png;base64," : "data:image/jpeg;base64,") + Convert.ToBase64String(preview);
                    }));
                    return;
                }
            }
        }

        /// <summary>Runs on the read thread: read, classify and serialize there; only the finished string is posted back.</summary>
        void Finish(string id, Func<object> read)
        {
            string json;
            try
            {
                object result = read();
                // The first reply of a session pays System.Text.Json's cold start (reflection metadata per type).
                using (DiagLog.Step("reads", "serialize reply", 50)) json = Ok(id, result);
            }
            catch (Exception ex)
            {
                json = Error(id, ex); // one reply per request, including a failed one
            }
            OnUi(() => Reply(json));
        }
    }
}
