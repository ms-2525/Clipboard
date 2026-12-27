using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>
    /// Polls the foreground window off the UI thread. GetWindowThreadProcessId and GetClassName have blocked
    /// the dispatcher for seconds, and that thread also shows the toast and the hotkey window.
    /// The hwnd is published with Interlocked only after the checks, so a reader never waits on a lock held
    /// across a Win32 call.
    /// </summary>
    internal sealed class ForegroundWatch
    {
        const int IntervalMs = 200;
        readonly uint _selfPid = (uint)Environment.ProcessId;
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        Thread _thread;
        IntPtr _shell;
        long _handle;
        long _pending;
        volatile bool _stopped;

        internal IntPtr Target
        {
            get
            {
                long raw = Interlocked.Read(ref _handle);
                if (raw == 0) return IntPtr.Zero;
                var hwnd = new IntPtr(raw);
                if (NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd)) return hwnd;
                Interlocked.CompareExchange(ref _handle, 0, raw); // the remembered app closed while the shell was open
                return IntPtr.Zero;
            }
        }

        internal void Start(IntPtr shellHwnd)
        {
            _shell = shellHwnd;
            _thread = new Thread(Loop) { IsBackground = true, Name = "ForegroundWatch" };
            _thread.Start();
        }

        internal void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            _wake.Set();
            // Join on the UI thread would wait out a stuck GetClassName, which is the stall this class exists to leave.
            if (_thread != null && _thread.Join(500))
                _wake.Dispose();
        }

        void Loop()
        {
            while (!_stopped)
            {
                Observe();
                _wake.WaitOne(IntervalMs);
            }
        }

        /// <summary>One sample: a just-activated previous window (from WM_ACTIVATE), else the current foreground.</summary>
        internal void Observe()
        {
            long suggested = Interlocked.Exchange(ref _pending, 0);
            Remember(suggested != 0 ? new IntPtr(suggested) : NativeMethods.GetForegroundWindow());
        }

        /// <summary>Hands a window seen on the UI thread (WM_ACTIVATE's previous foreground) to the background sampler.</summary>
        internal void Suggest(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || _stopped) return;
            Interlocked.Exchange(ref _pending, hwnd.ToInt64());
            _wake.Set();
        }

        /// <summary>
        /// Only another app's visible window can be a paste target: never Clip's own (tray host, toast, shell),
        /// never a closed handle, and never the taskbar or tray overflow, which hold the foreground for the
        /// moment of a tray-icon click.
        /// </summary>
        internal void Remember(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == _shell) return;
            if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd)) return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _selfPid) return;
            if (IsShellSurface(hwnd)) return;
            Interlocked.Exchange(ref _handle, hwnd.ToInt64());
        }

        /// <summary>True for the taskbar and tray overflow windows, which are never a paste target.</summary>
        internal static bool IsShellSurface(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            var cls = new StringBuilder(64);
            return GetClassName(hwnd, cls, cls.Capacity) > 0 && PasteTargetWindow.IsTaskbarOrOverflow(cls.ToString());
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    }
}
