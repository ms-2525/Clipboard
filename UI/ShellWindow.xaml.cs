using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Clip.Core;
using Clip.Host;
using Clip.Interop;
using Microsoft.Web.WebView2.Core;

namespace Clip.UI
{
    /// <summary>
    /// The product shell: one WebView2, borderless 900x700, serving the embedded UI bundle (or
    /// UI\web\dist for a developer build, or the vite dev server when CLIP_WEB_URL is set)
    /// over https://clip.local/. The page never opens the DB itself;
    /// every read and write goes through <see cref="ClipHost"/>.
    /// </summary>
    public partial class ShellWindow : Window
    {
        const string HostName = "clip.local";
        const string StartFailureNotice = "Clip could not start its window. Details are saved in crash.log in the Clip data folder (tray menu > Open data folder).";
        /// <summary>Set on Closed so async warm-up continuations never touch the disposed browser or raise Ready.</summary>
        bool _closed;

        readonly ClipboardStore _store;
        readonly Config _cfg;
        readonly string _dbPath;
        /// <summary>Held by a host dialog (export now, confirmations later); see <see cref="ModalGate"/>.</summary>
        readonly ModalGate _modals = new ModalGate();
        readonly Action _previewToast;
        readonly Action<string> _notify;
        /// <summary>Settings' "Exit Clip" - the app wires the same exit the tray menu uses.</summary>
        internal event Action ExitRequested;
        readonly ForegroundWatch _foreground = new ForegroundWatch();
        /// <summary>True while the shell HWND is on screen. WPF IsVisible stays true: Window.Hide waits on the render thread.</summary>
        bool _shown;
        /// <summary>Set when the WebView2 surface cannot load; suppresses the startup "Clip is running" hint.</summary>
        internal bool LoadFailed { get; private set; }
        ClipHost _host;
        /// <summary>Set from CLIP_WEB_URL in a DEBUG build; the vite dev server origin the guard lets through.</summary>
        string _devUrl = null;

        public ShellWindow(ClipboardStore store, Config cfg, string dbPath, Action previewToast = null, Action<string> notify = null)
        {
            InitializeComponent();
            // Size and placement are resolved per monitor at show time (MonitorPlacement), against the work
            // area of the monitor the user is actually on — not the primary and not a fixed 900x700.
            Title = Assembly.GetEntryAssembly()?.GetName().Name ?? "Clip";
            _store = store;
            _cfg = cfg;
            _dbPath = dbPath;
            _previewToast = previewToast;
            _notify = notify;

            RefreshWebBackground();

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closed += OnClosed;
            Closing += OnClosing;
            // Same popup rule as the old Alt+V list: losing activation hides it, never closes it — unless a
            // host dialog took the activation, which is not the user clicking away.
            Deactivated += (s, e) =>
            {
                // A show from a hotkey/tray can fire Deactivated mid-activation; hiding there made the
                // popup vanish at once (the next hotkey was needed to see it).
                if (_warming || _showing || _modals.Open || !_shown) return;
                DiagLog.Write("shell", "hidden: another window took focus");
                HideShell();
            };
        }

        /// <summary>Matches the WebView2 native surface to the current App brush after a live theme swap.</summary>
        internal void RefreshWebBackground()
        {
            var app = TryFindResource("App") as SolidColorBrush;
            if (app != null)
                Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(app.Color.A, app.Color.R, app.Color.G, app.Color.B);
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // Next to the database it serves: a temp profile is deleted by cleaners and shared by every
                // Windows user, and two instances on one profile is the one WebView2 setup that fails outright.
                string profile = Path.Combine(Config.DataDir, "webview");
                Directory.CreateDirectory(profile);

                // CLIP_V2_DEBUG_PORT is a DEBUG-only CDP hook for verification; a Release build has no such path.
#if DEBUG
                string debugPort = Environment.GetEnvironmentVariable("CLIP_V2_DEBUG_PORT");
                var options = string.IsNullOrEmpty(debugPort)
                    ? null
                    : new CoreWebView2EnvironmentOptions("--remote-debugging-port=" + debugPort);
#else
                CoreWebView2EnvironmentOptions options = null;
#endif
                long stepStart = Environment.TickCount64;
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, profile, options);
                if (_closed) return;
                DiagLog.Write("shell", $"webview environment ready in {Environment.TickCount64 - stepStart} ms");
                stepStart = Environment.TickCount64;
                await Web.EnsureCoreWebView2Async(environment);
                if (_closed) return;
                DiagLog.Write("shell", $"webview controller ready in {Environment.TickCount64 - stepStart} ms");

                var settings = Web.CoreWebView2.Settings;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreDevToolsEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.IsZoomControlEnabled = false;
                settings.IsSwipeNavigationEnabled = false;

