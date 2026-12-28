using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Clip.Core;
using Clip.Host;
using Clip.Interop;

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
