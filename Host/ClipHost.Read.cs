using System;
using System.Collections.Generic;
using System.Linq;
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
                        // Never block the first page behind the shell COM shortcut read (0.5-2.4 s at startup):
                        // use the last known tick, or off until StartupAsync fills it; Settings reads fresh on open.
                        using (DiagLog.Step("reads", "init: config", 50)) config = configOf(Autostart.Known ?? false);
                        using (DiagLog.Step("reads", "init: counts + tabs", 50))
                        {
                            using var conn = OpenRead(_dbPath);
                            var (clips, images) = ClipboardStore.ReadCounts(conn);
                            // `all` is what the list can show (MaxItems clips plus MaxItems images); clips/images stay the raw DB counts.
                            counts = new { clips, images, all = Math.Min(clips + images, ClipboardStore.MainHistoryLimit(maxItems)) };
                            tabs = ClipboardStore.ReadTabs(conn)
                                .Select(t => new { id = t.id, name = t.name, kind = t.kind, count = t.count })
                                .ToList();
                        }
                        using (DiagLog.Step("reads", "init: first page (open read connection + rows + tags)", 50))
                            page = ReadPage(_dbPath, _pinnedTabId, maxItems, null, 0, 200, null, 0);
                        // Assembly name and version are the single product identity (Clip.csproj AssemblyName).
                        var asm = typeof(ClipHost).Assembly.GetName();
                        return new { counts, tabs, config, items = page.Items, name = asm.Name ?? "", version = asm.Version?.ToString(3) ?? "" };
                    }));
                    return;
                }

                // The page asks for both after every capture, exactly when the next capture may hold the store lock.
                // Read-only connections + their own thread: never the writer lock, never behind a row page.
                case "counts":
                    _metaReads.Post(method, ReadLane.List, () => Finish(id, () => CountsOf(_dbPath, maxItems)));
                    return;

                case "tagCounts":
                    _metaReads.Post(method, ReadLane.List, () => Finish(id, () => ReadTagCounts(_dbPath, maxItems)));
                    return;

                case "listTabs":
                    _metaReads.Post(method, ReadLane.List, () => Finish(id, () => ListTabs(_dbPath, _pinnedTabId)));
                    return;

                case "getItems":
                {
                    long? tabId = Tab(p);
                    int offset = Int(p, "offset", 0);
                    int limit = Int(p, "limit", 200);
                    string query = String(p, "query");
                    // A query's total comes from its hits; an unfiltered page counts on the same read connection.
                    _reads.Post(method, ReadLane.List, () => Finish(id, () =>
                        ReadPage(_dbPath, _pinnedTabId, maxItems, tabId, offset, limit, query,
                            string.IsNullOrWhiteSpace(query) ? -1 : 0)));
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
                    // Real searches run on their own reader thread, so a full-body scan never delays a list,
                    // body or tag reply; a newer search replaces the waiting one of its view. Count probes
                    // (the tag dropdown's ~20 at once) stay on the light reader.
                    var queue = limit > 1 ? _searchReads : _reads;
                    var lane = limit > 1 ? ReadLane.Search : ReadLane.Blob;
                    queue.Post(method, lane, () => Finish(id, () =>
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
                        // One read connection per row: the old text + rich + meta reads opened three, and a
                        // scroll full of getItem calls sat in the read queue for 150-200 ms each.
                        var body = ReadBodyAt(db, itemId);
                        if (body == null) throw new ArgumentException("That clip no longer exists.");
                        // Word's picture is a temp file named from the HTML. Fold it in on the way
                        // to the page so a clip copied before this build still shows the picture
                        // while that file is there. Capture already stores the folded HTML.
                        string html = HtmlInlineImages.Inline(body.Html);
                        body.Meta.TryGetValue(itemId, out var info);
                        return new
                        {
                            text = body.Text,
                            html,
                            rtf = body.Rtf,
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
                    // Pixels get their own reader thread: a multi-MB blob read or decode must never delay a list,
                    // body or search reply waiting in the main queue behind it.
                    _blobReads.Post(method, ReadLane.Blob, () => Finish(id, () =>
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
                    _blobReads.Post(method, ReadLane.Blob, () => Finish(id, () =>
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
                    _blobReads.Post(method, ReadLane.Blob, () => Finish(id, () =>
                    {
                        byte[] preview = ReadImagePreviewAt(db, itemId);
                        return preview == null ? null
                            : (preview[0] == 0x89 ? "data:image/png;base64," : "data:image/jpeg;base64,") + Convert.ToBase64String(preview);
                    }));
                    return;
                }
            }
        }

        /// <summary>
        /// Whole-main-history tag counts in one scan: the search dropdown used to fire one full search per
        /// tag (22 scans + 22 connections at stress scale). Counts include the "code" union over languages.
        /// </summary>
        static Dictionary<string, int> ReadTagCounts(string dbPath, int maxItems)
        {
            using var conn = OpenRead(dbPath);
            var all = ClipboardStore.ReadRecent(conn, ClipboardStore.MainHistoryLimit(maxItems));
            var meta = ReadMeta(conn, all.Select(r => r.Id).ToList());
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in all)
            {
                meta.TryGetValue(row.Id, out var info);
                foreach (string tag in ClipTags.Classify(row, info?.Formats))
                {
                    counts.TryGetValue(tag, out int n);
                    counts[tag] = n + 1;
                    if (ClipTags.IsLanguageTag(tag))
                    {
                        counts.TryGetValue("code", out int code);
                        counts["code"] = code + 1;
                    }
                }
            }
            return counts;
        }

        static object CountsOf(string dbPath, int maxItems)
        {
            using var conn = OpenRead(dbPath);
            var (clips, images) = ClipboardStore.ReadCounts(conn);
            // `all` is what the list can show (MaxItems clips plus MaxItems images); clips/images stay the raw DB counts.
            return new { clips, images, all = Math.Min(clips + images, ClipboardStore.MainHistoryLimit(maxItems)) };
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