                Web.CoreWebView2.NavigationStarting += OnNavigationStarting;
                Web.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
                Web.CoreWebView2.NewWindowRequested += (s, args) => args.Handled = true;
                // Nothing in this product asks for a device or a download; deny both by default so a
                // compromised page cannot turn the shell into a permission prompt.
                Web.CoreWebView2.PermissionRequested += (s, args) => args.State = CoreWebView2PermissionState.Deny;
                Web.CoreWebView2.DownloadStarting += (s, args) => args.Cancel = true;
                // A crashed or hung page renderer would leave a blank window until restart: reload it.
                Web.CoreWebView2.ProcessFailed += (s, args) =>
                {
                    if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                        try { Web.CoreWebView2?.Reload(); } catch (Exception ex) { App.LogCrash("webview", ex); } // best effort; logged
                };

                if (_closed) return;
                _host = new ClipHost(Web, _store, _cfg, _dbPath, () => _foreground.Target, HideForPaste, ShowAfterPaste, _modals, _previewToast, () => ExitRequested?.Invoke(), _notify);

                // Dev loop (dev.cmd): a vite server with instant HMR instead of the bundle.
#if DEBUG
                _devUrl = (Environment.GetEnvironmentVariable("CLIP_WEB_URL") ?? "").Trim().TrimEnd('/');
#endif
                _host.DevOrigin = _devUrl;
#if DEBUG
                if (_devUrl.Length > 0)
                {
                    settings.AreDevToolsEnabled = true;
                    settings.AreBrowserAcceleratorKeysEnabled = true;
                    Web.Source = new Uri(_devUrl + "/", UriKind.Absolute);
                    return;
                }
#endif

                string webRoot = DeveloperWebRoot();
                if (webRoot != null)
                {
                    // A developer build runs the folder on disk so a web edit shows on the next launch.
                    Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        HostName, webRoot, CoreWebView2HostResourceAccessKind.DenyCors);
                }
                else if (EmbeddedWeb.ContainsKey("index.html"))
                {
                    // A published exe has no folder beside it: the bundle is served from memory.
                    Web.CoreWebView2.AddWebResourceRequestedFilter(
                        $"https://{HostName}/*", CoreWebView2WebResourceContext.All);
                    Web.CoreWebView2.WebResourceRequested += OnWebResourceRequested;
                }
                else
                {
                    // Only a build with neither a dist folder nor the embedded bundle lands here: a broken build,
                    // so the startup hint must not claim everything is fine. The self-check page still loads.
                    LoadFailed = true;
                    Web.NavigateToString(FallbackHtml);
                    return;
                }

