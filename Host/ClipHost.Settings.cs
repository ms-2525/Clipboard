using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Clip.Core;
using Clip.Interop;
using Microsoft.Win32;

namespace Clip.Host
{
    /// <summary>
    /// Settings and the F2 editor: the page's saveConfig / saveEditor / clearHistory commands.
    /// Every write goes through <see cref="Config"/>'s own camelCase file, the editor reuses the
    /// CF_HTML writer (<see cref="HtmlFragment.Wrap"/>) and the store's truncation guard, and the
    /// hotkey is rebound by the app that owns the bindings rather than by a second registration.
    /// </summary>
    internal sealed partial class ClipHost
    {
        const int ZoomMin = 75;
        const int ZoomMax = 100;
        // Same ceiling the F2 editor refuses to load; a page that sends more is not describing a clip.
        const int MaxEditorHtml = 2_000_000;

        /// <summary>The user's choice ("light"/"dark"/"system"); <see cref="_cfg"/>.Theme holds the resolved one.</summary>
        string _themeChoice = "light";
        int _zoom = 100;
        bool _settingsLoaded;

        /// <summary>
        /// Called once from the constructor. App.V2 resolves "system" for the shell before this host exists,
        /// so the raw choice is read back from the file it was saved in; the zoom is applied to the browser here.
        /// </summary>
        void LoadSettings()
        {
            if (_settingsLoaded) return;
            _settingsLoaded = true;
            _themeChoice = Config.Load().Theme;
            _zoom = Math.Clamp(_cfg.UiZoom, ZoomMin, ZoomMax);
            _cfg.UiZoom = _zoom;
            try { _web.ZoomFactor = _zoom / 100.0; }
            catch (InvalidOperationException)
            {
                // The browser is still initialising on a cold start; the first settings save applies it again.
            }
        }

        /// <summary>The page's settings shape: the whole live config plus the raw theme choice.</summary>
        object ConfigDto()
        {
            var n = _cfg.Notification;
            return new
            {
                theme = _cfg.Theme,
                themeChoice = _themeChoice,
                timeFormat = _cfg.TimeFormat,
                maxItems = _cfg.MaxItems,
                previewLines = _cfg.PreviewLines,
                showImagesInAll = _cfg.ShowImagesInAll,
                diagnosticLogs = _cfg.DiagnosticLogs,
                uiZoom = _zoom,
                hotkey = _cfg.Hotkey,
                hotkeyPlain = _cfg.HotkeyPlain,
                // Live, like the tray tick: the folder decides, never a stored flag.
                startOnLogin = Autostart.IsEnabled(),
                notification = new
                {
                    width = n.Width,
                    height = n.Height,
                    maxLines = n.MaxLines,
                    durationSec = Math.Clamp((int)Math.Round(n.DurationMs / 1000.0), 1, 10),
                    position = n.Position,
                    mainMonitorOnly = n.MainMonitorOnly
                }
            };
        }

        /// <summary>
        /// Bridge method "getConfig": the same shape the page gets at init, read fresh. The page asks on every
        /// Settings open, so a tray switch flipped meanwhile is already reflected in the dialog.
        /// </summary>
        object GetConfig(JsonElement p) => ConfigDto();

        // ---- saveConfig -----------------------------------------------------------------------

        /// <summary>
        /// Validates the whole patch first, then applies what is applied and persists once. A rejected value
        /// changes nothing. The theme is stored as the choice ("system") and only the live copy is resolved.
        /// </summary>
        object SaveConfig(JsonElement p)
        {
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
                throw new ArgumentException("\"" + hotkey + "\" is not a key combination. Use at least one modifier and a key.");
            if (hotkeyPlain != null && !IsHotkey(hotkeyPlain))
                throw new ArgumentException("\"" + hotkeyPlain + "\" is not a key combination. Use at least one modifier and a key.");

            if (TryParam(patch, "notification", out var n))
            {
                if (n.ValueKind != JsonValueKind.Object) throw new ArgumentException("notification must be an object");
                ApplyNotification(n);
            }

