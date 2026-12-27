using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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
        /// Pid -> (app, title). Clip's own windows are never attributed as the source: a copy made from the popup or
        /// the hotkey host would otherwise be recorded as "Clip A ClipHotkey". Product name only, no internal names.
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

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);

        [StructLayout(LayoutKind.Sequential)]
        struct GuiThreadInfo
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public int left, top, right, bottom; // rcCaret
        }

        const int SW_RESTORE = 9;

        /// <summary>
        /// True when the thread that owns <paramref name="hwnd"/> has a focus window: the app is not just
        /// "in front", it has a control that will receive the next key. Together with a foreground check this is
        /// the deterministic "ready for Ctrl+V" signal that replaced a fixed settle delay.
        /// </summary>
        internal static bool HasFocusWindow(IntPtr hwnd)
        {
            uint thread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
            var info = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
            return thread != 0 && GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero;
        }

        /// <summary>
        /// Normal activation only: allowed while Clip owns the foreground or just got the hotkey. No input-queue
        /// attach, so a hung target cannot block the caller. Only a minimized window is restored: SW_RESTORE
        /// would also un-maximize Excel/Tally.
        /// </summary>
        internal static bool TryActivate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (NativeMethods.GetForegroundWindow() == hwnd) return true;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            return NativeMethods.GetForegroundWindow() == hwnd;
        }

        static int _attaching;
        const int AttachTimeoutMs = 300;

        /// <summary>
        /// Forces <paramref name="hwnd"/> to the foreground. The attach is to the thread that owns the
        /// foreground, not to the target: that is what makes SetForegroundWindow succeed while another app
        /// is active. Without it a hotkey that arrives on a hidden message window shows the popup behind the
        /// current app, every keystroke keeps going to that app, and the popup looks dead.
        /// The attach shares input state with the foreground app and can hang on a stuck one, so it runs on a
        /// throwaway background thread with a bounded wait: the UI thread never freezes on another app.
        /// </summary>
        internal static bool Force(IntPtr hwnd)
        {
            if (TryActivate(hwnd)) return true;
            if (hwnd == IntPtr.Zero) return false;
            // shortcut: a hung attach thread is abandoned and at most one runs at a time; a later show uses normal activation.
            if (Interlocked.CompareExchange(ref _attaching, 1, 0) != 0)
                return NativeMethods.GetForegroundWindow() == hwnd;
            bool activated = false;
            var attach = new Thread(() =>
            {
                try
                {
                    IntPtr foreground = NativeMethods.GetForegroundWindow();
                    uint foregroundThread = foreground == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(foreground, out _);
                    uint self = GetCurrentThreadId();
                    bool attached = foregroundThread != 0 && foregroundThread != self
                        && AttachThreadInput(self, foregroundThread, true);
                    try
                    {
                        BringWindowToTop(hwnd);
                        SetForegroundWindow(hwnd);
                    }
                    finally
                    {
                        if (attached) AttachThreadInput(self, foregroundThread, false);
                    }
                    activated = NativeMethods.GetForegroundWindow() == hwnd;
                }
                finally { Volatile.Write(ref _attaching, 0); }
            })
            { IsBackground = true, Name = "Clip foreground attach" };
            attach.Start();
            attach.Join(AttachTimeoutMs);
            return activated || NativeMethods.GetForegroundWindow() == hwnd;
        }
    }
}
