using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Clip.Core
{
    /// <summary>
    /// Source-generated serialization metadata for config.json: the reflection converter graph is no
    /// longer built on the first Load() of a session. Only the two config types are registered — the
    /// bridge replies still serialize anonymous types and are out of scope for this context.
    /// </summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true)]
    [JsonSerializable(typeof(Config))]
    [JsonSerializable(typeof(Config.NotificationSettings))]
    internal sealed partial class ConfigJsonContext : JsonSerializerContext
    {
    }

    public class Config
    {
        // Rename hook: the data folder follows the assembly name, not a hardcoded product name.
        // An explicit APPDATA wins: .NET's known-folder lookup ignores it, which made an isolated test
        // profile impossible. In a normal session APPDATA is already that same real path.
        // Dev profile override (--data <dir>): keeps config, logs, webview profile and database out of the real data folder.
        internal static string DataDirOverride { get; set; }

        public static string DataDir
        {
            get
            {
                if (!string.IsNullOrEmpty(DataDirOverride))
                    return Path.GetFullPath(DataDirOverride);
                string root = Environment.GetEnvironmentVariable("APPDATA");
                if (string.IsNullOrEmpty(root))
                    root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, Assembly.GetEntryAssembly().GetName().Name);
            }
        }

        static string FilePath => Path.Combine(DataDir, "config.json");

        // The source-generated context is the only metadata source, so Load()/Save() never build a
        // reflection converter graph. The context is constructed with these exact options because a
        // context freezes the options it is given: the relaxed encoder has to be on the instance the
        // metadata is built for, or "+" comes out as \u002B in a file the owner hand-edits.
        static readonly ConfigJsonContext Context = CreateContext();

        static ConfigJsonContext CreateContext() => new ConfigJsonContext(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            // Keep "+" literal in "Alt+V" so the file stays hand-editable.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        public string Hotkey { get; set; } = "Alt+V";
        public string HotkeyPlain { get; set; } = "Ctrl+Shift+V";
        // Per KIND: main history keeps up to this many text-kind clips (text/rich/files) AND this many images,
        // so the list can hold up to 2x this. Pinned and tab items are never evicted. The page loads at most 1,000
        // rows per request (no paging yet), so a larger limit would be invisible.
        public const int MaxItemsCap = 1000;
        public int MaxItems { get; set; } = 200;
        // Lines of text shown per card in the popup list.
        public int PreviewLines { get; set; } = 10;
        // When false, image clips live only in the Images tab; the All/history list hides them.
        public bool ShowImagesInAll { get; set; } = true;
        // Diagnostic log (logs/diag.log: timings, freezes, paste results). Off stops its threads entirely.
        public bool DiagnosticLogs { get; set; } = true;
        public string Theme { get; set; } = "light";
        // Web shell zoom percent; WebView2 ZoomFactor = UiZoom / 100. A whole number from 75 to 100:
        // 100 is the designed size, lower shrinks the whole page (text and spacing) to fit more.
        public int UiZoom { get; set; } = 100;
        // "12h" or "24h"; any other value behaves as 24h (normalised on load).
        public string TimeFormat { get; set; } = "24h";
        // No StartOnLogin here on purpose: the Startup-folder shortcut IS the state (Autostart.IsEnabled),
        // and a stored copy would drift the moment the user deletes the shortcut by hand.
        public NotificationSettings Notification { get; set; } = new NotificationSettings();
        public List<string> IgnoreFormats { get; set; } = new List<string>
        {
            "Clipboard Viewer Ignore",
            "ExcludeClipboardContentFromMonitorProcessing",
            // Windows' own privacy opt-outs. A password manager that sets either has asked every
            // history-capable reader to stay away; storing the clip in plaintext anyway would break
            // the only contract the app has with it.
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard"
        };
        public int MinTextLength { get; set; } = 1;
        // One ceiling for a stored picture, the plain text, and the format blobs (Excel's extra
        // formats included). Owner decision 2026-12-08, raised from 10 MB (that 10 MB was the
        // 2026-12-02 decision; pictures had been 5 MB before that).
        public const long ClipByteCeiling = 15L * 1024 * 1024;
        public long MaxImageBytes { get; set; } = ClipByteCeiling;
        // Per-item budget for the stored all-formats blobs (see ClipboardFormats.SnapshotOpen).
        public long MaxItemBytes { get; set; } = ClipByteCeiling;
        // Plain-text ceiling: ClipboardFormats.ReadTextOpen scans at most maxBytes/2 + 1 UTF-16 code units (a
        // maxBytes + 2 byte bound), stopping at the first NUL, and refuses an over-limit copy without storing it —
        // the clipboard itself still holds it for a direct paste, so Clip staying out of the way beats an OOM + DB
        // blowup. Format blobs have their own budget (MaxItemBytes above).
        // 15 MB covers a larger text-only Excel range than the old 10 MB (~50k rows). A huge
        // range (~600 MB UTF-16) is still refused with a toast instead of freezing Excel and Clip.
        public long MaxTextBytes { get; set; } = ClipByteCeiling;
        // Advisory ceiling for clip.db (WAL not counted): over it the list asks once per run to clear space.
        // Copies are never refused (owner decision 25 Nov): the limit advises, it does not block.
        public long MaxStorageBytes { get; set; } = 1073741824;

        /// <summary>True when Load() had to create defaults (file missing or corrupt). Never persisted.</summary>
        [JsonIgnore]
        public bool WasNew { get; private set; }

        public class NotificationSettings
        {
            public bool Enabled { get; set; } = true;
            public int DurationMs { get; set; } = 3000;
            /// <summary>Maximum width in DIP; a short clip gets a narrower toast.</summary>
            public int Width { get; set; } = 420;
            /// <summary>Maximum height in DIP; content decides the height below it.</summary>
            public int Height { get; set; } = 160;
            public string Position { get; set; } = "bottom-right";
            public int OffsetX { get; set; } = 16;
            public int OffsetY { get; set; } = 16;
            public bool ShowApp { get; set; } = true;
            public bool ShowTime { get; set; } = true;
            /// <summary>
            /// Where the toast appears. False (default): the screen the capture came from — the monitor of the
            /// app the user copied from, so a toast never pulls the eye to another display. True: always the
            /// user's main display (Windows Settings → "Make this my main display"), at that monitor's DPI.
            /// </summary>
            public bool MainMonitorOnly { get; set; } = false;
        }

        public static Config Load()
        {
            bool unreadable = false;
            try
            {
                if (File.Exists(FilePath))
                {
                    var cfg = JsonSerializer.Deserialize(File.ReadAllText(FilePath), Context.Config);
                    if (cfg != null)
                    {
                        // Hand-edited nulls would crash callers; fall back to the defaults.
                        cfg.Notification ??= new NotificationSettings();
                        cfg.IgnoreFormats ??= new Config().IgnoreFormats;
                        Normalize(cfg);
                        return cfg;
                    }
                }
            }
            catch (JsonException) { } // genuinely corrupt: defaults replace it below
            catch (IOException) { unreadable = true; } // locked by a backup/sync tool: never overwrite it
            catch (UnauthorizedAccessException) { unreadable = true; }

            var fresh = new Config();
            // A file we could not read is not a file we may replace: writing defaults would reset every
            // setting and re-arm autostart the user turned off. Defaults stay in memory for this run.
            fresh.WasNew = !unreadable;
            Normalize(fresh);
            if (!unreadable) fresh.Save();
            return fresh;
        }

        /// <summary>
        /// Every value a caller uses gets its legal range here, not only in the Settings dialog. A hand-edited
        /// or truncated file must never turn a copy into a delete (MaxItems 0 emptied the whole history) or
        /// leave the popup without a hotkey.
        /// </summary>
        static void Normalize(Config cfg)
        {
            cfg.Hotkey = LooksLikeHotkey(cfg.Hotkey) ? cfg.Hotkey.Trim() : "Alt+V";
            cfg.HotkeyPlain = LooksLikeHotkey(cfg.HotkeyPlain) ? cfg.HotkeyPlain.Trim() : "Ctrl+Shift+V";
            string theme = cfg.Theme?.Trim().ToLowerInvariant();
            cfg.Theme = theme is "light" or "dark" or "system" ? theme : "light";
            cfg.TimeFormat = cfg.TimeFormat == "12h" ? "12h" : "24h";
            cfg.MaxItems = Math.Clamp(cfg.MaxItems, 20, MaxItemsCap);
            cfg.PreviewLines = Math.Clamp(cfg.PreviewLines, 1, 20);
            cfg.UiZoom = Math.Clamp(cfg.UiZoom, 75, 100);
            // No Settings UI sets this, so a stored 3 is the old default that dropped "OK", "42" and one emoji.
            if (cfg.MinTextLength == 3) cfg.MinTextLength = 1;
            cfg.MinTextLength = Math.Clamp(cfg.MinTextLength, 0, 1000);
            // No Settings UI sets these either. A stored 10 MB is the previous ceiling, not a custom choice.
            const long previousCeiling = 10L * 1024 * 1024;
            if (cfg.MaxImageBytes == previousCeiling) cfg.MaxImageBytes = ClipByteCeiling;
            if (cfg.MaxItemBytes == previousCeiling) cfg.MaxItemBytes = ClipByteCeiling;
            if (cfg.MaxTextBytes == previousCeiling) cfg.MaxTextBytes = ClipByteCeiling;
            cfg.MaxImageBytes = Math.Clamp(cfg.MaxImageBytes, 64 * 1024, 1024L * 1024 * 1024);
            cfg.MaxItemBytes = Math.Clamp(cfg.MaxItemBytes, 64 * 1024, 4L * 1024 * 1024 * 1024);
            cfg.MaxTextBytes = Math.Clamp(cfg.MaxTextBytes, 256 * 1024, 1024L * 1024 * 1024);
            cfg.MaxStorageBytes = Math.Clamp(cfg.MaxStorageBytes, 64 * 1024 * 1024, 100L * 1024 * 1024 * 1024);
            var n = cfg.Notification;
            n.Width = Math.Clamp(n.Width, 240, 900);
            n.Height = Math.Clamp(n.Height, 60, 700);
            n.DurationMs = Math.Clamp(n.DurationMs, 1000, 10_000);
            n.OffsetX = Math.Clamp(n.OffsetX, 0, 1000);
            n.OffsetY = Math.Clamp(n.OffsetY, 0, 1000);
            if (n.Position is not ("bottom-right" or "bottom-left" or "top-right" or "top-left" or "center"))
                n.Position = "bottom-right";
        }

        /// <summary>One modifier and a key, the shape HotKeyWindow parses; a typo must not leave the popup unreachable.</summary>
        static bool LooksLikeHotkey(string combo) =>
            !string.IsNullOrWhiteSpace(combo) && combo.Contains('+') && !combo.TrimEnd().EndsWith("+");

        static readonly ConfigWriter Writer = new ConfigWriter(c => c.Save());

        /// <summary>
        /// A private copy for <see cref="SaveQueued"/>, taken on the caller's thread because the live config keeps
        /// changing. <paramref name="theme"/> is the stored choice ("system" included), not the resolved live value.
        /// </summary>
        public Config Snapshot(string theme)
        {
            var copy = JsonSerializer.Deserialize(JsonSerializer.Serialize(this, Context.Config), Context.Config);
            copy.Theme = theme;
            return copy;
        }

        /// <summary>
        /// The only way to write config.json after startup: one serialized worker, newest snapshot wins.
        /// The task faults with the write's IOException etc.; callers decide how to surface it.
        /// </summary>
        public static Task SaveQueued(Config snapshot) => Writer.Enqueue(snapshot);

        /// <summary>Exit path: waits (bounded) for the last queued write, so a tray toggle just before Exit is kept.</summary>
        public static void FlushQueued(int timeoutMs = 2000) => Writer.Idle.Wait(timeoutMs);

        public void Save()
        {
            Directory.CreateDirectory(DataDir);
            // Write beside the target, then rename: a crash mid-write leaves the previous config intact
            // instead of a truncated file that resets every setting on the next start.
            string tmp = FilePath + ".tmp";
            // Flushed to disk before the rename: after a power cut a zero-filled config would fall back to the
            // default MaxItems and the next capture's cap would delete the history above it.
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, this, Context.Config);
                fs.Flush(true);
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
    }
}