            bool themeChanged = false;
            if (theme != null)
            {
                _themeChoice = theme;
                string resolved = ResolvedTheme(theme);
                themeChanged = resolved != _cfg.Theme;
                _cfg.Theme = resolved;
                // The whole app follows the same choice: App owns the WPF dictionaries and the Windows watcher.
                (System.Windows.Application.Current as Clip.App)?.ApplyThemeFromSettings(theme);
            }
            if (maxItems.HasValue) _cfg.MaxItems = maxItems.Value;
            if (previewLines.HasValue) _cfg.PreviewLines = previewLines.Value;
            if (showImagesInAll.HasValue) _cfg.ShowImagesInAll = showImagesInAll.Value;
            if (diagnosticLogs.HasValue)
            {
                _cfg.DiagnosticLogs = diagnosticLogs.Value;
                DiagLog.SetEnabled(diagnosticLogs.Value);
            }
            if (timeFormat != null)
            {
                _cfg.TimeFormat = timeFormat;
                // The WPF toast and the old list stamp their own time; both read this static.
                ClipboardItem.ClockFormat = timeFormat == "12h" ? "h:mm tt" : "HH:mm";
            }
            if (zoom.HasValue)
            {
                _zoom = zoom.Value;
                _cfg.UiZoom = _zoom;
                _web.ZoomFactor = _zoom / 100.0;
            }
            // Applied whenever the page sends it, even when it repeats what is stored: the flag can be
            // stale, and skipping the write would leave the shortcut untouched after an external change.
            if (startOnLogin.HasValue) Autostart.Set(startOnLogin.Value);

            // The hotkeys last: a conflict rolls back to the binding that still works, and nothing else is lost.
            string hotkeyError = null;
            if (hotkey != null && hotkey != _cfg.Hotkey) hotkeyError = RebindHotkey(hotkey, false);
            if (hotkeyPlain != null && hotkeyPlain != _cfg.HotkeyPlain)
            {
                string plainError = RebindHotkey(hotkeyPlain, true);
                if (plainError != null) hotkeyError = hotkeyError == null ? plainError : hotkeyError + " " + plainError;
            }

            // Persist the choice, not the resolved theme: App.V2 resolves "system" again on the next start.
            _cfg.Theme = _themeChoice;
            _cfg.Save();
            _cfg.Theme = ResolvedTheme(_themeChoice);

            if (themeChanged) OnUi(() => Emit("themeChanged", new { theme = _cfg.Theme }));
            OnUi(() => Emit("settingsSaved", ConfigDto()));
            return new { config = ConfigDto(), hotkeyError };
        }

        void ApplyNotification(JsonElement n)
        {
            int? width = IntOrNull(n, "width");
            int? height = IntOrNull(n, "height");
            int? lines = IntOrNull(n, "maxLines");
            int? durationSec = IntOrNull(n, "durationSec");
            int? durationMs = IntOrNull(n, "durationMs");
            IntOrNull(n, "size"); // legacy scaler: accepted so old payloads don't throw, otherwise ignored
            string position = Choice(n, "position", null, "bottom-right", "bottom-left", "top-right", "top-left");
            bool? mainMonitorOnly = BoolOrNull(n, "mainMonitorOnly");
            if (width.HasValue) _cfg.Notification.Width = Math.Clamp(width.Value, 240, 900);
            if (height.HasValue) _cfg.Notification.Height = Math.Clamp(height.Value, 60, 700);
            if (lines.HasValue) _cfg.Notification.MaxLines = Math.Clamp(lines.Value, 1, 10);
            if (durationMs.HasValue) _cfg.Notification.DurationMs = Math.Clamp(durationMs.Value, 1000, 10_000);
            if (durationSec.HasValue) _cfg.Notification.DurationMs = Math.Clamp(durationSec.Value, 1, 10) * 1000;
            if (position != null) _cfg.Notification.Position = position;
            if (mainMonitorOnly.HasValue) _cfg.Notification.MainMonitorOnly = mainMonitorOnly.Value;
        }