                Web.Source = new Uri($"https://{HostName}/index.html");
            }
            catch (Exception ex)
            {
                if (_closed) return; // a disposed webview during teardown is expected, not a startup failure
                // A runtime-less machine has no browser at all; anything else (a locked profile, a broken
                // bundle host) used to wear the same message. Log the real one and say where it is.
                global::Clip.App.LogCrash("shell", ex);
                LoadFailed = true;
                Notice.Text = ex is WebView2RuntimeNotFoundException
                    ? "Clip needs Microsoft Edge WebView2 to show its window, and it is not installed. Install it from Microsoft, then start Clip again."
                    : StartFailureNotice;
                Notice.Visibility = Visibility.Visible;
                EndWarm(); // no frame will ever arrive; give the window its real show settings
            }
        }

        void OnSourceInitialized(object sender, EventArgs e)
        {
            // The popup needs WS_EX_TOPMOST (ACC-v2 P1): without it a visible shell buried by another app
            // makes Alt+V look dead because Toggle() hides instead of raising it.
            WindowChrome.Apply(this, topmost: true);
            _shellHwnd = new WindowInteropHelper(this).Handle;
            _foreground.Start(_shellHwnd);
            HwndSource.FromHwnd(_shellHwnd)?.AddHook(OnWindowMessage);
        }

        const int WM_ACTIVATE = 0x0006;
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_KEYMENU = 0xF100;

        IntPtr _shellHwnd;

        IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Releasing Alt+V lands a bare Alt on this window, which arms the system menu — then Down
            // opens Restore/Move/Size instead of moving selection. Borderless with no menu bar, so SC_KEYMENU
            // has no legitimate function; swallow it (Alt+F4/SC_CLOSE still works).
            if (msg == WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == SC_KEYMENU)
            {
                handled = true;
                return IntPtr.Zero;
            }
            // Resolve the previous app's class off the UI thread: GetClassName on a hung app froze the dispatcher.
            if (msg == WM_ACTIVATE && (int)wParam != 0 && lParam != hwnd)
                _foreground.Suggest(lParam);
            return IntPtr.Zero;
        }

        const int SwHide = 0;
        const int SwShow = 5;

        /// <summary>Shows the existing HWND without WPF Show/Hide, which wait on the render thread.</summary>
        void ShowShellNative()
        {
            if (_shellHwnd != IntPtr.Zero) NativeMethods.ShowWindow(_shellHwnd, SwShow);
            _shown = true;
            DiagLog.Write("shell", "visible");
        }

        /// <summary>
        /// The single hide path: every hide (hotkey, Esc, click-away, paste) funnels here so the keyboard
        /// never stays trapped in the hidden WebView2. Hands the foreground back only when the shell owned
        /// it; a click-away already moved the keys, and forcing a stale target would steal them.
        /// </summary>
        void HideShell()
        {
            if (!_shown && !_warming) return;
            IntPtr target = _foreground.Target;
            bool owned = _shellHwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == _shellHwnd;
            _shown = false;
            if (_shellHwnd != IntPtr.Zero)
                NativeMethods.ShowWindow(_shellHwnd, SwHide); // raw SW_HIDE: pixels go away without waiting on the render thread
            _lastHideUtc = DateTime.UtcNow;
            ArmHiddenReset();
            DiagLog.Write("shell", "hidden");
            // Normal activation only: an AttachThreadInput to a stuck app freezes the UI thread (log: 20 s).
            if (owned && target != IntPtr.Zero && target != _shellHwnd && NativeMethods.IsWindow(target))
                ForegroundApp.TryActivate(target);
        }

        /// <summary>Paste hides the window but keeps the WebView2 alive; the hotkey/show path brings it back.</summary>
        internal void HideForPaste() => HideShell();

        internal void ShowAfterPaste()
        {
            ShowShell();
        }

        /// <summary>
        /// The store moved an unreadable database aside mid-session: the page's rows no longer exist, so it
        /// reloads, and the tray toast carries the one sentence (<see cref="ClipboardStore.CorruptionNotice"/>).
        /// </summary>
        internal void NotifyCorruption()
        {
            Emit("corruptionRecovered", new { notice = ClipboardStore.CorruptionNotice });
            try { Web.CoreWebView2?.Reload(); }
            catch (InvalidOperationException) { } // browser already tearing down: the next launch starts clean
        }

        const string WebBundlePrefix = "clip.assets.web/";

        /// <summary>
        /// Every embedded bundle file by its in-bundle path ("index.html", "assets/app.js"). Built once
        /// from the assembly; today's dist is one inlined index.html, but a build with real asset files
        /// is served without touching this class.
        /// </summary>
        static readonly Dictionary<string, string> EmbeddedWeb = typeof(ShellWindow).Assembly
            .GetManifestResourceNames()
            .Where(name => name.StartsWith(WebBundlePrefix, StringComparison.Ordinal))
            .ToDictionary(
                name => name.Substring(WebBundlePrefix.Length).Replace('\\', '/'),
                name => name,
                StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The one rule for which page the shell shows: a developer build (running from a bin\ folder)
        /// prefers UI\web\dist on disk; every published exe serves the embedded bundle; only a build with
        /// neither shows the fallback page.
        /// </summary>
        static string DeveloperWebRoot()
        {
            if (AppContext.BaseDirectory.IndexOf(@"\bin\", StringComparison.OrdinalIgnoreCase) < 0) return null;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int depth = 0; dir != null && depth < 8; depth++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "UI", "web", "dist");
                if (File.Exists(Path.Combine(candidate, "index.html"))) return candidate;
            }
            return null;
        }

        /// <summary>Serves the embedded bundle; the page makes no outside requests, so every miss is a 404.</summary>
        void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            string path = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath).TrimStart('/');
            if (path.Length == 0) path = "index.html";

            if (!EmbeddedWeb.TryGetValue(path, out string resource))
            {
                e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                    null, 404, "Not Found", "Content-Type: text/plain; charset=utf-8");
                return;
            }

            using var stored = typeof(ShellWindow).Assembly.GetManifestResourceStream(resource);
            var bytes = new byte[stored.Length];
            stored.ReadExactly(bytes);
            e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                new MemoryStream(bytes), 200, "OK",
                $"Content-Type: {ContentType(path)}\nCache-Control: no-store");
        }

        static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".js" or ".mjs" => "text/javascript",
            ".css" => "text/css",
            ".ttf" => "font/ttf",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".ico" => "image/x-icon",
            ".json" => "application/json",
            _ => "application/octet-stream"
        };

        /// <summary>https://clip.local/ is the only address this window may show (plus the
        /// CLIP_WEB_URL dev origin); a redirect is not ours to follow.</summary>
        void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Uri)) return; // NavigateToString has no real address
            if (e.Uri.StartsWith($"https://{HostName}/", StringComparison.OrdinalIgnoreCase)) return;
            if (!string.IsNullOrEmpty(_devUrl) &&
                e.Uri.StartsWith(_devUrl + "/", StringComparison.OrdinalIgnoreCase)) return;
            if (e.Uri == "about:blank") return; // NavigateToString (the fallback page) lands here
            // data:/file:/http: are not this app's page and would still be able to reach the bridge's origin
            // check only by lying; refuse the navigation outright.
            e.Cancel = true;
        }

        void OnClosed(object sender, EventArgs e)
        {
            _closed = true;
            _foreground.Stop();
            try { _host?.Dispose(); }
            catch (Exception) { } // browser already torn down; nothing left to unsubscribe
            try { Web.Dispose(); }
            catch (Exception) { } // browser still starting up may refuse; the process owns nothing now
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            // The page owns Escape: it clears the search, dismisses the editor (discard prompt included)
            // or Settings, and only then asks the host to hide. Hiding here made every one of those
            // steps unreachable. A shell with no page bridge (a broken build) still gets a way out.
            if (e.Key == Key.Escape && _host == null)
            {
                HideShell();
                e.Handled = true;
            }
        }

        /// <summary>
        /// Shown only when the exe has neither the embedded bundle nor a developer dist folder (a broken
        /// build). It is deliberately a bridge self-check: the counts, tabs and first rows prove the page
        /// can reach the real store without any UI code.
        /// </summary>
        const string FallbackHtml = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:">
