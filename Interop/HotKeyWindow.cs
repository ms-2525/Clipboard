using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>Global hotkey on a message-only window. Parsing is explicit: Keys' friendly names would map "1" to a mouse button.</summary>
    internal sealed class HotKeyWindow : IDisposable
    {
        const int WM_HOTKEY = 0x0312;
        const uint MOD_NOREPEAT = 0x4000;

        readonly HwndSource _src;
        readonly Action _pressed;
        readonly bool _maskModifier;

        public bool Registered { get; }
        public string Combo { get; }

        public HotKeyWindow(string combo, Action pressed)
        {
            _pressed = pressed;
            Combo = combo ?? "";
            var p = new HwndSourceParameters("ClipHotkey") { ParentWindow = (IntPtr)(-3) }; // -3 == HWND_MESSAGE
            _src = new HwndSource(p);

            bool valid = HotkeyRules.TryParse(Combo, out uint mods, out uint vk);
            _maskModifier = (mods & (HotkeyRules.MOD_ALT | HotkeyRules.MOD_WIN)) != 0;
            // A modifier-less or key-less binding is a settings error, not something to silently register.
            if (valid)
                Registered = RegisterHotKey(_src.Handle, 1, mods | MOD_NOREPEAT, vk); // a held combo fires once, never types stray keys

            _src.AddHook(Hook);
        }

        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt64() == 1)
            {
                // Both are milliseconds since boot; the unchecked difference survives the 49-day wrap.
                int late = unchecked(Environment.TickCount - GetMessageTime());
                if (late > 500) DiagLog.Write("hotkey", $"{Combo} fired {late} ms late (queued during a freeze)");
                // Before the popup takes focus: the menu Alt is about to open belongs to the window that
                // has focus right now (Alt+V then Down opened that window's system menu).
                if (_maskModifier) PasteInjector.ReleaseHotkeyModifiers();
                _pressed?.Invoke();
                handled = true;
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (Registered) UnregisterHotKey(_src.Handle, 1);
            _src.Dispose();
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);

        [DllImport("user32.dll")]
        static extern int GetMessageTime();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    }
}
