using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Core;

namespace Clip.UI
{
    /// <summary>
    /// Owns the one reusable toast window on a dedicated STA Dispatcher thread so a stalled main UI thread
    /// (WebView2, dialogs) can never delay a toast. Operations queue non-blockingly behind the startup warm-up;
    /// the window and its own theme dictionaries are built on that thread, never touching the main app's resources.
    /// </summary>
    public sealed class ToastThread
    {
        const int ShutdownJoinMs = 1500;
        readonly Config _liveConfig;
        readonly Config _toastConfig;
        readonly Thread _thread;
        readonly object _gate = new object();
        readonly Queue<Action> _pending = new Queue<Action>();
        readonly string _themeName;
        Dispatcher _dispatcher;
        NotificationWindow _window;
        bool _closedWindow;
        volatile bool _closed;

        public ToastThread(Config cfg)
        {
            _liveConfig = cfg;
            _toastConfig = new Config { Notification = CopyNotification(cfg.Notification) };
            _themeName = cfg.Theme == "light" ? "Light" : "Dark";
            _thread = new Thread(ThreadBody) { IsBackground = true, Name = "Clip toast" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        void ThreadBody()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.UnhandledException += (s, e) =>
            {
                DiagLog.Write("toast", $"toast dispatcher exception: {e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true;
            };

            NotificationWindow window;
            try
            {
                window = new NotificationWindow(_toastConfig, BuildResources(_themeName));
            }
            catch (Exception ex)
            {
                DiagLog.Write("toast", $"toast thread init failed: {ex.GetType().Name}: {ex.Message}");
                lock (_gate) { _closed = true; _pending.Clear(); }
                try { dispatcher.InvokeShutdown(); } catch (InvalidOperationException) { } // dispatcher never ran
                return;
            }

            bool closing;
            lock (_gate)
            {
                closing = _closed;
                if (!closing)
                {
                    _window = window;
                    _dispatcher = dispatcher;
                    // Warm-up goes first; later dispatches join the same Normal-priority FIFO behind it.
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => RunSafe(window.WarmHidden)));
                    while (_pending.Count > 0)
                        dispatcher.BeginInvoke(DispatcherPriority.Normal, _pending.Dequeue());
                }
                else _pending.Clear(); // closed before init finished: queued work is already cancelled
            }
            if (closing)
            {
                CloseWindow(window);
                try { dispatcher.InvokeShutdown(); } catch (InvalidOperationException) { } // dispatcher never ran
                return;
            }

            try { Dispatcher.Run(); }
            catch (Exception ex)
            {
                DiagLog.Write("toast", $"toast dispatcher stopped: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                CloseWindow(window);
                // Mark closed under the lock: an abnormal dispatcher exit must never leave Post enqueueing forever.
                lock (_gate) { _closed = true; _dispatcher = null; _pending.Clear(); }
            }
        }

        /// <param name="item">Copied on the calling thread so later main-thread mutations cannot race the toast.</param>
        /// <param name="preview">Frozen bitmap from capture; kept as-is across threads.</param>
        /// <param name="queuedAt">Stopwatch timestamp when the event was queued (0 = now); drives stale checks and the queued log.</param>
        /// <param name="force">Settings preview and critical shell-paste feedback bypass the Notifications-enabled gate.</param>
        public void ShowFor(ClipboardItem item, BitmapSource preview = null, long queuedAt = 0, bool force = false)
        {
            if (item == null) return;
            long queued = queuedAt != 0 ? queuedAt : Stopwatch.GetTimestamp();
            var copy = CloneForToast(item);
            var settings = CopyNotification(_liveConfig.Notification);
            TryFreeze(preview);
            Post(() =>
            {
                if (_window == null) return;
                long waited = DiagLog.Ms(queued);
                if (ToastEcho.IsStale(waited))
                {
                    DiagLog.Write("toast", $"skipped stale toast for id {copy.Id} ({copy.Kind}): queued {waited} ms behind the toast thread");
                    return;
                }
                // Re-check live state: turning Notifications off while this toast waits must suppress it.
                if (!force && !(_liveConfig.Notification.Enabled && settings.Enabled))
                {
                    DiagLog.Write("toast", $"skipped toast for id {copy.Id} ({copy.Kind}): notifications are off");
                    return;
                }
                _window.ApplyNotification(settings);
                long built = Stopwatch.GetTimestamp();
                bool attempted = _window.ShowFor(copy, preview);
                if (attempted)
                    DiagLog.Write("toast", $"queued for id {copy.Id} ({copy.Kind}): waited {waited} ms for the toast thread, built in {DiagLog.Ms(built)} ms");
            });
        }

        /// <param name="queuedAt">Stopwatch timestamp when the event was queued (0 = now).</param>
        /// <param name="force">Critical shell-paste feedback bypasses the Notifications-enabled gate.</param>
        public void ShowMessage(string message, long queuedAt = 0, bool force = false)
        {
            string text = message;
            long queued = queuedAt != 0 ? queuedAt : Stopwatch.GetTimestamp();
            var settings = CopyNotification(_liveConfig.Notification);
            Post(() =>
            {
                if (_window == null) return;
                long waited = DiagLog.Ms(queued);
                if (ToastEcho.IsStale(waited))
                {
                    DiagLog.Write("toast", $"skipped stale message: queued {waited} ms behind the toast thread");
                    return;
                }
                if (!force && !(_liveConfig.Notification.Enabled && settings.Enabled))
                {
                    DiagLog.Write("toast", "skipped message: notifications are off");
                    return;
                }
                _window.ApplyNotification(settings);
                _window.ShowMessage(text);
            });
        }

        public void RaiseIfOnScreen() => Post(() => _window?.RaiseIfOnScreen());

        /// <summary>Live theme swap: rebuild the theme dictionary on the toast thread so DynamicResource re-resolves there.</summary>
        public void SetTheme(string resolved)
        {
            string name = resolved == "light" ? "Light" : "Dark";
            Post(() =>
            {
                if (_window == null) return;
                var dicts = _window.Resources.MergedDictionaries;
                if (dicts.Count > 0) dicts[0] = ThemeDictionary(name);
                else dicts.Add(ThemeDictionary(name));
            });
        }

        /// <summary>Closes the toast and stops its dispatcher thread; bounded so a stuck render thread never hangs exit.</summary>
        public void Close()
        {
            Thread thread;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                thread = _thread;
                if (_dispatcher != null)
                {
                    try { _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(ShutdownOnThread)); }
                    catch (InvalidOperationException) { } // dispatcher already shut down
                }
            }
            if (thread == null || thread == Thread.CurrentThread) return;
            if (!thread.Join(ShutdownJoinMs))
                DiagLog.Write("toast", $"toast thread did not stop within {ShutdownJoinMs} ms");
        }

