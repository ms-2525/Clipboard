using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using Clip.Core;
using Clip.Interop;
using Clip.UI;
using H.NotifyIcon;
using Microsoft.Win32;

namespace Clip
{
    public partial class App : Application
    {
        // Shared with App.V2.cs: one startup path, one store, one tray.
        Mutex _mutex;
        Config _cfg;
        ClipboardStore _store;
        CaptureService _capture;
        HotKeyWindow _hotkey;
        HotKeyWindow _hotkeyPlain;
        TaskbarIcon _tray;
        NotificationWindow _notif;

        // Rename hook: every user-visible name follows the assembly name.
        static string Product => Assembly.GetEntryAssembly().GetName().Name;

        protected override void OnStartup(StartupEventArgs e)
        {
            // RTF byte envelopes need the legacy code pages on .NET; register before any RTF render.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            LogFatalErrors();
            try
            {
                StartV2Shell(e.Args);
            }
            catch (Exception ex)
            {
                // An unwritable profile (roaming folder on a read-only share, locked by policy) used to leave
                // the process running with no window and no explanation. Say which folder failed.
                LogCrash("startup", ex);
                try
                {
                    MessageBox.Show(
                        "Clip could not start because it cannot save to its data folder:" +
                        Environment.NewLine + Environment.NewLine + Config.DataDir + Environment.NewLine + Environment.NewLine +
                        "Make sure the folder is not read-only, then start Clip again.",
                        Product, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch (Exception) { } // no message pump yet: a silent exit beats a second crash
                // A second launch must not find the show event of a process that failed to start.
                try { _showSignal?.Dispose(); } catch (ObjectDisposedException) { } // already released on a clean path
                Shutdown();
            }
        }

        /// <summary>
        /// The process vanishing without a dialog was reported twice. There is no crash handler in a WPF
        /// tray app by default, so the next unexplained exit leaves a one-line reason in crash.log.
        /// </summary>
        void LogFatalErrors()
        {
            // Handled: one failed UI action must not end the tray app and silently stop capture for the day.
            DispatcherUnhandledException += (s, e) => { LogCrash("dispatcher", e.Exception); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash("appdomain", e.ExceptionObject as Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) => LogCrash("task", e.Exception);
        }

        internal static void LogCrash(string source, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Config.DataDir);
                string path = Path.Combine(Config.DataDir, "crash.log");
                // One previous generation only: a crash loop must not grow the file without bound.
                try
                {
                    if (new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".1", overwrite: true);
                }
                catch (IOException) { } // another writer owns it; appending is still useful
                File.AppendAllText(path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (IOException) { } // a crash log that itself crashes is worse than no crash log
            catch (UnauthorizedAccessException) { } // same reason: a failed log must never throw
        }

        string _appliedResolvedTheme;

        /// <summary>Applies the configured theme and returns the resolved "light"/"dark".</summary>
        string ApplyTheme(string theme)
        {
            theme = ResolveTheme(theme, Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1));
            // UserPreferenceChanged fires for display, power, mouse and colour changes too: only swap the
            // dictionaries when the resolved light/dark actually changed (otherwise every resource re-walks).
            if (theme == _appliedResolvedTheme) return theme;
            _appliedResolvedTheme = theme;
            var name = theme == "light" ? "Light" : "Dark";
            Resources.MergedDictionaries[0] =
                new ResourceDictionary { Source = new Uri($"pack://application:,,,/UI/Themes/{name}.xaml") };
            return theme;
        }

        /// <summary>
        /// The one polarity (HKCU AppsUseLightTheme: 0 = dark, 1 = light); the value is passed in so both
        /// branches are provable without changing the user's Windows theme. The web host calls this too.
        /// </summary>
        internal static string ResolveTheme(string choice, object appsUseLightTheme)
        {
            if (choice != "system") return choice == "light" ? "light" : "dark";
            return appsUseLightTheme is int i && i == 0 ? "dark" : "light";
        }

        /// <summary>
        /// A theme saved from the web settings: the raw choice drives the WPF dictionaries and the
        /// Windows watcher, while the page hears the resolved mode from the host's reply and event.
        /// </summary>
        internal string ApplyThemeFromSettings(string choice)
        {
            SystemEvents.UserPreferenceChanged -= OnThemePreferenceChanged;
            _themeSetting = choice; // the watcher and ExitV2 both read the raw choice
            if (choice == "system") SystemEvents.UserPreferenceChanged += OnThemePreferenceChanged;
            return ApplyTheme(choice);
        }
    }
}
