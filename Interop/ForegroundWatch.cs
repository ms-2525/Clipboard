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
        readonly ManualResetEventSlim _wake = new ManualResetEventSlim(false);
        Thread _thread;
        IntPtr _shell;
        long _handle;
        bool _stopped;

        internal IntPtr Target => new IntPtr(Interlocked.Read(ref _handle));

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
            while (!_wake.Wait(IntervalMs))
                Observe();
        }

        /// <summary>One sample. ShowShell calls this on the UI thread when the 200 ms poll may be one window behind.</summary>
        internal void Observe() => Remember(NativeMethods.GetForegroundWindow());

        /// <summary>
        /// Only another app's window can be a paste target: never Clip's own (tray host, toast), and never the
        /// taskbar or tray overflow, which hold the foreground for the moment of a tray-icon click.
        /// </summary>
        internal void Remember(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == _shell) return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _selfPid) return;
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (PasteTargetWindow.IsTaskbarOrOverflow(cls.ToString())) return;
            Interlocked.Exchange(ref _handle, hwnd.ToInt64());
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    }
}
