using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Clip.Interop
{
    /// <summary>
    /// Windows 11 chrome for an OPAQUE borderless window. A layered window (AllowsTransparency)
    /// loses ClearType on every glyph, so the rounded corner and the drop shadow come from DWM here.
    /// </summary>
    internal static class WindowChrome
    {
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWA_CLOAK = 13;
        const int DWMWCP_ROUND = 2;

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS
        {
            public int Left, Right, Top, Bottom;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int WS_EX_TOPMOST = 0x8;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        /// <summary>The OS rounds the window at 8 DIP; the DWM frame supplies the shadow a no-chrome window lacks.</summary>
        public static void Apply(Window window) => Apply(window, false);

        /// <summary>
        /// <paramref name="topmost"/> pins the window above normal windows. The popup needs it: after an
        /// editor session it could stay VISIBLE but behind another app, so Alt+V looked dead (ACC-v2 P1).
        /// </summary>
        public static void Apply(Window window, bool topmost)
        {
            var h = new WindowInteropHelper(window).Handle;
            if (h == IntPtr.Zero) return;

            // A borderless window with no owner lands in Alt-Tab unless it says otherwise.
            IntPtr ex = NativeMethods.GetWindowLongPtr(h, GWL_EXSTYLE) | (nint)WS_EX_TOOLWINDOW;
            if (topmost) ex |= (nint)WS_EX_TOPMOST;
            NativeMethods.SetWindowLongPtr(h, GWL_EXSTYLE, ex);
            // Flush the style change to the non-client frame without moving, resizing or activating.
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

            // A 1 px frame is the trigger DWM needs to draw a shadow around a WS_POPUP window.
            var margin = new MARGINS { Left = 1, Right = 1, Top = 1, Bottom = 1 };
            DwmExtendFrameIntoClientArea(h, ref margin);

            if (topmost) Raise(window);
        }

        /// <summary>
        /// Hides a window without SW_HIDE: DWM keeps composing it while cloaked, so WPF's render target
        /// stays enabled and the next frame is ready the instant the cloak is lifted. False when DWM
        /// refuses (composition unavailable): callers fall back to ShowWindow.
        /// </summary>
        public static bool SetCloaked(Window window, bool cloaked)
        {
            var h = new WindowInteropHelper(window).Handle;
            if (h == IntPtr.Zero) return false;
            int value = cloaked ? 1 : 0;
            return DwmSetWindowAttribute(h, DWMWA_CLOAK, ref value, sizeof(int)) == 0;
        }

        /// <summary>Re-asserts the top of the z-order without touching size, position or focus.</summary>
        public static void Raise(Window window)
        {
            var h = new WindowInteropHelper(window).Handle;
            if (h == IntPtr.Zero) return;
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }
}
