using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using Clip.Core;

namespace Clip.Host
{
    /// <summary>
    /// The page's getConfig / saveConfig. The UI thread validates and applies the in-memory settings (theme,
    /// zoom and the hotkey rebind must stay there); the Startup-folder shortcut and config.json are disk work
    /// that antivirus can hold for seconds, so they run on a worker and the reply lands later on the UI thread.
    /// </summary>
    internal sealed partial class ClipHost
    {
        const long SlowSettingsStepMs = 50;

        /// <summary>
        /// UI thread only. Every getConfig / saveConfig disk part runs after the previous one, so two quick saves
        /// write the shortcut and the file in the order they were made and a read never sees half a save.
        /// </summary>
        Task _settingsDisk = Task.CompletedTask;

        /// <summary>
        /// The page's settings shape: the whole live config plus the raw theme choice. UI thread only: it copies the
        /// mutable settings now and returns the builder, which takes the Startup-shortcut value and may run on any thread.
        /// </summary>
        Func<bool, object> ConfigSnapshot()
        {
            var n = _cfg.Notification;
            string theme = _cfg.Theme, themeChoice = _themeChoice, timeFormat = _cfg.TimeFormat, hotkey = _cfg.Hotkey, hotkeyPlain = _cfg.HotkeyPlain;
            int maxItems = _cfg.MaxItems, previewLines = _cfg.PreviewLines, zoom = _zoom;
            bool showImagesInAll = _cfg.ShowImagesInAll, diagnosticLogs = _cfg.DiagnosticLogs;
            var note = new
            {
                width = n.Width,
                height = n.Height,
                maxLines = n.MaxLines,
                durationSec = Math.Clamp((int)Math.Round(n.DurationMs / 1000.0), 1, 10),
                position = n.Position,
                mainMonitorOnly = n.MainMonitorOnly
            };
            return startOnLogin => new
            {
                theme,
                themeChoice,
                timeFormat,
                maxItems,
                previewLines,
                showImagesInAll,
                diagnosticLogs,
                uiZoom = zoom,
                hotkey,
                hotkeyPlain,
                // Live, like the tray tick: the folder decides, never a stored flag.
                startOnLogin,
                notification = note
            };
        }

        object ConfigDto(bool startOnLogin) => ConfigSnapshot()(startOnLogin);