<title>Clip v2 - web build missing</title>
<style>
  body { margin: 0; padding: 32px; background: Canvas; color: CanvasText;
         font: 14px/1.5 "Segoe UI", system-ui, sans-serif; }
  h1 { margin: 0 0 8px; font-size: 22px; letter-spacing: -0.01em; }
  p { margin: 0 0 20px; color: GrayText; }
  #status { margin: 0 0 10px; color: CanvasText; font-family: Consolas, monospace; font-size: 12px; }
  #tabs { margin: 0 0 18px; color: CanvasText; font-size: 12px; }
  .row { display: flex; gap: 12px; align-items: center; padding: 10px 0;
         border-top: 1px solid color-mix(in srgb, CanvasText 12%, Canvas); }
  .row img { width: 48px; height: 48px; object-fit: cover; border-radius: 8px; background: ButtonFace; }
  .body { min-width: 0; }
  .head { color: GrayText; font-size: 11px; text-transform: uppercase; letter-spacing: 0.04em; }
  .text { color: CanvasText; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
</style>
</head>
<body>
  <h1>web build missing</h1>
  <p>UI\web\dist\index.html was not found, so the React app was not served. The host bridge is running.</p>
  <div id="status">bridge: connecting...</div>
  <div id="tabs"></div>
  <div id="items"></div>
  <script>
    const pending = new Map();
    let seq = 0;
    chrome.webview.addEventListener('message', e => {
      const m = e.data;
      const done = m && pending.get(m.id);
      if (done) { pending.delete(m.id); done(m); }
    });
    function call(method, params) {
      return new Promise((resolve, reject) => {
        const id = ++seq;
        pending.set(id, resolve);
        chrome.webview.postMessage({ id, method, params: params || {} });
        setTimeout(() => { if (pending.delete(id)) reject(new Error('timeout: ' + method)); }, 5000);
      });
    }
    (async () => {
      const status = document.getElementById('status');
      try {
        const response = await call('init');
        if (!response.ok) throw new Error(response.error);
        const data = response.result;
        status.textContent = `bridge OK - ${data.counts.clips} clips, ${data.counts.images} images, ${data.tabs.length} tabs`;
        document.getElementById('tabs').textContent =
          data.tabs.map(t => `${t.name} (${t.count})`).join('  /  ');
        const list = document.getElementById('items');
        const preview = data.items.slice(0, 8);
        const image = data.items.find(i => i.hasImage);
        if (image && !preview.some(i => i.id === image.id)) preview.push(image);
        for (const item of preview) {
          const row = document.createElement('div');
          row.className = 'row';
          if (item.hasImage) {
            const thumb = await call('getThumb', { id: item.id });
            if (thumb.ok && thumb.result) {
              const img = document.createElement('img');
              img.src = 'data:image/png;base64,' + thumb.result;
              row.append(img);
            }
          }
          const body = document.createElement('div');
          body.className = 'body';
          const head = document.createElement('div');
          head.className = 'head';
          head.textContent = `${item.kind} - ${item.app || 'Unknown'} - ${item.time || ''}`;
          const text = document.createElement('div');
          text.className = 'text';
          text.textContent = (item.text || '').slice(0, 240);
          body.append(head, text);
          row.append(body);
          list.append(row);
        }
      } catch (err) {
        status.textContent = 'bridge error: ' + err.message;
      }
    })();
  </script>
</body>
</html>
""";
    }
}
