using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Clip.Interop
{
    /// <summary>
    /// The tray right-click menu as a real Win32 popup menu (TrackPopupMenuEx): Windows places it at the
    /// icon on any monitor/DPI, keeps it off the taskbar, and dismisses it on outside click or Esc. Replaces
    /// a WPF ContextMenu on a 1px helper window that kept landing in the wrong place or flickering.
    /// </summary>
    internal static class TrayMenu
    {
        /// <summary>One row. Text null = separator; Checked null = no tick column state.</summary>
        internal readonly record struct Item(string Text, Action Run, bool Enabled = true, bool? Checked = null);

        static HwndSource _owner;
        static bool _open;
        static long _lastOpen;

        /// <summary>Shows the menu at the cursor and runs the chosen row after it closes. Re-entrant calls are ignored.</summary>
        internal static void Show(IReadOnlyList<Item> items, bool dark)
        {
            // One right-click raises both a mouse-up and WM_CONTEXTMENU: the second must not open a second menu.
            long now = Environment.TickCount64;
            if (_open || now - _lastOpen < 300) return;
            _open = true;
            _lastOpen = now;
            IntPtr menu = IntPtr.Zero;
            try
            {
                // Hidden top-level owner (not message-only: a message-only window can never take foreground).
                _owner ??= new HwndSource(new HwndSourceParameters("ClipTrayMenu") { Width = 0, Height = 0, WindowStyle = 0 });
                IntPtr hwnd = _owner.Handle;
                ApplyTheme(dark);
                menu = CreatePopupMenu();
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it.Text == null) { AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                    uint flags = MF_STRING | (it.Enabled ? 0 : MF_GRAYED) | (it.Checked == true ? MF_CHECKED : 0);
                    AppendMenu(menu, flags, (UIntPtr)(uint)(i + 1), it.Text);
                }
                GetCursorPos(out var pt);
                // Open upward from a bottom taskbar, downward from a top one; Windows handles left/right edges.
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y)).Bounds;
                uint align = pt.Y > screen.Top + screen.Height / 2 ? TPM_BOTTOMALIGN : TPM_TOPALIGN;
                // Documented requirement: the owner must be foreground or the menu never dismisses. Plain call, no
                // ForegroundApp.Force: the shell already grants a clicked tray icon foreground, and Force's
                // AttachThreadInput to a hung foreground app (busy Outlook/Excel) froze Clip with it.
                SetForegroundWindow(hwnd);
                int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_WORKAREA | align, pt.X, pt.Y, hwnd, IntPtr.Zero);
                PostMessage(hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero); // KB135788: lets the next open dismiss correctly
                if (cmd > 0 && cmd <= items.Count) items[cmd - 1].Run?.Invoke();
            }
            finally
            {
                if (menu != IntPtr.Zero) DestroyMenu(menu);
                _open = false;
            }
        }

        internal static void Dispose()
        {
            _owner?.Dispose();
            _owner = null;
        }

        /// <summary>Dark/light popup menus to match the app (uxtheme ordinals 135/136, Windows 10 1903+).</summary>
        static void ApplyTheme(bool dark)
        {
            try
            {
                SetPreferredAppMode(dark ? 2 /* ForceDark */ : 3 /* ForceLight */);
                FlushMenuThemes();
            }
            catch (EntryPointNotFoundException) { } // older Windows: the menu just stays in the system colours
        }

        const uint MF_STRING = 0x0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
        const uint TPM_TOPALIGN = 0x0, TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100, TPM_WORKAREA = 0x10000;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();
    }
}
