using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Clip.Interop
{
    internal static class ForegroundApp
    {
        /// <summary>Process name and window title of the app that currently owns the screen.</summary>
        public static (string app, string title) Get()
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ("", "");

            var sb = new StringBuilder(512);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return Attribute(sb.ToString(), pid, Environment.ProcessId);
        }

        /// <summary>
        /// Pid → (app, title). Clip's own windows are never attributed as the source: a copy made from the popup or
        /// the hotkey host would otherwise be recorded as "Clip · ClipHotkey". Product name only, no internal names.
        /// </summary>
        internal static (string app, string title) Attribute(string windowTitle, uint pid, int selfPid)
        {
            if (pid == 0) return ("", windowTitle);
            if (pid == (uint)selfPid) return (Process.GetCurrentProcess().ProcessName, "");

            if (!ProcessNameCache.TryGet(pid, out var name))
            {
                try { name = Process.GetProcessById((int)pid).ProcessName; }
                catch { name = ""; } // the process exited between the clipboard change and this read
                ProcessNameCache.Remember(pid, name);
            }
            return (name, windowTitle);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BringWindowToTop(IntPtr hwnd);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsIconic(IntPtr hwnd);

        const int SW_RESTORE = 9;

        /// <summary>
        /// Forces <paramref name="hwnd"/> to the foreground. The attach is to the thread that owns the
        /// foreground, not to the target: that is what makes SetForegroundWindow succeed while another app
        /// is active. Without it a hotkey that arrives on a hidden message window shows the popup behind the
        /// current app, every keystroke keeps going to that app, and the popup looks dead.
        /// </summary>
        internal static bool Force(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (NativeMethods.GetForegroundWindow() == hwnd) return true;

            IntPtr foreground = NativeMethods.GetForegroundWindow();
            uint foregroundThread = foreground == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(foreground, out _);
            uint self = GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != self
                && AttachThreadInput(self, foregroundThread, true);
            try
            {
                // Only a minimized window: SW_RESTORE would also un-maximize Excel/Tally.
                if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(self, foregroundThread, false);
            }
            return NativeMethods.GetForegroundWindow() == hwnd;
        }
    }
}
