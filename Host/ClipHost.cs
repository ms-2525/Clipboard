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
    /// {id, ok:true, result} or {id, ok:false, error}. Protocol and the store writer stay
    /// on the UI thread; list reads run on <see cref="ReadQueue"/>, copy/paste answer async,
    /// and only their finished replies come back.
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
        readonly Action _exit;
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
            Func<IntPtr> returnTarget, Action hide, Action show, ModalGate modals, Action previewToast = null, Action exit = null)
        {
            _exit = exit;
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
                using var step = DiagLog.Step("bridge", method, 30);

                // These can load thousands of rows or multi-MB blobs; queueing returns from the UI thread
                // immediately. Params are read inside Queue while the JsonDocument is still alive; the queued
                // closure holds plain values.
                if (method == "init" || method == "getItems" || method == "search"
                    || method == "getItem" || method == "getItemPreview" || method == "getThumb" || method == "getImage"
                    || method == "getImagePreview" || method == "counts" || method == "listTabs")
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

                // Copy hides first and answers when the write lands, so a busy clipboard never stalls input.
                if (method == "copy")
                {
                    BeginCopy(id, p);
                    return;
                }

                if (method == "copyText")
                {
                    BeginCopyText(id, p);
                    return;
                }

                if (method == "copyImage")
                {
                    BeginCopyImage(id, p);
                    return;
                }

                // OCR takes seconds on a big screenshot; run it on a worker and reply when it lands.
                if (method == "reOcr")
                {
                    BeginReOcr(id, p);
                    return;
                }

                // The Startup-folder shortcut and config.json are disk work antivirus can hold for seconds:
                // settings apply in memory here and reply when the worker has written (ClipHost.SaveConfig.cs).
                if (method == "saveConfig")
                {
                    BeginSaveConfig(id, p);
                    return;
                }

                if (method == "getConfig")
                {
                    BeginGetConfig(id);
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
                case "getImagePreview":
                    throw new InvalidOperationException(method + " must be queued, not invoked");

                case "export":
                    return Export(p);

                case "saveEditor":
                    return SaveEditor(p);

                case "clearHistory":
                    return ClearHistory(p);

                case "storageUsage":
                    return StorageUsage(p);

                case "openDataFolder":
                    return OpenDataFolder(p);

                case "openLink":
                    return OpenLink(p);

                case "delete":
                    return Delete(p);

                case "restore":
                    return Restore(p);

                case "togglePin":
                    return TogglePin(p);

                case "moveToTab":
                    return MoveToTab(p);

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

                case "exit":
                    // Queued, not run here: exit disposes this WebView, which must not happen inside its own message callback.
                    if (_exit != null) OnUi(_exit);
                    return new { exiting = _exit != null };

                case "log":
                    // The page's batched diagnostic lines (keys, tabs, search, paste timings) join the host log.
                    if (TryParam(p, "lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                        foreach (var line in lines.EnumerateArray())
                            if (line.ValueKind == JsonValueKind.String) DiagLog.Write("page", line.GetString());
                    return new { };

                case "previewNotification":
                    // The owner sees the real toast, at the real coordinates, with the sliders as they stand
                    // now (saved or not): the draft is applied for this one toast — it sizes itself
                    // synchronously in ShowFor — and the saved values come straight back.
                    var n = _cfg.Notification;
                    var saved = (n.Width, n.Height, n.MaxLines, n.DurationMs, n.Position, n.MainMonitorOnly);
                    try
                    {
                        ApplyNotification(p);
                        _previewToast?.Invoke();
                    }
                    finally { (n.Width, n.Height, n.MaxLines, n.DurationMs, n.Position, n.MainMonitorOnly) = saved; }
                    return new { shown = _previewToast != null };

                default:
                    throw new InvalidOperationException("unknown method: " + method);
            }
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

        // ---- store helpers (thread-safe; the reader thread calls them too) ----------------------------------------------------------------

        int Total(long? tabId)
        {
            if (!tabId.HasValue)
            {
                var (clips, images) = _store.Counts();
                // The page and the search must agree on scope: main history is the newest ClipboardStore.MainHistoryLimit(MaxItems) rows.
                return Math.Min(clips + images, ClipboardStore.MainHistoryLimit(_cfg.MaxItems));
            }
            foreach (var tab in _store.ListTabs())
                if (tab.id == tabId.Value) return tab.count;
            return 0;
        }

        object Counts()
        {
            var (clips, images) = _store.Counts();
            // `all` is what the list can show (MaxItems clips plus MaxItems images); clips/images stay the raw DB counts.
            return new { clips, images, all = Math.Min(clips + images, ClipboardStore.MainHistoryLimit(_cfg.MaxItems)) };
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
