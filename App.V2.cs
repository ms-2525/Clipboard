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
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Clip
{
    /// <summary>
    /// The tray app: the WebView2 shell is the product — one warm surface, the configured hotkey,
    /// live capture and the single-instance rules. --db &lt;path&gt; redirects the database.
    /// </summary>
    public partial class App
    {
        ShellWindow _shell;
        EventWaitHandle _showSignal;
        string _themeSetting;
        Window _trayHost;
        // Cached tray menu + rows: built once, ticks refreshed per open. Rebuilding the
        // menu and a new host Window on every right-click was the open latency.
        ContextMenu _trayMenu;
        MenuItem _trayHeader;
        MenuItem _trayNotes;
        MenuItem _trayLogin;
        int _trayLoginClicks; // UI thread; bumped by each tray click so a stale background read never reverts it
        MenuItem _trayLogs;

        void StartV2Shell(string[] args)
        {
            string dbPath = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--db", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    dbPath = args[++i];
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

            _cfg = Config.Load();
            DiagLog.Start(Config.DataDir, Dispatcher.Thread.ManagedThreadId,
                ping => Dispatcher.BeginInvoke(DispatcherPriority.Send, ping), _cfg.DiagnosticLogs, new FreezeProbe(Dispatcher));
            DiagLog.Write("app", $"start {Product} {typeof(App).Assembly.GetName().Version} | {Environment.OSVersion} | {Environment.ProcessorCount} logical CPUs | " +
                $"maxItems {_cfg.MaxItems}, toast {(_cfg.Notification.Enabled ? "on" : "off")}, hotkey {_cfg.Hotkey}");
            // Older builds wrote an HKCU Run value; it becomes the visible Startup-folder shortcut once, and a
            // fresh install gets the shortcut written, so the tray tick and the Settings switch agree from the
            // first right-click. Shell COM is slow: all of it runs on the shared shortcut queue, never blocking start.
            Autostart.StartupAsync(_cfg.WasNew);
            ClipboardItem.ClockFormat = _cfg.TimeFormat == "12h" ? "h:mm tt" : "HH:mm";
            _themeSetting = _cfg.Theme;
            _cfg.Theme = ApplyTheme(_themeSetting); // memory only: the page needs light|dark, never "system"

            string db = Path.GetFullPath(dbPath ?? Path.Combine(Config.DataDir, "clip.db"));
            Directory.CreateDirectory(Path.GetDirectoryName(db));
            _store = new ClipboardStore(db);

            _notif = new NotificationWindow(_cfg);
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
                    });
                }
            });
            _shell.Closed += (s, e) =>
            {
                _store?.Dispose();
                _store = null;
                Config.FlushQueued();
                DiagLog.Write("app", "exit");
                DiagLog.Flush();
                Release(_mutex);
                Shutdown();
            };

            BuildV2Tray();
            _shell.Warm();

            _capture = new CaptureService(_store, _cfg);
            // Both events fire on the capture thread: all clipboard, hashing, decode and DB work is already done there,
            // so the UI thread only receives the finished item. Background priority sits below Input: keys and the popup go first.
            _capture.Captured += (item, toastImage) =>
            {
                long queued = Stopwatch.GetTimestamp();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    long waited = DiagLog.Ms(queued);
                    long start = Stopwatch.GetTimestamp();
                    using (DiagLog.Step("capture", "notify page", 20))
                        _shell?.NotifyCaptured(item);
                    if (!_cfg.Notification.Enabled) return;
                    using (DiagLog.Step("toast", "show " + item.Kind, long.MaxValue))
                        _notif?.ShowFor(item, toastImage);
                    DiagLog.Write("toast", $"shown for id {item.Id} ({item.Kind}): waited {waited} ms for the UI thread, built in {DiagLog.Ms(start)} ms");
                }));
            };
            _capture.Skipped += reason =>
            {
                DiagLog.Write("capture", "skipped: " + reason);
                string text = reason ?? "";
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    _shell?.NotifySkipped(reason);
                    if (!_cfg.Notification.Enabled) return;
                    using (DiagLog.Step("toast", "show message", 0))
                        _notif?.ShowMessage(text);
                }));
            };
            // A paste Clip injects is Clip's own clipboard write, not a new copy.
            ClipHost.SuppressCapture = seq => _capture?.Suppress(seq);

            // A damaged data page is only found on the first write: say so once and let the page drop stale rows.
            _store.CorruptionRecovered += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _notif?.ShowMessage(ClipboardStore.CorruptionNotice);
                _shell?.NotifyCorruption();
            }));

            // The toast pays its first-show cost off the critical path.
            Dispatcher.BeginInvoke(new Action(() => _notif?.WarmHidden()), DispatcherPriority.ApplicationIdle);

            // The constructor already moved a corrupt file aside: the tray must say where the history went.
            if (_store.RecoveredFromCorruption)
                Dispatcher.BeginInvoke(new Action(() => _notif?.ShowMessage(ClipboardStore.CorruptionNotice)),
                    DispatcherPriority.ApplicationIdle);

            // A launch that lands silently in the tray is a mystery: once the shell is fully
            // loaded, name the hotkey. It fires from Ready on every cold start, never during startup.
            _shell.Ready += () => _notif?.ShowMessage(
                $"{Product} is running. Press {_cfg.Hotkey} to open the list.");

            RegisterV2Hotkeys();
            ListenForShow();
            WatchTheme();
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
            for (int i = 0; i < 10; i++)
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
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"{Product}.V2.Show");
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

            var popup = new HotKeyWindow(_cfg.Hotkey, () => _shell?.Toggle());
            var plain = new HotKeyWindow(_cfg.HotkeyPlain, () => _shell?.PasteLatestPlain());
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
            _tray.TrayLeftMouseUp += (s, e) => _shell?.Toggle();
            _tray.TrayMouseDoubleClick += (s, e) => _shell?.Toggle();
            _tray.TrayRightMouseUp += (s, e) => OpenV2TrayMenu();
            _tray.TrayKeyboardContextMenu += (s, e) => OpenV2TrayMenu();
            _tray.ForceCreate();
            // Warm the cached menu + host off the click path so the first right-click is fast too.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                EnsureTrayMenu();
                EnsureTrayHost();
            }));
        }

        void EnsureTrayMenu()
        {
            if (_trayMenu != null) return;
            // Native menu: Windows renders it in the system font, so there is no custom font to blur.
            var menu = new ContextMenu { StaysOpen = false };
            _trayHeader = new MenuItem { Header = $"Open: {_cfg.Hotkey}", IsEnabled = false };
            menu.Items.Add(_trayHeader);
            AddTrayItem(menu, $"Show or hide {Product}", () => _shell?.Toggle());
            AddTrayItem(menu, "Settings\u2026", () => _shell?.ShowForSettings());
            _trayNotes = new MenuItem { Header = "Notifications", IsCheckable = true, IsChecked = _cfg.Notification.Enabled };
            _trayNotes.Click += (s, e) =>
            {
                _cfg.Notification.Enabled = _trayNotes.IsChecked;
                SaveCfg();
            };
            menu.Items.Add(_trayNotes);
            _trayLogin = new MenuItem { Header = "Start on login", IsCheckable = true, IsChecked = true };
            _trayLogin.Click += (s, e) =>
            {
                bool want = _trayLogin.IsChecked;
                _trayLoginClicks++; // a refresh still in flight must not undo this click
                Autostart.WriteAsync(want).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && t.Result) return;
                    DiagLog.Write("autostart", "tray write to " + (want ? "on" : "off") + " FAILED");
                    Dispatcher.BeginInvoke(() => _trayLogin.IsChecked = Autostart.Known ?? !want);
                });
            };
            menu.Items.Add(_trayLogin);
            // Same flag as Settings' switch: off stops the log writer and freeze watchdog threads.
            _trayLogs = new MenuItem { Header = "Diagnostic logs", IsCheckable = true, IsChecked = _cfg.DiagnosticLogs };
            _trayLogs.Click += (s, e) =>
            {
                _cfg.DiagnosticLogs = _trayLogs.IsChecked;
                DiagLog.SetEnabled(_trayLogs.IsChecked);
                SaveCfg();
            };
            menu.Items.Add(_trayLogs);
            menu.Items.Add(new System.Windows.Controls.Separator());
            AddTrayItem(menu, "Open data folder", () =>
            {
                try { Process.Start(new ProcessStartInfo(Config.DataDir) { UseShellExecute = true }); }
                catch (Exception) { _notif?.ShowMessage("Could not open the data folder."); }
            });
            AddTrayItem(menu, "Open logs folder", () =>
            {
                try
                {
                    Directory.CreateDirectory(DiagLog.Folder);
                    Process.Start(new ProcessStartInfo(DiagLog.Folder) { UseShellExecute = true });
                }
                catch (Exception) { _notif?.ShowMessage("Could not open the logs folder."); }
            });
            AddTrayItem(menu, "Exit", ExitV2);
            // Hide the host on dismiss so the next open re-Shows it instead of paying for a new Window.
            menu.Closed += (s, e) => { try { _trayHost?.Hide(); } catch { } };
            _trayMenu = menu;
        }

        void EnsureTrayHost()
        {
            if (_trayHost != null) return;
            var host = new Window
            {
                Width = 1,
                Height = 1,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = true,
            };
            // One Deactivated handler for the life of the host: an outside click closes the cached menu.
            host.Deactivated += (s, e) => { try { if (_trayMenu != null) _trayMenu.IsOpen = false; } catch { } };
            _trayHost = host;
            // Create the HWND now (idle) so the click path never pays for it.
            try { new System.Windows.Interop.WindowInteropHelper(_trayHost).EnsureHandle(); } catch { }
        }

        void OpenV2TrayMenu()
        {
            EnsureTrayMenu();
            EnsureTrayHost();
            // Rows only: the structure is cached, the ticks are re-read on every open. Header (hotkey may have
            // changed) + in-memory flags are free. The Startup shortcut read is shell COM (0.5 s+ on a slow
            // laptop): the menu opens at once with the last known tick and the fresh read corrects it if it differs.
            _trayHeader.Header = $"Open: {_cfg.Hotkey}";
            _trayNotes.IsChecked = _cfg.Notification.Enabled;
            if (Autostart.Known is bool known) _trayLogin.IsChecked = known;
            int clicks = _trayLoginClicks;
            Autostart.ReadAsync().ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    Dispatcher.BeginInvoke(() => { if (clicks == _trayLoginClicks) _trayLogin.IsChecked = t.Result; });
            });
            _trayLogs.IsChecked = _cfg.DiagnosticLogs;
            OpenTrayMenuAtCursor(_trayMenu);
        }

        /// <summary>Persists the config through the single config.json writer; the snapshot carries the raw theme choice ("system" survives).</summary>
        void SaveCfg() => Config.SaveQueued(_cfg.Snapshot(_themeSetting)).ContinueWith(
            t => DiagLog.Write("config", "tray save FAILED " + t.Exception.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);

        /// <summary>Both trays open at the cursor; Win11 refused H.NotifyIcon's own routing.</summary>
        void OpenTrayMenuAtCursor(ContextMenu menu)
        {
            // The menu belongs to the monitor under the cursor. Land the 1px host there first so the DIP
            // coordinates below are interpreted at that monitor's scale — cursor pixels divided by a
            // different monitor's scale (the old bug) put the menu off the cursor on a mixed-DPI setup.
            var target = MonitorPlacement.Cursor();
            double scale = target.Scale;
            var cursor = System.Windows.Forms.Cursor.Position;
            // The tray icon sits ON the taskbar, so the cursor is outside the work area. Anchor at the cursor
            // clamped into the work area: the menu then stands on the taskbar's edge instead of covering it
            // (measured: the old cursor-point anchor overlapped a bottom taskbar by 43 px at 150 %).
            double dipX = Math.Clamp(cursor.X, target.WorkLeft, target.WorkLeft + target.WorkWidth) / scale;
            double dipY = Math.Clamp(cursor.Y, target.WorkTop, target.WorkTop + target.WorkHeight) / scale;
            // An unparented menu never takes foreground, so outside clicks and Esc go to the
            // app below and WPF light-dismiss never fires. The cached 1px helper owns foreground instead.
            // Reused across opens (Hide on Closed): no new Window, no new HWND, no re-registration.
            var host = _trayHost;
            // One right-click raises BOTH TrayRightMouseUp and TrayKeyboardContextMenu (WM_CONTEXTMENU).
            // Closing + reopening here hid the host mid-open (Closed → Hide), stranding the menu at (0,0)
            // with no light-dismiss. Already open = nothing to do.
            if (menu.IsOpen) return;
            MonitorPlacement.MoveTo(host, target);
            host.Left = dipX;
            host.Top = dipY;
            menu.PlacementTarget = host;
            // Above the anchor, like Windows' own tray menus; WPF flips it below when a top taskbar leaves no room.
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.HorizontalOffset = 0;
            menu.VerticalOffset = 0;
            // Light-dismiss: a programmatically opened menu keeps StaysOpen=true, so a click
            // elsewhere or Esc would leave it hanging. False hands dismissal back to WPF.
            menu.StaysOpen = false;
            if (!host.IsVisible) host.Show();
            else { try { host.Topmost = false; host.Topmost = true; } catch { } } // already up: restack at the cursor
            host.Activate();
            ForegroundApp.Force(new System.Windows.Interop.WindowInteropHelper(host).Handle);
            menu.IsOpen = true;
        }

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

        void ExitV2()
        {
            if (_themeSetting == "system") SystemEvents.UserPreferenceChanged -= OnThemePreferenceChanged;
            try { if (_trayMenu != null) _trayMenu.IsOpen = false; } catch { }
            try { _trayHost?.Close(); } catch { }
            _trayHost = null;
            _trayMenu = null;
            _hotkey?.Dispose();
            _hotkey = null;
            _hotkeyPlain?.Dispose();
            _hotkeyPlain = null;
            _capture?.Dispose();
            _capture = null;
            _tray?.Dispose();
            _tray = null;
            _notif?.Close();
            _notif = null;
            _shell?.AllowClose();
            _shell?.Close(); // Closed: store, mutexes and Shutdown; one path for every exit
        }
    }
}