        /// <summary>Runs <paramref name="disk"/> on a worker after every earlier settings disk part. Call on the UI thread.</summary>
        void QueueSettingsDisk(string id, Action disk)
        {
            _settingsDisk = _settingsDisk.ContinueWith(_ =>
            {
                try { disk(); }
                catch (Exception ex)
                {
                    DiagLog.Write("settings", "FAILED " + ex.GetType().Name + ": " + ex.Message);
                    OnUi(() => Reply(Error(id, ex)));
                }
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// Bridge method "getConfig": the same shape the page gets at init, read fresh. The page asks on every
        /// Settings open, so a tray switch flipped meanwhile is already reflected in the dialog.
        /// </summary>
        void BeginGetConfig(string id) => QueueSettingsDisk(id, () =>
        {
            bool on = Autostart.ReadAsync().GetAwaiter().GetResult();
            OnUi(() => Reply(Ok(id, ConfigDto(on))));
        });

        /// <summary>
        /// Bridge method "saveConfig". Validates the whole patch first, then applies what is applied in memory
        /// and persists once on the worker. A rejected value changes nothing. The theme is stored as the choice
        /// ("system") and only the live copy is resolved.
        /// </summary>
        void BeginSaveConfig(string id, JsonElement p)
        {
            long started = Stopwatch.GetTimestamp();
            if (!TryParam(p, "patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("patch required");

            string theme = Choice(patch, "theme", null, "light", "dark", "system");
            string timeFormat = Choice(patch, "timeFormat", null, "12h", "24h");
            int? maxItems = IntOrNull(patch, "maxItems");
            int? previewLines = IntOrNull(patch, "previewLines");
            int? zoom = IntOrNull(patch, "uiZoom");
            string hotkey = String(patch, "hotkey");
            string hotkeyPlain = String(patch, "hotkeyPlain");
            bool? startOnLogin = BoolOrNull(patch, "startOnLogin");
            bool? showImagesInAll = BoolOrNull(patch, "showImagesInAll");
            bool? diagnosticLogs = BoolOrNull(patch, "diagnosticLogs");
            if (maxItems.HasValue) maxItems = Math.Clamp(maxItems.Value, 20, Config.MaxItemsCap);
            if (previewLines.HasValue) previewLines = Math.Clamp(previewLines.Value, 1, 20);
            if (zoom.HasValue) zoom = Math.Clamp(zoom.Value, ZoomMin, ZoomMax);
            if (hotkey != null && !IsHotkey(hotkey))
                throw new ArgumentException("\u201c" + hotkey + "\u201d is not a valid shortcut. Include Ctrl, Alt, Shift or Win, plus a key.");
            if (hotkeyPlain != null && !IsHotkey(hotkeyPlain))
                throw new ArgumentException("\u201c" + hotkeyPlain + "\u201d is not a valid shortcut. Include Ctrl, Alt, Shift or Win, plus a key.");

            var changed = new List<string>();
            void Mark(string name, bool differs) { if (differs) changed.Add(name); }

            if (TryParam(patch, "notification", out var n))
            {
                if (n.ValueKind != JsonValueKind.Object) throw new ArgumentException("notification must be an object");
                var t = _cfg.Notification;
                var before = (t.Width, t.Height, t.MaxLines, t.DurationMs, t.Position, t.MainMonitorOnly);
                ApplyNotification(n); // reads every field before it writes one, so a bad value changes nothing
                Mark("notification", before != (t.Width, t.Height, t.MaxLines, t.DurationMs, t.Position, t.MainMonitorOnly));
            }

            bool themeChanged = false;
            if (theme != null)
            {
                string resolved = ResolvedTheme(theme);
                themeChanged = resolved != _cfg.Theme;
                // Re-applying the same choice only rebuilt the WPF dictionaries; App's watcher follows Windows itself.
                if (theme != _themeChoice || themeChanged)
                {
                    using var _ = DiagLog.Step("settings", "theme", SlowSettingsStepMs);
                    Mark("theme", true);
                    _themeChoice = theme;
                    _cfg.Theme = resolved;
                    // The whole app follows the same choice: App owns the WPF dictionaries and the Windows watcher.
                    (System.Windows.Application.Current as Clip.App)?.ApplyThemeFromSettings(theme);
                }
            }
            if (maxItems.HasValue) { Mark("maxItems", maxItems != _cfg.MaxItems); _cfg.MaxItems = maxItems.Value; }
            if (previewLines.HasValue) { Mark("previewLines", previewLines != _cfg.PreviewLines); _cfg.PreviewLines = previewLines.Value; }
            if (showImagesInAll.HasValue) { Mark("showImagesInAll", showImagesInAll != _cfg.ShowImagesInAll); _cfg.ShowImagesInAll = showImagesInAll.Value; }
            if (diagnosticLogs.HasValue)
            {
                Mark("diagnosticLogs", diagnosticLogs != _cfg.DiagnosticLogs);
                _cfg.DiagnosticLogs = diagnosticLogs.Value;
                DiagLog.SetEnabled(diagnosticLogs.Value);
            }
            if (timeFormat != null)
            {
                Mark("timeFormat", timeFormat != _cfg.TimeFormat);
                _cfg.TimeFormat = timeFormat;
                // The WPF toast and the old list stamp their own time; both read this static.
                ClipboardItem.ClockFormat = timeFormat == "12h" ? "h:mm tt" : "HH:mm";
            }
            if (zoom.HasValue)
            {
                using var _ = DiagLog.Step("settings", "zoom", SlowSettingsStepMs);
                Mark("uiZoom", zoom != _zoom);
                _zoom = zoom.Value;
                _cfg.UiZoom = _zoom;
                _web.ZoomFactor = _zoom / 100.0;
            }

            // The hotkeys last: a conflict rolls back to the binding that still works, and nothing else is lost.
            string hotkeyError = null;
            using (DiagLog.Step("settings", "hotkey rebind", SlowSettingsStepMs))
            {
                if (hotkey != null && hotkey != _cfg.Hotkey) { Mark("hotkey", true); hotkeyError = RebindHotkey(hotkey, false); }
                if (hotkeyPlain != null && hotkeyPlain != _cfg.HotkeyPlain)
                {
                    Mark("hotkeyPlain", true);
                    string plainError = RebindHotkey(hotkeyPlain, true);
                    if (plainError != null) hotkeyError = hotkeyError == null ? plainError : hotkeyError + " " + plainError;
                }
            }

            if (themeChanged) Emit("themeChanged", new { theme = _cfg.Theme });

            // Queued now, on the UI thread, with a private copy: the live config keeps changing while the file is
            // written, and the tray's toggles go through the same single writer (newest snapshot wins). It holds
            // the choice, not the resolved theme: App.V2 resolves "system" on start.
            Task fileWrite = Config.SaveQueued(_cfg.Snapshot(_themeChoice));
            long uiMs = DiagLog.Ms(started);

            QueueSettingsDisk(id, () =>
            {
                // Read fresh and written only when it differs, as one job on the shared shortcut queue, so the tray
                // click and a hand-deleted shortcut are both honoured and nothing interleaves.
                var (onDisk, on, attempted) = Autostart.Lane.SyncAsync(startOnLogin).GetAwaiter().GetResult();
                string autostart = !attempted ? "unchanged" : on == onDisk ? "write FAILED" : "written";
                using (DiagLog.Step("settings", "config file", SlowSettingsStepMs)) fileWrite.GetAwaiter().GetResult();

                DiagLog.Write("settings", "save: changed=" + (changed.Count == 0 ? "none" : string.Join(",", changed))
                    + " autostart " + autostart + " (" + (on ? "on" : "off") + ") ui " + uiMs + " ms total " + DiagLog.Ms(started) + " ms");
                OnUi(() =>
                {
                    Reply(Ok(id, new { config = ConfigDto(on), hotkeyError }));
                    Emit("settingsSaved", ConfigDto(on));
                });
            });
        }
    }
}
