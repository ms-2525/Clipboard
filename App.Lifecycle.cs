using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;
using Clip.UI;
using Microsoft.Win32;

namespace Clip
{
    public partial class App
    {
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
                    catch (TaskCanceledException) { return; } // shutting down: queued UI work was cancelled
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
                Notify($"{_cfg.Hotkey} is already used by another app, so Clip cannot use it. Choose a different shortcut in Settings.");
                popup.Dispose();
            }
            if (plain.Registered) _hotkeyPlain = plain;
            else
            {
                _shell?.NotifyHotkeyFailed(_cfg.HotkeyPlain);
                Notify($"{_cfg.HotkeyPlain} is already used by another app, so Clip cannot use it. Choose a different shortcut in Settings.");
                plain.Dispose();
            }
        }

    /// <summary>Follows Windows light/dark while the setting is "system"; the page hears only real changes.</summary>
        void WatchTheme()
        {
            if (_themeSetting == "system") SystemEvents.UserPreferenceChanged += OnThemePreferenceChanged;
        }

        void OnThemePreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            PostToUi(DispatcherPriority.Normal, () =>
            {
                string resolved = ApplyTheme(_themeSetting);
                if (resolved == _cfg.Theme) return;
                _cfg.Theme = resolved;
                _shell?.NotifyThemeChanged(resolved);
            });
        }

        /// <summary>Rule: every ordinary toast popup honours the Notifications setting; page/shell notices keep their own channels.</summary>
        void Notify(string message)
        {
            if (!_cfg.Notification.Enabled) return;
            _notif?.ShowMessage(message);
        }

        /// <summary>Marshals a capture-thread event to the UI; a dispatcher already shutting down drops the post.</summary>
        void PostToUi(DispatcherPriority priority, Action action)
        {
            try { Dispatcher.BeginInvoke(priority, action); }
            catch (InvalidOperationException) { } // shutting down: nothing left to update
            catch (TaskCanceledException) { } // shutting down: queued UI work was cancelled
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
