using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Core;
using Clip.Host;
using Clip.Interop;
using Clip.UI;
using H.NotifyIcon;
using Microsoft.Win32;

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

            _notif = new NotificationWindow(_cfg);
            // Composition-root hooks: Host calls back into the app for the WPF theme and hotkey windows
            // instead of importing Clip.App (layering: Host -> Core|Interop only).
            ClipHost.ApplyThemeFromSettings = ApplyThemeFromSettings;
            ClipHost.RegisterHotkeys = RegisterV2Hotkeys;
            ClipHost.HotkeyRegistered = plain => (plain ? _hotkeyPlain : _hotkey) != null;
            // Settings' Preview shows the real toast at the real coordinates, not a picture of one.
            // Each click cycles short text -> long text -> table -> image, so every cap can be judged as-is.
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
                    });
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
                    });
                else if (step == 1)
                    _notif?.ShowFor(new ClipboardItem
                    {
                        Kind = "text",
                        Text = "This is a long copied paragraph. It should stretch the toast all the way to your Maximum width, then wrap onto the next visual line instead of stopping narrow.\nA second long line proves the wrap repeats and the toast keeps growing downward line by line.\nA third long line keeps pushing until the Maximum height stops it.\nA fourth line shows only when the height leaves room for it.\nA fifth line needs a taller toast still.\nA sixth line almost never shows; whatever does not fit ends in an ellipsis.",
                        AppName = Product,
                        WindowTitle = "Notification preview (long)",
                        CapturedAt = ClipboardItem.Stamp(),
                        SizeBytes = 640
                    });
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
                    }, CaptureService.ToastPreview(png));
                }
            }, message => _notif?.ShowMessage(message));
            // Both windows are topmost; activating the shell raises it above a toast still on screen.
            // Re-raise the toast after activation so a notification is never buried behind the main window.
            _shell.Activated += (s, e) => Dispatcher.BeginInvoke(new Action(() => _notif?.RaiseIfOnScreen()));
            _shell.ExitRequested += ExitV2;
            _shell.Closed += (s, e) =>
            {
                try
                {
                    // Each teardown step is best-effort: one failure must not leave the hidden process holding the mutex.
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
            // Both events fire on the capture thread: all clipboard, hashing, decode and DB work is already done there,
            // so the UI thread only receives the finished item. Background priority sits below Input: keys and the popup go first.
            _capture.Captured += (item, toastImage) =>
            {
                long queued = Stopwatch.GetTimestamp();
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    long waited = DiagLog.Ms(queued);
                    long start = Stopwatch.GetTimestamp();
                    using (DiagLog.Step("capture", "notify page", 20))
                        _shell?.NotifyCaptured(item);
                    if (!_cfg.Notification.Enabled) return;
                    if (ToastEcho.IsStale(waited)) { DiagLog.Write("toast", $"skipped stale toast for id {item.Id} ({item.Kind}): queued {waited} ms behind the UI thread"); return; }
                    using (DiagLog.Step("toast", "show " + item.Kind, long.MaxValue))
                        _notif?.ShowFor(item, toastImage);
                    DiagLog.Write("toast", $"queued for id {item.Id} ({item.Kind}): waited {waited} ms for the UI thread, built in {DiagLog.Ms(start)} ms");
                }));
            };
            _capture.Skipped += reason =>
            {
                DiagLog.Write("capture", "skipped: " + reason);
                string text = reason ?? "";
                long queued = Stopwatch.GetTimestamp();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    _shell?.NotifySkipped(reason);
                    if (!_cfg.Notification.Enabled) return;
                    long waited = DiagLog.Ms(queued);
                    if (ToastEcho.IsStale(waited)) { DiagLog.Write("toast", $"skipped stale message: queued {waited} ms behind the UI thread"); return; }
                    using (DiagLog.Step("toast", "show message", 0))
                        _notif?.ShowMessage(text);
                }));
            };
            _capture.Partial += reason =>
            {
                DiagLog.Write("capture", "partial: " + reason);
                string text = reason ?? "";
                long queued = Stopwatch.GetTimestamp();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (!_cfg.Notification.Enabled) return;
                    long waited = DiagLog.Ms(queued);
                    if (ToastEcho.IsStale(waited)) { DiagLog.Write("toast", $"skipped stale message: queued {waited} ms behind the UI thread"); return; }
                    using (DiagLog.Step("toast", "show message", 0))
                        _notif?.ShowMessage(text);
                }));
            };
            // A paste Clip injects is Clip's own clipboard write, not a new copy.
            ClipHost.SuppressCapture = seq => _capture?.Suppress(seq);

            // A damaged data page is only found on the first write: say so once and let the page drop stale rows.
            // Raised by capture after that save's Captured/Skipped event (already queued at Background), so the
            // ContextIdle action runs last and the notice is never overwritten by the capture card.
            _capture.CorruptionRecovered += () => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                _notif?.ShowMessage(ClipboardStore.CorruptionNotice);
                _shell?.NotifyCorruption();
            }));

            // The toast pays its first-show cost off the critical path, but ahead of the first capture toast
            // (Background); ApplicationIdle ran after it and left the first toast paying WPF Show().
            Dispatcher.BeginInvoke(new Action(() => _notif?.WarmHidden()), DispatcherPriority.Normal);

            // The constructor already moved a corrupt file aside: the tray must say where the history went.
            if (_store.RecoveredFromCorruption)
                Dispatcher.BeginInvoke(new Action(() => _notif?.ShowMessage(ClipboardStore.CorruptionNotice)),
                    DispatcherPriority.ApplicationIdle);

            RegisterV2Hotkeys();
            ListenForShow();
            WatchTheme();
            // A launch that lands silently in the tray is a mystery: name the hotkey on every cold start,
            // after the first idle. Never replace a corruption notice, a hotkey-conflict warning, or a
            // shell load-failure notice.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_store?.RecoveredFromCorruption == true || !_popupHotkeyOk || _shell?.LoadFailed == true) return;
                _notif?.ShowMessage($"{Product} is running. Press {_cfg.Hotkey} to open the list.");
            }));
        }

        /// <summary>Owns a named mutex; an abandoned one belonged to a crash, so this process takes it over.</summary>
        static bool Own(Mutex mutex)
        {
            try { return mutex.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        static void Release(Mutex mutex)
        {
            if (mutex == null) return;
            try { mutex.ReleaseMutex(); } catch { } // a mutex this process does not own: nothing to release
            mutex.Dispose();
        }

        /// <summary>A second launch pokes the running instance's listener; the window comes forward there.</summary>
        static void SignalRunningShell()
        {
            for (int i = 0; i < 60; i++)
            {
                if (EventWaitHandle.TryOpenExisting($"{Product}.V2.Show", out var signal))
                {
                    using (signal) signal.Set();
                    return;
                }
                Thread.Sleep(50); // the running instance may still be creating its listener
            }
        }

        void ListenForShow()
        {
            var thread = new Thread(() =>
            {
                while (_showSignal.WaitOne())
                {
                    try { Dispatcher.BeginInvoke(new Action(() => _shell?.ShowShell())); }
                    catch (InvalidOperationException) { return; } // shutting down
                }
            })
            { IsBackground = true, Name = "Clip v2 show" };
            thread.Start();
        }

        void RegisterV2Hotkeys()
        {
            _hotkey?.Dispose();
            _hotkeyPlain?.Dispose();
            _hotkey = null;
            _hotkeyPlain = null;
            _shell?.ClearHotkeyFailures();

            var popup = new HotKeyWindow(_cfg.Hotkey, () => _shell?.Toggle());
            var plain = new HotKeyWindow(_cfg.HotkeyPlain, () => _shell?.PasteLatestPlain());
            _popupHotkeyOk = popup.Registered; // the startup hint must not promise a hotkey that failed to register
            // Each binding reports its own failure: a taken Ctrl+Shift+V must never disable Alt+V.
            if (popup.Registered) _hotkey = popup;
            else
            {
                _shell?.NotifyHotkeyFailed(_cfg.Hotkey);
                _notif?.ShowMessage($"{_cfg.Hotkey} is already used by another app, so Clip cannot use it. Choose a different shortcut in Settings.");
                popup.Dispose();
            }
            if (plain.Registered) _hotkeyPlain = plain;
            else
            {
                _shell?.NotifyHotkeyFailed(_cfg.HotkeyPlain);
                _notif?.ShowMessage($"{_cfg.HotkeyPlain} is already used by another app, so Clip cannot use it. Choose a different shortcut in Settings.");
                plain.Dispose();
            }
        }

        void BuildV2Tray()
        {
            _tray = new TaskbarIcon
            {
                Icon = TrayIcon.Create(),
                ToolTipText = $"{Product}: clipboard history"
            };
            // A double-click raises a second mouse-up inside the OS double-click interval; toggling on both
            // would open then immediately close. Single click toggles at once, the second click is swallowed.
            _tray.TrayLeftMouseUp += (s, e) =>
            {
                long now = Environment.TickCount64;
                if (now - _lastTrayToggleTick < System.Windows.Forms.SystemInformation.DoubleClickTime) return;
                _lastTrayToggleTick = now;
                _shell?.Toggle();
            };
            _tray.TrayRightMouseUp += (s, e) => OpenV2TrayMenu();
            _tray.TrayKeyboardContextMenu += (s, e) => OpenV2TrayMenu();
            _tray.ForceCreate();
        }

        void OpenV2TrayMenu()
        {
            // Last known Start-on-login tick (the shell COM read is 0.5 s+); refresh it for the next open.
            bool login = Autostart.Known ?? true;
            _ = Autostart.ReadAsync();
            TrayMenu.Show(new TrayMenu.Item[]
            {
                new($"Open: {_cfg.Hotkey}", null, Enabled: false),
                new($"Show or hide {Product}", () => _shell?.Toggle()),
                new("Settings…", () => _shell?.ShowForSettings()),
                new("Notifications", () => { _cfg.Notification.Enabled = !_cfg.Notification.Enabled; SaveCfg(); },
                    Checked: _cfg.Notification.Enabled),
                new("Start on login", () =>
                {
                    bool want = !login;
                    Autostart.WriteAsync(want).ContinueWith(t =>
                    {
                        if (!(t.IsCompletedSuccessfully && t.Result))
                            DiagLog.Write("autostart", "tray write to " + (want ? "on" : "off") + " FAILED");
                    });
                }, Checked: login),
                // Same flag as Settings' switch: off stops the log writer and freeze watchdog threads.
                new("Diagnostic logs", () =>
                {
                    _cfg.DiagnosticLogs = !_cfg.DiagnosticLogs;
                    DiagLog.SetEnabled(_cfg.DiagnosticLogs);
                    SaveCfg();
                }, Checked: _cfg.DiagnosticLogs),
                new(null, null),
                new("Open data folder", () =>
                {
                    try { Process.Start(new ProcessStartInfo(Config.DataDir) { UseShellExecute = true }); }
                    catch (Exception) { _notif?.ShowMessage("Could not open the data folder."); }
                }),
                new("Open logs folder", () =>
                {
                    try
                    {
                        Directory.CreateDirectory(DiagLog.Folder);
                        Process.Start(new ProcessStartInfo(DiagLog.Folder) { UseShellExecute = true });
                    }
                    catch (Exception) { _notif?.ShowMessage("Could not open the logs folder."); }
                }),
                new("Exit", ExitV2),
            }, _cfg.Theme == "dark");
        }

        /// <summary>Persists the config through the single config.json writer; the snapshot carries the raw theme choice ("system" survives).</summary>
        void SaveCfg() => Config.SaveQueued(_cfg.Snapshot(_themeSetting)).ContinueWith(
            t => DiagLog.Write("config", "tray save FAILED " + t.Exception.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);

        /// <summary>Generated gradient PNG for the image-toast preview; cached, no test files needed.</summary>
    static byte[] _previewPng;

    static byte[] SamplePreviewPng()
    {
        if (_previewPng != null) return _previewPng;
        const int w = 640, h = 400;
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        int stride = w * 4;
        var px = new byte[h * stride];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                px[i] = (byte)(x * 255 / w);
                px[i + 1] = (byte)(y * 255 / h);
                px[i + 2] = (byte)(128 - x * 100 / w + y * 60 / h);
                px[i + 3] = 255;
            }
        wb.WritePixels(new Int32Rect(0, 0, w, h), px, stride, 0);
        wb.Freeze();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        _previewPng = ms.ToArray();
        return _previewPng;
    }

    /// <summary>Follows Windows light/dark while the setting is "system"; the page hears only real changes.</summary>
        void WatchTheme()
        {
            if (_themeSetting == "system") SystemEvents.UserPreferenceChanged += OnThemePreferenceChanged;
        }

        void OnThemePreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string resolved = ApplyTheme(_themeSetting);
                if (resolved == _cfg.Theme) return;
                _cfg.Theme = resolved;
                _shell?.NotifyThemeChanged(resolved);
            }));
        }

        static void BestEffort(string source, Action step)
        {
            try { step(); }
            catch (Exception ex) { LogCrash(source, ex); }
        }

        void ExitV2()
        {
            BestEffort("exit", () => DiagLog.Write("app", "exit requested")); // tray or Settings: proves the click arrived even if teardown later stalls
            // One failed cleanup must never skip the remaining steps or the shell close below.
            BestEffort("exit", () => { if (_themeSetting == "system") SystemEvents.UserPreferenceChanged -= OnThemePreferenceChanged; });
            BestEffort("exit", TrayMenu.Dispose);
            BestEffort("exit", () => { _hotkey?.Dispose(); _hotkey = null; });
            BestEffort("exit", () => { _hotkeyPlain?.Dispose(); _hotkeyPlain = null; });
            BestEffort("exit", () => { _capture?.Dispose(); _capture = null; });
            BestEffort("exit", () => { _tray?.Dispose(); _tray = null; });
            BestEffort("exit", () => { _notif?.Close(); _notif = null; });
            _shell?.AllowClose();
            _shell?.Close(); // Closed: store, mutexes and Shutdown; one path for every exit
        }
    }
}