        // ---- theme ----------------------------------------------------------------------------

        /// <summary>
        /// One polarity in the whole app: the registry value is only read here, the answer comes from
        /// App.ResolveTheme. The watch for later Windows changes is App's too (ApplyThemeFromSettings).
        /// </summary>
        static string ResolvedTheme(string choice) => Clip.App.ResolveTheme(choice, Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1));

        // ---- hotkey ---------------------------------------------------------------------------

        /// <summary>
        /// Rebinds through the app's own registration so there is still exactly one popup hotkey: the old
        /// window is disposed first, and a combo another app owns brings the old one back instead of leaving
        /// the user without a hotkey. Returns the readable error, or null on success.
        /// </summary>
        /// <remarks>
        /// shortcut: the hotkey windows are private to App.V2.cs, which this slice must not edit, so the
        /// rebind is one reflected call. Swap it for an internal method on App when that file is free.
        /// </remarks>
        string RebindHotkey(string combo, bool plain)
        {
            var app = System.Windows.Application.Current;
            string member = plain ? "_hotkeyPlain" : "_hotkey";
            var method = app?.GetType().GetMethod("RegisterV2Hotkeys", BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) return "This build cannot change the hotkey at runtime.";

            string old = plain ? _cfg.HotkeyPlain : _cfg.Hotkey;
            if (plain) _cfg.HotkeyPlain = combo; else _cfg.Hotkey = combo;
            try
            {
                method.Invoke(app, null);
                if (app.GetType().GetField(member, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(app) != null)
                    return null;

                // The new binding was refused: put the working one back before reporting the conflict.
                if (plain) _cfg.HotkeyPlain = old; else _cfg.Hotkey = old;
                method.Invoke(app, null);
                return "Could not register " + combo + ". Another app may own it; kept " + old + ".";
            }
            catch (Exception ex)
            {
                if (plain) _cfg.HotkeyPlain = old; else _cfg.Hotkey = old;
                try { method.Invoke(app, null); } catch (Exception) { } // best effort: restore what worked
                return "Could not change the hotkey: " + (ex.InnerException?.Message ?? ex.Message);
            }
        }

        /// <summary>Modifier + key, the shape HotKeyWindow parses; the real test is whether Windows grants it.</summary>
        static bool IsHotkey(string combo)
        {
            bool modifier = false, key = false;
            foreach (var raw in combo.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) return false;
                switch (part.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control":
                    case "alt":
                    case "shift":
                    case "win":
                        modifier = true;
                        break;
                    default:
                        key = true;
                        break;
                }
            }
            return modifier && key;
        }

        // ---- clear history --------------------------------------------------------------------

