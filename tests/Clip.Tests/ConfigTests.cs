using System;
using System.IO;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Config is process-global by design: DataDir reads APPDATA on every access, which the class
    /// documents as the isolation hook ("an explicit APPDATA wins"). These tests use it, and the
    /// collection serialises them so parallel classes never share a profile directory.
    /// </summary>
    [CollectionDefinition("Config", DisableParallelization = true)]
    public sealed class ConfigCollection { }

    /// <summary>
    /// Characterisation tests for Config, written BEFORE the JsonSerializerContext change (spec
    /// slice 1/B2-7) so a source-generated serializer cannot silently alter defaults, clamping, or
    /// the corrupt-vs-unreadable distinction.
    /// </summary>
    [Collection("Config")]
    public sealed class ConfigTests : IDisposable
    {
        readonly string _root;
        readonly string _savedAppData;

        public ConfigTests()
        {
            _savedAppData = Environment.GetEnvironmentVariable("APPDATA");
            _root = Path.Combine(Path.GetTempPath(), "clip-cfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            Environment.SetEnvironmentVariable("APPDATA", _root);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("APPDATA", _savedAppData);
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { } // best effort
        }

        string DataDir => Path.Combine(_root, System.Reflection.Assembly.GetEntryAssembly().GetName().Name);
        string ConfigFile => Path.Combine(DataDir, "config.json");

        // ---- defaults ------------------------------------------------------------------------

        [Fact]
        public void Defaults_MatchTheDocumentedValues()
        {
            var cfg = new Config();
            Assert.Equal("Alt+V", cfg.Hotkey);
            Assert.Equal("Ctrl+Shift+V", cfg.HotkeyPlain);
            Assert.Equal(200, cfg.MaxItems);
            Assert.Equal(10, cfg.PreviewLines);
            Assert.True(cfg.ShowImagesInAll);
            Assert.Equal("light", cfg.Theme);
            Assert.Equal(100, cfg.UiZoom);
            Assert.Equal("24h", cfg.TimeFormat);
            Assert.Equal(1, cfg.MinTextLength);
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxImageBytes);
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxItemBytes);
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxTextBytes);
            Assert.Equal(15L * 1024 * 1024, cfg.MaxTextBytes);
            Assert.True(cfg.Notification.Enabled);
        }

        [Fact]
        public void Load_StoredTenMegabyteCeilings_BecomeFifteen()
        {
            Directory.CreateDirectory(DataDir);
            const long oldCeiling = 10L * 1024 * 1024;
            File.WriteAllText(ConfigFile,
                "{\"maxImageBytes\":" + oldCeiling + ",\"maxItemBytes\":" + oldCeiling + ",\"maxTextBytes\":" + oldCeiling + "}");
            var cfg = Config.Load();
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxImageBytes);
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxItemBytes);
            Assert.Equal(Config.ClipByteCeiling, cfg.MaxTextBytes);
        }

        [Fact]
        public void Load_CustomByteCeiling_StaysAsWritten()
        {
            Directory.CreateDirectory(DataDir);
            const long custom = 8L * 1024 * 1024;
            File.WriteAllText(ConfigFile, "{\"maxImageBytes\":" + custom + "}");
            Assert.Equal(custom, Config.Load().MaxImageBytes);
        }

        [Fact]
        public void Defaults_CarryTheFourPrivacyOptOutNames()
        {
            // The only contract the app has with a password manager: honour these or do not store.
            var cfg = new Config();
            Assert.Contains("CanIncludeInClipboardHistory", cfg.IgnoreFormats);
            Assert.Contains("CanUploadToCloudClipboard", cfg.IgnoreFormats);
            Assert.Contains("Clipboard Viewer Ignore", cfg.IgnoreFormats);
            Assert.Contains("ExcludeClipboardContentFromMonitorProcessing", cfg.IgnoreFormats);
            Assert.Equal(4, cfg.IgnoreFormats.Count);
        }

        // ---- first run -----------------------------------------------------------------------

        [Fact]
        public void Load_WithNoFile_CreatesDefaultsAndMarksWasNew()
        {
            var cfg = Config.Load();
            Assert.True(cfg.WasNew);
            Assert.Equal("Alt+V", cfg.Hotkey);
            Assert.True(File.Exists(ConfigFile));
        }

        [Fact]
        public void Load_SecondTime_IsNotWasNew()
        {
            Config.Load();
            Assert.False(Config.Load().WasNew);
        }

        // ---- clamping: the "copy became a delete" class of bug --------------------------------

        [Theory]
        [InlineData(0, 20)]      // 0 emptied the whole history — the documented regression
        [InlineData(-5, 20)]
        [InlineData(19, 20)]
        [InlineData(20000, 1000)]
        [InlineData(5000, 1000)] // an old config saved at the former 5,000 maximum
        [InlineData(1000, 1000)]
        [InlineData(500, 500)]
        public void MaxItems_IsClampedTo20Through1000(int written, int expected)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"maxItems\":" + written + "}");
            Assert.Equal(expected, Config.Load().MaxItems);
        }

        [Theory]
        [InlineData(0, 75)]
        [InlineData(500, 100)]
        [InlineData(90, 90)]
        public void UiZoom_IsClampedTo75Through100(int written, int expected)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"uiZoom\":" + written + "}");
            Assert.Equal(expected, Config.Load().UiZoom);
        }

        [Theory]
        [InlineData(3, 1)]   // the old default (M12): it dropped "OK", "42" and a single emoji
        [InlineData(2, 2)]
        [InlineData(7, 7)]
        public void MinTextLength_OldDefaultNormalisesToOne(int written, int expected)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"minTextLength\":" + written + "}");
            Assert.Equal(expected, Config.Load().MinTextLength);
        }

        [Theory]
        [InlineData("nonsense")]
        [InlineData("")]
        [InlineData(null)]
        public void InvalidTheme_FallsBackToLight(string written)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"theme\":" + (written == null ? "null" : "\"" + written + "\"") + "}");
            Assert.Equal("light", Config.Load().Theme);
        }

        [Fact]
        public void SystemTheme_IsAccepted()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"theme\":\"system\"}");
            Assert.Equal("system", Config.Load().Theme);
        }

        [Theory]
        [InlineData("Dark", "dark")]
        [InlineData(" SYSTEM ", "system")]
        [InlineData("LIGHT", "light")]
        public void Theme_IsCaseInsensitiveAndCanonicalised(string written, string expected)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"theme\":\"" + written + "\"}");
            Assert.Equal(expected, Config.Load().Theme);
        }

        [Theory]
        [InlineData("12h", "12h")]
        [InlineData("24h", "24h")]
        [InlineData("13h", "24h")]
        [InlineData(null, "24h")]
        public void TimeFormat_Only12hOr24h(string written, string expected)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"timeFormat\":" + (written == null ? "null" : "\"" + written + "\"") + "}");
            Assert.Equal(expected, Config.Load().TimeFormat);
        }

        [Theory]
        [InlineData("", "Alt+V")]
        [InlineData("   ", "Alt+V")]
        [InlineData("Alt+V+", "Alt+V")]  // trailing + is unparsable
        [InlineData("noModifier", "Alt+V")]
        [InlineData("Ctrl+Alt+K", "Ctrl+Alt+K")]
        public void Hotkey_MustParseOrFallBack(string written, string expected)
        {
            // A typo must never leave the popup unreachable.
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"hotkey\":\"" + written + "\"}");
            Assert.Equal(expected, Config.Load().Hotkey);
        }

        [Fact]
        public void Hotkey_IsTrimmed()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"hotkey\":\"  Alt+J  \"}");
            Assert.Equal("Alt+J", Config.Load().Hotkey);
        }

        [Fact]
        public void NotificationPosition_UnknownFallsBackToBottomRight()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"notification\":{\"position\":\"middle\"}}");
            Assert.Equal("bottom-right", Config.Load().Notification.Position);
        }

        [Fact]
        public void NotificationWidth_IsClamped()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"notification\":{\"width\":10}}");
            Assert.Equal(240, Config.Load().Notification.Width);
        }

        // ---- corrupt vs unreadable -----------------------------------------------------------

        [Fact]
        public void CorruptJson_IsReplacedWithDefaults()
        {
            // Genuinely corrupt: defaults replace it.
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{ this is not json");
            var cfg = Config.Load();
            Assert.True(cfg.WasNew);
            Assert.Equal("Alt+V", cfg.Hotkey);
        }

        [Fact]
        public void UnreadableFile_IsNeverOverwritten()
        {
            // A file locked by a backup/sync tool is not a file we may replace: writing defaults
            // would reset every setting. Defaults stay in memory for this run only.
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"hotkey\":\"Alt+X\"}");
            var original = File.ReadAllText(ConfigFile);

            using (new FileStream(ConfigFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var cfg = Config.Load();
                Assert.False(cfg.WasNew); // not "new", because we did not create it
                Assert.Equal("Alt+V", cfg.Hotkey); // in-memory default for this run
            }

            Assert.Equal(original, File.ReadAllText(ConfigFile)); // untouched
        }

        [Fact]
        public void HandEditedNulls_DoNotCrashCallers()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigFile, "{\"notification\":null,\"ignoreFormats\":null}");
            var cfg = Config.Load();
            Assert.NotNull(cfg.Notification);
            Assert.NotNull(cfg.IgnoreFormats);
        }

        // ---- persistence shape ---------------------------------------------------------------

        [Fact]
        public void Save_WritesCamelCaseWithLiteralPlus()
        {
            // The file stays hand-editable: "+" must not become \u002B.
            var cfg = new Config { Hotkey = "Ctrl+Shift+V" };
            cfg.Save();
            var json = File.ReadAllText(ConfigFile);
            Assert.Contains("\"hotkey\": \"Ctrl+Shift+V\"", json);
            Assert.DoesNotContain("\\u002B", json);
        }

        [Fact]
        public void Save_DoesNotPersistWasNew()
        {
            Directory.CreateDirectory(DataDir);
            new Config().Save();
            Assert.DoesNotContain("wasNew", File.ReadAllText(ConfigFile));
        }

        [Fact]
        public void SaveLoad_RoundTripsEverySetterValue()
        {
            var written = new Config
            {
                Hotkey = "Ctrl+Alt+K",
                MaxItems = 750,
                PreviewLines = 4,
                Theme = "dark",
                UiZoom = 88,
                TimeFormat = "12h",
                MinTextLength = 7,
            };
            written.Notification.Width = 500;
            written.Notification.Position = "top-left";
            written.Save();

            var read = Config.Load();
            Assert.Equal("Ctrl+Alt+K", read.Hotkey);
            Assert.Equal(750, read.MaxItems);
            Assert.Equal(4, read.PreviewLines);
            Assert.Equal("dark", read.Theme);
            Assert.Equal(88, read.UiZoom);
            Assert.Equal("12h", read.TimeFormat);
            Assert.Equal(7, read.MinTextLength);
            Assert.Equal(500, read.Notification.Width);
            Assert.Equal("top-left", read.Notification.Position);
        }

        [Fact]
        public void Save_IsAtomic()
        {
            // A crash mid-write must leave the previous config intact, so the temp file is renamed.
            Directory.CreateDirectory(DataDir);
            const string original = "{\"hotkey\":\"Alt+X\"}";
            File.WriteAllText(ConfigFile, original);
            // A directory where the temp file goes makes the temp write fail before the rename.
            Directory.CreateDirectory(ConfigFile + ".tmp");

            var ex = Record.Exception(() => new Config { Hotkey = "Ctrl+Alt+K" }.Save());

            Assert.NotNull(ex);
            Assert.True(ex is IOException or UnauthorizedAccessException, $"unexpected failure: {ex}");
            Assert.Equal(original, File.ReadAllText(ConfigFile));

            Directory.Delete(ConfigFile + ".tmp");
            new Config { Hotkey = "Ctrl+Alt+K" }.Save();
            Assert.Contains("\"hotkey\": \"Ctrl+Alt+K\"", File.ReadAllText(ConfigFile));
            Assert.False(File.Exists(ConfigFile + ".tmp"));
        }
    }
}
