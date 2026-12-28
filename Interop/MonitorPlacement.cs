using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Clip.Interop
{
    /// <summary>
    /// Resolves the monitor that owns the active window and places a window on it at that monitor's
    /// own DPI. WPF applies <see cref="Window.Left"/>/<see cref="Window.Top"/> through the transform of
    /// the monitor the HWND is CURRENTLY on, so DIP coordinates written for a different monitor land at
    /// the wrong physical point — measured on a mixed-DPI setup: a 175 % target received 1.5-scaled
    /// coordinates and the window straddled the seam between two screens. The fix is two-phase: move the
    /// HWND onto the target monitor first (WM_DPICHANGED is processed synchronously inside SetWindowPos),
    /// then write the DIP geometry, which now maps 1:1 to the target's scale. No monitor is assumed to be
    /// first, primary, positive-coordinate, a particular size, or a particular DPI.
    /// </summary>
    internal static class MonitorPlacement
    {
        const uint MONITOR_DEFAULTTOPRIMARY = 1;
        const uint MONITOR_DEFAULTTONEAREST = 2;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;

        /// <summary>One monitor's work area in physical pixels plus its physical-pixels-per-DIP scale.</summary>
        public readonly struct Monitor
        {
            public Monitor(int left, int top, int width, int height, double scale)
                : this(left, top, width, height, scale, "") { }

            public Monitor(int left, int top, int width, int height, double scale, string device)
            {
                WorkLeft = left;
                WorkTop = top;
                WorkWidth = width;
                WorkHeight = height;
                Scale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
                Device = device ?? "";
            }

            public int WorkLeft { get; }
            public int WorkTop { get; }
            public int WorkWidth { get; }
            public int WorkHeight { get; }
            public double Scale { get; }
            /// <summary>Win32 monitor device name ("\\.\DISPLAY1"), used to match a snapshot to a live monitor.</summary>
            public string Device { get; }

            public double DipWidth => WorkWidth / Scale;
            public double DipHeight => WorkHeight / Scale;
            public double DipLeft => WorkLeft / Scale;
            public double DipTop => WorkTop / Scale;
        }

        /// <summary>Monitor of a specific window (used at capture time for the source app), in physical pixels.</summary>
        public static Monitor FromWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return Cursor();
            IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return Cursor();
            return TryDescribe(monitor, window, out Monitor described) ? described : Describe(monitor, window);
        }

        /// <summary>
        /// The monitor of the window the user was working in: what Alt+V was pressed over, and — since a
        /// toast never takes focus — the app a capture came from. Falls back to the cursor's monitor when
        /// nothing owns the foreground (the desktop itself), then to the primary if no monitor is named.
        /// </summary>
        public static Monitor Active() => FromWindow(NativeMethods.GetForegroundWindow());

        /// <summary>The monitor under the mouse pointer.</summary>
        public static Monitor Cursor()
        {
            GetCursorPos(out POINT point);
            return Describe(MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST), NativeMethods.GetForegroundWindow());
        }

        /// <summary>
        /// The user's main display — Windows Settings → "Make this my main display", i.e. the primary
        /// monitor. The origin (0,0) of virtual-screen coordinates is always on the primary monitor, so
        /// MONITOR_DEFAULTTOPRIMARY names it regardless of its size, position or DPI.
        /// </summary>
        public static Monitor Primary()
            => Describe(MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY), NativeMethods.GetForegroundWindow());

        /// <summary>
        /// Resolves a captured source-monitor snapshot to the live monitor. A matching device wins so a
        /// moved/scaled monitor reports its current work area and DPI; a removed or unreadable source
        /// falls back to the active monitor (which itself falls back to cursor, then primary).
        /// </summary>
        public static Monitor Resolve(Monitor snapshot)
        {
            if (!(snapshot.Scale > 0) || snapshot.WorkWidth <= 0 || snapshot.WorkHeight <= 0) return Active();
            IntPtr hint = NativeMethods.GetForegroundWindow();
            if (!string.IsNullOrEmpty(snapshot.Device))
                return TryFindDevice(snapshot.Device, hint, out Monitor live) ? live : Active();

            // No device identity (older/manual snapshot): a live monitor covering the stored work area still matches.
            var rect = new RECT
            {
                Left = snapshot.WorkLeft,
                Top = snapshot.WorkTop,
                Right = snapshot.WorkLeft + snapshot.WorkWidth,
                Bottom = snapshot.WorkTop + snapshot.WorkHeight
            };
            IntPtr monitor = MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST);
            return monitor != IntPtr.Zero && TryDescribe(monitor, hint, out Monitor described)
                ? described : Active();
        }

        static bool TryFindDevice(string device, IntPtr hwndHint, out Monitor live)
        {
            bool found = false;
            Monitor described = default;
            bool OnMonitor(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)
            {
                if (TryDescribe(hMonitor, hwndHint, out Monitor m) &&
                    string.Equals(m.Device, device, StringComparison.OrdinalIgnoreCase))
                {
                    described = m;
                    found = true;
                    return false;
                }
                return true;
            }
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, OnMonitor, IntPtr.Zero);
            live = described;
            return found;
        }

        /// <summary>Lands <paramref name="window"/>'s HWND on <paramref name="target"/> and lets WM_DPICHANGED run now,
        /// so any DIP geometry written afterwards maps 1:1 to that monitor's scale. Position only; size is
        /// left untouched. Safe before the first Show (the handle is created on demand).
        /// </summary>
        public static void MoveTo(Window window, Monitor target)
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            int ax = target.WorkLeft + target.WorkWidth / 2;
            int ay = target.WorkTop + target.WorkHeight / 2;
            SetWindowPos(hwnd, IntPtr.Zero, ax, ay, 0, 0, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSIZE);
        }

        /// <summary>
        /// Centers a <paramref name="dipWidth"/>×<paramref name="dipHeight"/> window on the active monitor's
        /// work area, clamped fully inside it with <paramref name="margin"/> DIP of breathing room. Safe
        /// before the first Show: the handle is created on demand and moved while hidden, so no frame
        /// flashes at the old position.
        /// </summary>
        public static void CenterOnActiveMonitor(Window window, double dipWidth, double dipHeight, double margin = 12)
            => PlaceOn(window, Active(), dipWidth, dipHeight, margin);

        /// <summary>Centers a window on a specific monitor (when the target is already known).</summary>
        public static void PlaceOn(Window window, Monitor target, double dipWidth, double dipHeight, double margin)
        {
            // Phase 1: land the HWND on the target monitor (position only, size untouched). This is what
            // makes WM_DPICHANGED fire now, so phase 2's DIP math is interpreted at the target's scale.
            MoveTo(window, target);

            // Phase 2: DIP geometry at the target's scale, clamped to its work area.
            double width = Math.Min(dipWidth, Math.Max(240, target.DipWidth - margin * 2));
            double height = Math.Min(dipHeight, Math.Max(200, target.DipHeight - margin * 2));
            double left = target.DipLeft + margin + Math.Max(0, (target.DipWidth - margin * 2 - width) / 2);
            double top = target.DipTop + margin + Math.Max(0, (target.DipHeight - margin * 2 - height) / 2);

            // Snap to whole physical pixels so a fractional DIP origin cannot blur the surface.
            double scale = target.Scale;
            window.Width = width;
            window.Height = height;
            window.Left = Math.Round(left * scale) / scale;
            window.Top = Math.Round(top * scale) / scale;
        }

        static Monitor Describe(IntPtr monitor, IntPtr hwndHint = default)
        {
            if (TryDescribe(monitor, hwndHint, out Monitor described)) return described;

            // The named monitor could not be read. Use the monitor under the cursor, not the
            // primary work area: a second screen is where the pointer is.
            GetCursorPos(out POINT point);
            IntPtr nearest = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
            if (nearest != IntPtr.Zero && nearest != monitor && TryDescribe(nearest, hwndHint, out described))
                return described;

            IntPtr primary = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
            if (primary != IntPtr.Zero && primary != monitor && TryDescribe(primary, hwndHint, out described))
                return described;

            // Last resort: WPF reports the primary work area in DIPs; convert with the system DPI so
            // the returned rect stays physical pixels and comes with its real scale.
            Rect wa = SystemParameters.WorkArea;
            double scale = SystemDpi() / 96.0;
            if (!(scale > 0) || !double.IsFinite(scale)) scale = 1.0;
            return new Monitor(
                (int)Math.Round(wa.Left * scale),
                (int)Math.Round(wa.Top * scale),
                (int)Math.Round(wa.Width * scale),
                (int)Math.Round(wa.Height * scale),
                scale);
        }

        static uint SystemDpi()
        {
            uint dpi = GetDpiForSystem();
            if (dpi > 0) return dpi;
            uint desktop = GetDpiForWindow(GetDesktopWindow());
            return desktop > 0 ? desktop : 96;
        }

        static bool TryDescribe(IntPtr monitor, IntPtr hwndHint, out Monitor described)
        {
            described = default;
            if (monitor == IntPtr.Zero) return false;
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = "" };
            if (!GetMonitorInfo(monitor, ref info)) return false;

            RECT work = info.rcWork;
            int width = work.Right - work.Left;
            int height = work.Bottom - work.Top;
            if (width <= 0 || height <= 0) return false;

            double scale = ScaleFor(monitor, hwndHint);
            described = new Monitor(work.Left, work.Top, width, height, scale, info.szDevice);
            return true;
        }

        static double ScaleFor(IntPtr monitor, IntPtr hwndHint)
        {
            // Window DPI first: GetDpiForMonitor is not recommended from per-monitor-aware threads.
            if (hwndHint != IntPtr.Zero && MonitorFromWindow(hwndHint, MONITOR_DEFAULTTONEAREST) == monitor)
            {
                double fromWindow = GetDpiForWindow(hwndHint) / 96.0;
                if (IsSaneScale(fromWindow)) return fromWindow;
            }
            if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0)
            {
                double fromMonitor = dpiX / 96.0;
                if (IsSaneScale(fromMonitor)) return fromMonitor;
            }
            if (GetScaleFactorForMonitor(monitor, out int factor) == 0)
            {
                double fromScale = factor / 100.0;
                if (IsSaneScale(fromScale)) return fromScale;
            }
            double system = SystemDpi() / 96.0;
            return IsSaneScale(system) ? system : 1.0;
        }

        static bool IsSaneScale(double scale) => double.IsFinite(scale) && scale >= 1.0;

        [StructLayout(LayoutKind.Sequential)]
        struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        static extern IntPtr GetDesktopWindow();

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("shcore.dll")]
        static extern int GetScaleFactorForMonitor(IntPtr monitor, out int deviceScaleFactor);
    }
}