        /// <summary>Same scope as the tray dialog: main history only, pinned clips and tab items stay.</summary>
        object ClearHistory(JsonElement p)
        {
            // The session undo buffer still holds full image/format blobs and would restore a clip the user
            // just cleared. Clearing means clearing: drop the buffer with the rows.
            _deleted.Clear();
            // Deleting ~2000 rows re-tokenises every body for the word index: seconds under the store lock,
            // so it runs on a worker and the page reloads when the "cleared" event lands.
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    _store.Clear();
                    OnUi(() => Emit("cleared", new { }));
                }
                catch (Exception ex)
                {
                    // The list keeps its rows: nothing was cleared. Say so on screen, not only in the log.
                    DiagLog.Write("clear", "FAILED " + ex.GetType().Name + ": " + ex.Message);
                    OnUi(() => Emit("clearFailed", new { reason = ex.Message }));
                }
            });
            return new { cleared = true };
        }

        // ---- editor save ----------------------------------------------------------------------

        /// <summary>
        /// Stores the edited clip: CF_HTML envelope for paste-back consumers, plain text for search and the
        /// list preview. Refused (nothing written) for an empty, oversized or script-carrying body, and the
        /// store's own preview guard still applies because only a full row is ever loaded here.
        /// </summary>
        object SaveEditor(JsonElement p)
        {
            long id = Long(p, "id");
            string html = String(p, "html");
            string text = String(p, "text");

            if (string.IsNullOrWhiteSpace(html))
                return new { saved = false, error = "The editor is empty, so nothing was saved." };
            if (string.IsNullOrWhiteSpace(text))
                return new { saved = false, error = "The editor has no text, so nothing was saved." };
            if (html.Length > MaxEditorHtml)
                return new { saved = false, error = "The clip is over 2 MB of HTML, so it was not saved." };
            if (html.IndexOf("<script", StringComparison.OrdinalIgnoreCase) >= 0)
                return new { saved = false, error = "The clip contains a script, so it was not saved." };

            var item = ReadFullItem(_dbPath, id);
            if (item == null) return new { saved = false, error = "That clip no longer exists." };
            if (item.IsTruncated)
                return new { saved = false, error = "The full clip could not be loaded, so saving would lose text. Nothing was saved." };
            // A large-clip preview (top 500 rows) must never overwrite the full stored body: the
            // editor opens previews read-only, but an old page could still send one back as a save.
            if (_store.GetTextLength(id) > LargeClipPolicy.TextOnlyChars)
                return new { saved = false, error = "Large clips open read-only: use Open in app to see it all. Paste still pastes everything." };

            // An image clip's save is the words under the picture. The general path would store HTML,
            // drop formats and can turn a table-shaped read into a spreadsheet, so the picture stops
            // being an image clip. The picture itself is not part of this write.
            if (string.Equals(item.Kind, "image", StringComparison.OrdinalIgnoreCase))
            {
                if (!_store.OverwriteOcrText(id, (text ?? "").TrimEnd('\r', '\n')))
                    return new { saved = false, error = "The clip could not be saved. Nothing was written." };
                OnUi(() =>
                {
                    var dto = ReadDto(_dbPath, id, _pinnedTabId);
                    if (dto != null) Emit("edited", dto);
                });
                return new { saved = true, htmlLength = (text ?? "").Length };
            }

            item.Text = (text ?? "").TrimEnd('\r', '\n');
            item.Html = HtmlFragment.Wrap(html);
            item.Rtf = null; // the old RTF no longer describes the edited body
            // An edited grid keeps its cells: CSV export, the tag and the list all follow the kind,
            // not the Biff blobs (dropped below as stale). A grid needs a real table plus a body
            // that is a grid; the body proves it with a tab, or the untouched row was already a
            // sheet (a captured one-column range is kind "text" with Biff formats and no tab).
            bool wasSheet = string.Equals(item.Kind, "sheet", StringComparison.OrdinalIgnoreCase)
                || Array.IndexOf(ClipTags.Classify(item, null), "spreadsheet") >= 0;
            bool isGrid = html.IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0
                && (text.IndexOf('\t') >= 0 || wasSheet);
            if (isGrid)
                item.Kind = "sheet";
            else if (string.Equals(item.Kind, "files", StringComparison.OrdinalIgnoreCase))
                item.Kind = "text"; // file paste is gone with the format blobs; the row is now plain text
            if (!_store.Update(item))
                return new { saved = false, error = "The clip could not be saved. Nothing was written." };

            int length = item.Html.Length;
            OnUi(() =>
            {
                var dto = ReadDto(_dbPath, id, _pinnedTabId);
                if (dto != null) Emit("edited", dto);
            });
            return new { saved = true, htmlLength = length };
        }

        /// <summary>
        /// The image editor's "Re-read text": runs Windows OCR over the stored PNG and returns the words.
        /// It does not write the clip. The editor shows the words as unsaved text; Save clip is what stores
        /// them. The read is queued on the process-wide OCR consumer and the reply lands on the UI thread:
        /// a big screenshot must not block the shell or the hotkey while Windows reads it.
        /// </summary>
        void BeginReOcr(string id, JsonElement p)
        {
            long clipId;
            byte[] image;
            try
            {
                clipId = Long(p, "id");
                var stored = _store.GetImage(clipId);
                if (stored == null) throw new ArgumentException("no clip with id " + clipId);
                if (!string.Equals(stored.Kind, "image", StringComparison.OrdinalIgnoreCase) || stored.Image == null)
                    throw new InvalidOperationException("Only an image clip can be re-read.");
                image = stored.Image;
            }
            catch (Exception ex)
            {
                Reply(Error(id, ex));
                return;
            }

            // The shared instance, never a second one: OcrService's queue and its single consumer are
            // process-wide, so a throwaway object here would only have been a second route to the same
            // work. The read is awaited off the UI thread, so the shell and the hotkey stay responsive.
            OcrService.Shared.TryReadAsync(image).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion)
                {
                    OnUi(() => Reply(Error(id, new InvalidOperationException("Text recognition failed for this image."))));
                    return;
                }
                var result = task.Result;
                OnUi(() =>
                {
                    switch (result.Status)
                    {
                        case OcrStatus.Ok:
                            Reply(Ok(id, new { text = result.Text, words = result.Words }));
                            break;
                        case OcrStatus.NoText:
                            Reply(Error(id, new InvalidOperationException("No text found in this image.")));
                            break;
                        case OcrStatus.LanguageNotAvailable:
                            Reply(Error(id, new InvalidOperationException("No text-recognition language is installed on this PC.")));
                            break;
                        default:
                            Reply(Error(id, new InvalidOperationException("Text recognition failed for this image.")));
                            break;
                    }
                });
            }, TaskScheduler.Default);
        }

        // ---- storage usage ---------------------------------------------------------------

        /// <summary>
        /// Bridge method "storageUsage": current clip.db (+ WAL) bytes and the advisory limit, for the
        /// Settings readout beside Clear history. Advisory like the shell's own check: 0 when unreadable.
        /// </summary>
        object StorageUsage(JsonElement p) => new { bytes = DbBytes(_dbPath), limit = _cfg.MaxStorageBytes };

        /// <summary>clip.db plus its WAL; 0 when the files cannot be read. The shell's check shares this home.</summary>
        internal static long DbBytes(string dbPath)
        {
            try
            {
                long total = 0;
                if (File.Exists(dbPath)) total += new FileInfo(dbPath).Length;
                string wal = dbPath + "-wal";
                if (File.Exists(wal)) total += new FileInfo(wal).Length;
                return total;
            }
            catch (IOException) { return 0; } // mid-copy or locked: never block on an advisory number
            catch (UnauthorizedAccessException) { return 0; }
        }

        /// <summary>Bridge method "openDataFolder": shows %APPDATA%\Clip (database, config, logs) in Explorer.</summary>
        object OpenDataFolder(JsonElement p)
        {
            try
            {
                Directory.CreateDirectory(Config.DataDir);
                Process.Start(new ProcessStartInfo(Config.DataDir) { UseShellExecute = true });
            }
            catch (Exception) { throw new InvalidOperationException("Could not open the data folder."); }
            return new { };
        }

        // ---- patch readers --------------------------------------------------------------------

        static int? IntOrNull(JsonElement p, string name)
        {
            if (!TryParam(p, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
            return int.TryParse(v.GetString(), out int n) ? n : throw new ArgumentException(name + " must be a number");
        }

        static bool? BoolOrNull(JsonElement p, string name)
        {
            if (!TryParam(p, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            throw new ArgumentException(name + " must be true or false");
        }

        /// <summary>A string restricted to a known set; null when the patch omits it, throws when unknown.</summary>
        static string Choice(JsonElement p, string name, string fallback, params string[] allowed)
        {
            string value = String(p, name) ?? fallback;
            if (value == null) return null;
            foreach (var candidate in allowed)
                if (candidate == value) return value;
            throw new ArgumentException(name + " must be one of: " + string.Join(", ", allowed));
        }
    }
}
