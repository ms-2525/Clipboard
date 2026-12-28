using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Clip.Core;
using Clip.Host;
using Clip.Interop;
using Clip.UI;

namespace Clip
{
    /// <summary>
    /// The tray app: the WebView2 shell is the product — one warm surface, the configured hotkey,
    /// live capture and the single-instance rules. --db &lt;path&gt; redirects the database;
    /// --data &lt;dir&gt; redirects the whole data folder (dev profile).
    /// </summary>
    public partial class App
    {
        ShellWindow _shell;
        EventWaitHandle _showSignal;
        bool _popupHotkeyOk;
        string _themeSetting;
        long _lastTrayToggleTick;

        void StartV2Shell(string[] args)
        {
            string dbPath = null;
            string dataDir = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--db", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    dbPath = args[++i];
                else if (string.Equals(args[i], "--data", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    dataDir = args[++i];
            }

            // One instance per machine: a second launch surfaces the running window instead of a second listener.
            _mutex = new Mutex(false, $"{Product}.V2");
            if (!Own(_mutex))
            {
                _mutex.Dispose();
                _mutex = null;
                SignalRunningShell();
                Shutdown();
                return;
            }
            // Own the named show event immediately: a second launch during the ~1 s WebView2 warm-up must not
            // find no listener and give up. AutoReset keeps its Set() until ListenForShow starts waiting.
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"{Product}.V2.Show");

            if (dataDir != null) Config.DataDirOverride = dataDir;
            _cfg = Config.Load();
            DiagLog.Start(Config.DataDir, Dispatcher.Thread.ManagedThreadId,
                ping => Dispatcher.BeginInvoke(DispatcherPriority.Send, ping), _cfg.DiagnosticLogs, new FreezeProbe(Dispatcher));
            DiagLog.Write("app", $"start {Product} {typeof(App).Assembly.GetName().Version} | {Environment.OSVersion} | {Environment.ProcessorCount} logical CPUs | " +
                $"maxItems {_cfg.MaxItems}, toast {(_cfg.Notification.Enabled ? "on" : "off")}, hotkey {_cfg.Hotkey}");
            // Older builds wrote an HKCU Run value; it becomes the visible Startup-folder shortcut once, and a
            // fresh install gets the shortcut written, so the tray tick and the Settings switch agree from the
            // first right-click. Shell COM is slow: all of it runs on the shared shortcut queue, never blocking start.
            // A dev profile (--data) never touches the real Startup shortcut or HKCU Run value.
            if (dataDir == null) Autostart.StartupAsync(_cfg.WasNew);
            ClipboardItem.ClockFormat = _cfg.TimeFormat == "12h" ? "h:mm tt" : "HH:mm";
            _themeSetting = _cfg.Theme;
            _cfg.Theme = ApplyTheme(_themeSetting); // memory only: the page needs light|dark, never "system"

            string db = Path.GetFullPath(dbPath ?? Path.Combine(Config.DataDir, "clip.db"));
            Directory.CreateDirectory(Path.GetDirectoryName(db));
            _store = new ClipboardStore(db);

            _notif = new ToastThread(_cfg);
            // Composition-root hooks: Host calls back into the app for the WPF theme and hotkey windows
            // instead of importing Clip.App (layering: Host -> Core|Interop only).
            ClipHost.ApplyThemeFromSettings = ApplyThemeFromSettings;
            ClipHost.RegisterHotkeys = RegisterV2Hotkeys;
            ClipHost.HotkeyRegistered = plain => (plain ? _hotkeyPlain : _hotkey) != null;
            // Settings' Preview shows the real toast at the real coordinates, not a picture of one.
            // Each click cycles short text -> long text -> table -> image, so every cap can be judged as-is.
            // Preview passes force: true so the visible sample still works while Notifications is off.
            // Shell paste failures are critical feedback (the shell may already be hidden): they call
            // ShowMessage directly with force, not Notify, so they still appear when Notifications is off.
            int previewStep = 0;
            _shell = new ShellWindow(_store, _cfg, db, () =>
            {
                int step = previewStep++ % 4;
                if (step == 2)
                {
                    // An Excel ledger copy (tab-separated cells): aligned columns, right-aligned amounts, and
                    // a "rows × columns" footer once the height cannot hold every row.
                    string ledger = "Date\tParticulars\tVch No.\tDebit\tCredit\r\n" +
                        "01-Apr-25\tBeing rent paid for the month of April 2025\t101\t25,000\t\r\n" +
                        "02-Apr-25\tSalary\t102\t1,20,000\t\r\n" +
                        "03-Apr-25\tSales to ABC Traders Pvt Ltd\t103\t\t3,45,600\r\n" +
                        "04-Apr-25\tElectricity\t104\t4,250\t\r\n" +
                        "05-Apr-25\tPurchase of stationery\t105\t1,850\t\r\n" +
                        "06-Apr-25\tReceived from XYZ Ltd\t106\t\t75,000\r\n" +
                        "07-Apr-25\tBank charges\t107\t236\t\r\n" +
                        "08-Apr-25\tGST payment\t108\t18,450\t\r\n" +
                        "09-Apr-25\tSales to PQR Enterprises\t109\t\t1,12,000\r\n" +
                        "10-Apr-25\tTelephone\t110\t1,199\t\r\n";
                    _notif?.ShowFor(new ClipboardItem
                    {
                        Kind = "text",
                        Text = ledger,
                        AppName = "Excel",
                        WindowTitle = "Notification preview (table)",
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = ledger.Length * 2
                    }, force: true);
                    return;
                }
                if (step == 0)
                    _notif?.ShowFor(new ClipboardItem
                    {
                        Kind = "text",
                        Text = "Lunch at noon",
                        AppName = Product,
                        WindowTitle = "Notification preview (short)",
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = 13
                    }, force: true);
                else if (step == 1)
                    _notif?.ShowFor(new ClipboardItem
                    {
                        Kind = "text",
                        Text = "This is a long copied paragraph. It should stretch the toast all the way to your Maximum width, then wrap onto the next visual line instead of stopping narrow.\nA second long line proves the wrap repeats and the toast keeps growing downward line by line.\nA third long line keeps pushing until the Maximum height stops it.\nA fourth line shows only when the height leaves room for it.\nA fifth line needs a taller toast still.\nA sixth line almost never shows; whatever does not fit ends in an ellipsis.",
                        AppName = Product,
                        WindowTitle = "Notification preview (long)",
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = 640
                    }, force: true);
                else
                {
                    byte[] png = SamplePreviewPng();
                    _notif?.ShowFor(new ClipboardItem
                    {
                        Kind = "image",
                        Image = png,
                        AppName = Product,
                        WindowTitle = "Notification preview (image)",
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = png.Length
                    }, CaptureService.ToastPreview(png), force: true);
                }
            }, message => _notif?.ShowMessage(message, force: true));
            // Both windows are topmost; activating the shell raises it above a toast still on screen.
            // Re-raise the toast after activation so a notification is never buried behind the main window.
            _shell.Activated += (s, e) => PostToUi(DispatcherPriority.Normal, () => _notif?.RaiseIfOnScreen());
            _shell.ExitRequested += ExitV2;
            _shell.Closed += (s, e) =>
            {
                try
                {
                    // Each teardown step is best-effort: one failure must not leave the hidden process holding the mutex.
                    BestEffort("shutdown", () => { _notif?.Close(); _notif = null; });
                    BestEffort("shutdown", () => _store?.Dispose());
                    _store = null;
                    BestEffort("shutdown", () => Config.FlushQueued());
                    BestEffort("shutdown", () => { DiagLog.Write("app", "exit"); DiagLog.Flush(); });
                }
                finally
                {
                    Release(_mutex);
                    Shutdown();
                }
            };

            BuildV2Tray();

            _capture = new CaptureService(_store, _cfg);
            // Both events fire on the capture thread: all clipboard, hashing, decode and DB work is already done there.
            // Page events still marshal to the UI at Background priority (below Input, so keys and the popup go first);
            // toasts go straight to ToastThread from the capture thread so a stalled UI thread can never delay them.
            _capture.Captured += (item, toastImage) =>
            {
                long queued = Stopwatch.GetTimestamp();
                PostToUi(DispatcherPriority.Background, () =>
                {
                    using (DiagLog.Step("capture", "notify page", 20))
                        _shell?.NotifyCaptured(item);
                });
                if (!_cfg.Notification.Enabled) return;
                // ToastThread logs "queued for id ..." only after ShowFor actually attempts a presentation.
                _notif?.ShowFor(item, toastImage, queued);
            };
            _capture.Skipped += reason =>
            {
                DiagLog.Write("capture", "skipped: " + reason);
                string text = reason ?? "";
                long queued = Stopwatch.GetTimestamp();
                PostToUi(DispatcherPriority.Background, () => _shell?.NotifySkipped(reason));
                if (!_cfg.Notification.Enabled) return;
                using (DiagLog.Step("toast", "show message", 0))
                    _notif?.ShowMessage(text, queued);
            };
            _capture.Partial += reason =>
            {
                DiagLog.Write("capture", "partial: " + reason);
                string text = reason ?? "";
                long queued = Stopwatch.GetTimestamp();
                if (!_cfg.Notification.Enabled) return;
                using (DiagLog.Step("toast", "show message", 0))
                    _notif?.ShowMessage(text, queued);
            };
            // A paste Clip injects is Clip's own clipboard write, not a new copy.
            ClipHost.SuppressCapture = seq => _capture?.Suppress(seq);

            // A damaged data page is only found on the first write: say so once and let the page drop stale rows.
            // Raised by capture after that save's Captured/Skipped event (already queued at Background), so the
            // ContextIdle action runs last and the notice is never overwritten by the capture card.
            _capture.CorruptionRecovered += () => PostToUi(DispatcherPriority.ContextIdle, () =>
            {
                Notify(ClipboardStore.CorruptionNotice);
                _shell?.NotifyCorruption();
            });
            // Start listening only once every handler is wired: an early copy must still reach the page and toast.
            _capture.Start();

            // The toast thread warms its window as its first dispatcher operation, ahead of any queued toast.

            // The constructor already moved a corrupt file aside: the tray must say where the history went.
            if (_store.RecoveredFromCorruption)
                PostToUi(DispatcherPriority.ApplicationIdle, () => Notify(ClipboardStore.CorruptionNotice));

            RegisterV2Hotkeys();
            ListenForShow();
            WatchTheme();
            // The page is built on demand (ShellWindow.ShowShell/Warm) so startup never pays for a hidden WebView2.
            // A launch that lands silently in the tray is a mystery: name the hotkey on every cold start,
            // after the first idle. Never replace a corruption notice, a hotkey-conflict warning, or a
            // shell load-failure notice.
            PostToUi(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_store?.RecoveredFromCorruption == true || !_popupHotkeyOk || _shell?.LoadFailed == true) return;
                Notify($"{Product} is running. Press {_cfg.Hotkey} to open the list.");
            });
        }
    }
}
