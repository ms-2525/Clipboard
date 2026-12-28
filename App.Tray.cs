using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Clip.Core;
using Clip.Interop;
using Clip.UI;
using H.NotifyIcon;

namespace Clip
{
    public partial class App
    {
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
                    catch (Exception) { Notify("Could not open the data folder."); }
                }),
                new("Open logs folder", () =>
                {
                    try
                    {
                        Directory.CreateDirectory(DiagLog.Folder);
                        Process.Start(new ProcessStartInfo(DiagLog.Folder) { UseShellExecute = true });
                    }
                    catch (Exception) { Notify("Could not open the logs folder."); }
                }),
                new("Exit", ExitV2),
            }, _cfg.Theme == "dark");
        }

        /// <summary>Persists the config through the single config.json writer; the snapshot carries the raw theme choice ("system" survives).</summary>
        void SaveCfg() => Config.SaveQueued(_cfg.Snapshot(_themeSetting)).ContinueWith(
            t => DiagLog.Write("config", "tray save FAILED " + t.Exception.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);
    }
}