        void ShutdownOnThread()
        {
            CloseWindow(_window);
            try { _dispatcher?.InvokeShutdown(); }
            catch (InvalidOperationException) { } // already shutting down
        }

        void CloseWindow(NotificationWindow window)
        {
            if (window == null || _closedWindow) return;
            _closedWindow = true;
            try { window.DismissNow(); }
            catch (Exception ex) { DiagLog.Write("toast", $"toast dismiss on exit failed: {ex.GetType().Name}: {ex.Message}"); }
            try { window.Close(); }
            catch (Exception ex) { DiagLog.Write("toast", $"toast close on exit failed: {ex.GetType().Name}: {ex.Message}"); }
        }

        void Post(Action action)
        {
            Action safe = () => RunSafe(action);
            lock (_gate)
            {
                if (_closed) return;
                if (_dispatcher == null)
                {
                    _pending.Enqueue(safe);
                    return;
                }
                try { _dispatcher.BeginInvoke(DispatcherPriority.Normal, safe); }
                catch (InvalidOperationException) { } // dispatcher shut down: no toast to update
            }
        }

        void RunSafe(Action action)
        {
            if (_closed) return;
            try { action(); }
            catch (Exception ex)
            {
                DiagLog.Write("toast", $"toast operation failed: {ex.GetType().Name}: {ex.Message}");
                // An exception escaping the toast dispatcher would kill the process; drop this card instead.
            }
        }

        static ResourceDictionary BuildResources(string themeName)
        {
            var root = new ResourceDictionary();
            root.MergedDictionaries.Add(ThemeDictionary(themeName));
            root.MergedDictionaries.Add(Load("pack://application:,,,/UI/Themes/Icons.xaml"));
            root.MergedDictionaries.Add(Load("pack://application:,,,/UI/Themes/Buttons.xaml"));
            root.MergedDictionaries.Add(Load("pack://application:,,,/UI/Themes/Typography.xaml"));
            return root;
        }

        static ResourceDictionary ThemeDictionary(string themeName) =>
            Load($"pack://application:,,,/UI/Themes/{themeName}.xaml");

        static ResourceDictionary Load(string uri) =>
            new ResourceDictionary { Source = new Uri(uri, UriKind.Absolute) };

        static Config.NotificationSettings CopyNotification(Config.NotificationSettings n)
        {
            n ??= new Config.NotificationSettings();
            return new Config.NotificationSettings
            {
                Enabled = n.Enabled,
                DurationMs = n.DurationMs,
                Width = n.Width,
                Height = n.Height,
                Position = n.Position,
                OffsetX = n.OffsetX,
                OffsetY = n.OffsetY,
                ShowApp = n.ShowApp,
                ShowTime = n.ShowTime,
                MainMonitorOnly = n.MainMonitorOnly
            };
        }

        /// <summary>Immutable-for-the-toast copy of the fields NotificationWindow reads, made on the caller's thread.</summary>
        static ClipboardItem CloneForToast(ClipboardItem item) => new ClipboardItem
        {
            Id = item.Id,
            Kind = item.Kind,
            Text = item.Text,
            TextHash = item.TextHash,
            ImageHash = item.ImageHash,
            ToastShape = item.ToastShape,
            ToastPlainText = item.ToastPlainText,
            AppName = item.AppName,
            CapturedAt = item.CapturedAt,
            SizeBytes = item.SizeBytes,
            SourceMonitorLeft = item.SourceMonitorLeft,
            SourceMonitorTop = item.SourceMonitorTop,
            SourceMonitorWidth = item.SourceMonitorWidth,
            SourceMonitorHeight = item.SourceMonitorHeight,
            SourceMonitorScale = item.SourceMonitorScale,
            SourceMonitorDevice = item.SourceMonitorDevice,
            Republished = item.Republished
        };

        static void TryFreeze(BitmapSource preview)
        {
            if (preview == null) return;
            try
            {
                if (!preview.IsFrozen && preview.CanFreeze) preview.Freeze();
            }
            catch (InvalidOperationException)
            {
                // Cross-thread/locked preview: capture already hands over a frozen bitmap.
            }
        }
    }
}
