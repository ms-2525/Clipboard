using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Clip.Host
{
    /// <summary>
    /// The typed page&lt;-&gt;host bridge. The page sends {id, method, params}; every reply is
    /// {id, ok:true, result} or {id, ok:false, error}. Protocol, clipboard commands and the store writer stay
    /// on the UI thread; list reads run on <see cref="ReadQueue"/> and only their finished replies come back.
    /// </summary>
    internal sealed partial class ClipHost : IDisposable
    {
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        readonly ClipboardStore _store;
        readonly Config _cfg;
        readonly WebView2 _web;
        readonly Dispatcher _dispatcher;
        readonly string _dbPath;
        readonly long _pinnedTabId;
        readonly ReadQueue _reads;
        readonly Func<IntPtr> _returnTarget;
        readonly Action _hide;
        readonly Action _show;
        readonly Action _previewToast;
        readonly ModalGate _modals;

        const string HostName = "clip.local";

        /// <summary>
        /// The vite dev-server origin, set only by a DEBUG build. A shipped shell has no second origin, so the
        /// bridge accepts its own page and nothing else.
        /// </summary>
        internal string DevOrigin { get; set; }

        /// <summary>
        /// <paramref name="returnTarget"/> is the last window that owned the foreground before the shell;
        /// <paramref name="hide"/> and <paramref name="show"/> keep the window itself out of this layer, and
        /// <paramref name="modals"/> is the gate the shell's auto-hide checks while a dialog is open.
        /// <paramref name="previewToast"/> shows the real notification at its real coordinates from Settings.
        /// </summary>
        public ClipHost(WebView2 web, ClipboardStore store, Config cfg, string dbPath,
            Func<IntPtr> returnTarget, Action hide, Action show, ModalGate modals, Action previewToast = null)
        {
            _web = web;
            _store = store;
            _cfg = cfg;
            _dbPath = dbPath;
            _returnTarget = returnTarget;
            _hide = hide;
            _show = show;
            _modals = modals;
            _previewToast = previewToast;
            _dispatcher = web.Dispatcher;
            _pinnedTabId = store.PinnedTabId;
            _reads = new ReadQueue();
            LoadSettings();
            _web.CoreWebView2.WebMessageReceived += OnMessage;
        }

        // ---- dispatch -------------------------------------------------------------------------

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Only the shell's own page may call the bridge (plus the dev server in a developer build and the
            // no-bundle fallback). A navigation, a stray frame or an injected data: page has no business here.
            string source = e.Source ?? "";
            bool ours = source.StartsWith($"https://{HostName}/", StringComparison.OrdinalIgnoreCase)
                || source.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(DevOrigin) && source.StartsWith(DevOrigin, StringComparison.OrdinalIgnoreCase));
            if (!ours) return;
            string raw = e.WebMessageAsJson;
            // WebView2 raises this on the UI thread already; Invoke keeps the store's thread rule explicit
            // and turns a future off-thread callback into a queued one instead of a crash.
            _dispatcher.Invoke(() => Dispatch(raw));
        }

        void Dispatch(string raw)
        {
            string id = "null";
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                // JSON can hold any top-level value; a non-object gets an explicit refusal instead of a
                // silently dropped request whose promise never settles.
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Reply(Error("null", new ArgumentException("message must be a JSON object")));
                    return;
                }
                if (root.TryGetProperty("id", out var idElement)) id = idElement.GetRawText();
                if (!root.TryGetProperty("method", out var methodElement)) throw new ArgumentException("method required");
                string method = methodElement.GetString();
                var p = root.TryGetProperty("params", out var paramsElement) ? paramsElement : default;

                // These can load thousands of rows or multi-MB blobs; queueing returns from the UI thread
                // immediately. Params are read inside Queue while the JsonDocument is still alive; the queued
                // closure holds plain values.
                if (method == "init" || method == "getItems" || method == "search"
                    || method == "getItem" || method == "getItemPreview" || method == "getThumb" || method == "getImage")
                {
                    Queue(method, id, p);
                    return;
                }

                // Paste hides the window and must answer after the target app has focus again, so it owns its
                // own timer and reply instead of the synchronous reply below.
                if (method == "paste")
                {
                    BeginPaste(id, p);
                    return;
                }

                // OCR takes seconds on a big screenshot; run it on a worker and reply when it lands.
                if (method == "reOcr")
                {
                    BeginReOcr(id, p);
                    return;
                }

                object result = Invoke(method, p);
                Reply(Ok(id, result));
            }
            catch (Exception ex)
            {
                Reply(Error(id, ex));
            }
        }

        object Invoke(string method, JsonElement p)
        {
            switch (method)
            {
                // Single-row reads run on the reader thread (see Queue): a sync call here would mean the
                // page asked twice. Keep the throw so a misrouted call fails loudly instead of hitching the UI.
                case "getItem":
                case "getItemPreview":
                case "getThumb":
                case "getImage":
                    throw new InvalidOperationException(method + " must be queued, not invoked");

                case "copy":
                {
                    long id = Long(p, "id");
                    bool plain = Bool(p, "plain");
                    // The page's paste fallback lands here too: name the real reason, not a clipboard error.
                    if (plain && _store.GetImage(id) != null && string.IsNullOrEmpty(_store.GetText(id)))
                        return new { copied = false, error = NoPlainTextError };
                    // No reorder, no toast, no "copied": the page shows the failure instead of the user's
                    // next Ctrl+V pasting whatever the clipboard held before.
                    if (!CopyToClipboard(_store, id, plain))
                        return new { copied = false, error = PasteInjector.ClipboardWriteError };
                    TouchAndNotify(id);
                    return new { copied = true };
                }

                case "export":
                    return Export(p);

                case "saveConfig":
                    return SaveConfig(p);

                case "getConfig":
                    return GetConfig(p);

                case "saveEditor":
                    return SaveEditor(p);

                case "clearHistory":
                    return ClearHistory(p);

                case "storageUsage":
                    return StorageUsage(p);

                case "counts":
                    return Counts();

                case "delete":
                    return Delete(p);

                case "restore":
                    return Restore(p);

                case "togglePin":
                    return TogglePin(p);

                case "moveToTab":
                    return MoveToTab(p);

                case "listTabs":
                    return ListTabs(p);

                case "createTab":
                    return CreateTab(p);

                case "renameTab":
                    return RenameTab(p);

                case "deleteTab":
                    return DeleteTab(p);

                case "reorderTabs":
                    return ReorderTabs(p);

                case "hide":
                    _hide();
                    return new { hidden = true };

                case "show":
                    _show();
                    return new { shown = true };

                case "previewNotification":
                    // The owner sees the real toast, at the real coordinates, with his current settings.
                    _previewToast?.Invoke();
                    return new { shown = _previewToast != null };

                default:
                    throw new InvalidOperationException("unknown method: " + method);
            }
        }

        // ---- deferred reads -------------------------------------------------------------------

        /// <summary>Reads params on the UI thread, then lets <see cref="_reads"/> do every row read and tag pass.</summary>
        void Queue(string method, string id, JsonElement p)
        {
            int maxItems = _cfg.MaxItems;
            switch (method)
            {
                case "init":
                {
                    // Counting and the tab strip are index-only and sub-millisecond; only the page is deferred.
                    var counts = Counts();
                    var tabs = Tabs();
                    var config = ConfigDto();
                    _reads.Post(() => Finish(id, () => new
                    {
                        counts,
                        tabs,
                        config,
                        items = ReadPage(_dbPath, _pinnedTabId, maxItems, null, 0, 200, null, 0).Items
                    }));
                    return;
                }

                case "getItems":
                {
                    long? tabId = Tab(p);
                    int offset = Int(p, "offset", 0);
                    int limit = Int(p, "limit", 200);
                    string query = String(p, "query");
                    // A query's total comes from its hits on the worker; an unfiltered page needs one cheap count.
                    int total = string.IsNullOrWhiteSpace(query) ? Total(tabId) : 0;
                    _reads.Post(() => Finish(id, () =>
                        ReadPage(_dbPath, _pinnedTabId, maxItems, tabId, offset, limit, query, total)));
                    return;
                }

                case "search":
                {
                    long? tabId = Tab(p);
                    int offset = Int(p, "offset", 0);
                    int limit = Int(p, "limit", 200);
                    string query = String(p, "query");
                    _reads.Post(() => Finish(id, () =>
                        ReadSearch(_dbPath, _pinnedTabId, maxItems, tabId, offset, limit, query)));
                    return;
                }

                case "getItem":
                {
                    long itemId = Long(p, "id");
                    string db = _dbPath;
                    _reads.Post(() => Finish(id, () =>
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
                                if (h2 == null && r2 == null) throw new ArgumentException("no clip with id " + itemId);
                            }
                        }
                        var (html, rtf) = ReadRichAt(db, itemId);
                        var meta = ReadMetaAt(db, new List<long> { itemId });
                        meta.TryGetValue(itemId, out var info);
                        return new
                        {
                            text,
                            html,
                            rtf,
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
                    _reads.Post(() => Finish(id, () =>
                    {
                        string full = ReadTextAt(db, itemId);
                        if (full == null) throw new ArgumentException("no clip with id " + itemId);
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
                    _reads.Post(() => Finish(id, () =>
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
                    _reads.Post(() => Finish(id, () =>
                    {
                        var (_, image) = ReadImageAt(db, itemId);
                        return image == null ? null : Convert.ToBase64String(image);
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
                json = Ok(id, read());
            }
            catch (Exception ex)
            {
                json = Error(id, ex); // one reply per request, including a failed one
            }
            OnUi(() => Reply(json));
        }

        static string Ok(string id, object result) =>
            "{\"id\":" + id + ",\"ok\":true,\"result\":" + JsonSerializer.Serialize(result, Json) + "}";

        static string Error(string id, Exception ex) =>
            "{\"id\":" + id + ",\"ok\":false,\"error\":" + JsonSerializer.Serialize(ex.Message, Json) + "}";

        void OnUi(Action action)
        {
            try { _dispatcher.BeginInvoke(action); }
            catch (InvalidOperationException)
            {
                // The dispatcher is shutting down: the window that would read this reply is gone.
            }
        }

        // ---- UI-thread helpers ----------------------------------------------------------------

        int Total(long? tabId)
        {
            if (!tabId.HasValue)
            {
                var (clips, images) = _store.Counts();
                // The page and the search must agree on scope: main history is the newest Config.MaxItems rows.
                return Math.Min(clips + images, Math.Max(1, _cfg.MaxItems));
            }
            foreach (var tab in _store.ListTabs())
                if (tab.id == tabId.Value) return tab.count;
            return 0;
        }

        object Counts()
        {
            var (clips, images) = _store.Counts();
            // `all` is what the list can show (the page caps at MaxItems); clips/images stay the raw DB counts.
            return new { clips, images, all = Math.Min(clips + images, Math.Max(1, _cfg.MaxItems)) };
        }

        object Tabs() => _store.ListTabs()
            .Select(t => new { id = t.id, name = t.name, kind = t.kind, count = t.count })
            .ToList();

        /// <summary>Single-row metadata (getItem only; pages read it on the reader thread). No handle is kept.</summary>
        Dictionary<long, ItemMeta> Meta(List<long> ids) => ReadMetaAt(_dbPath, ids);

        void Reply(string json)
        {
            try { _web.CoreWebView2?.PostWebMessageAsJson(json); }
            catch (InvalidOperationException)
            {
                // The browser is tearing down; a reply that cannot be delivered has no reader anyway.
            }
        }

        // ---- params ---------------------------------------------------------------------------

        static bool TryParam(JsonElement p, string name, out JsonElement value)
        {
            value = default;
            return p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out value);
        }

        static string String(JsonElement p, string name)
        {
            if (!TryParam(p, name, out var v) || v.ValueKind != JsonValueKind.String) return null;
            return v.GetString();
        }

        static int Int(JsonElement p, string name, int fallback)
        {
            if (!TryParam(p, name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
            return int.TryParse(v.GetString(), out int n) ? n : fallback;
        }

        static bool Bool(JsonElement p, string name)
        {
            if (!TryParam(p, name, out var v)) return false;
            return v.ValueKind == JsonValueKind.True;
        }

        static long Long(JsonElement p, string name)
        {
            if (!TryParam(p, name, out var v)) throw new ArgumentException(name + " required");
            if (v.ValueKind == JsonValueKind.Number) return v.GetInt64();
            if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out long n)) return n;
            throw new ArgumentException(name + " must be a number");
        }

        static long? Tab(JsonElement p)
        {
            if (!TryParam(p, "tabId", out var v) || v.ValueKind == JsonValueKind.Null) return null;
            long id = v.ValueKind == JsonValueKind.Number ? v.GetInt64()
                : long.TryParse(v.GetString(), out long n) ? n : 0;
            return id > 0 ? id : (long?)null; // 0/null both mean the main history
        }

        public void Dispose()
        {
            _reads.Dispose();
            var core = _web.CoreWebView2;
            if (core != null) core.WebMessageReceived -= OnMessage;
        }
    }
}
