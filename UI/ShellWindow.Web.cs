using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Clip.Core;
using Clip.Host;
using Microsoft.Web.WebView2.Core;

namespace Clip.UI
{
    /// <summary>
    /// WebView2 startup, the embedded bundle and dev-folder resource serving, and the navigation guard.
    /// </summary>
    public partial class ShellWindow
    {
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
                        try { Web.CoreWebView2?.Reload(); } catch (Exception ex) { global::Clip.App.LogCrash("webview", ex); } // best effort; logged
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
    }
}
