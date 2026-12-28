using System;

namespace Clip.Interop
{
    /// <summary>
    /// The one hotkey combo parser shared by the settings validator and the hotkey window.
    /// Friendly names Settings emits: A-Z, 0-9, F1-F24 and the OEM key rows, after one or more
    /// modifiers (alt, ctrl/control, shift, win). Exactly one key token is required.
    /// </summary>
    internal static class HotkeyRules
    {
        internal const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8;

        internal static bool TryParse(string combo, out uint mods, out uint vk)
        {
            mods = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(combo)) return false;

            uint m = 0, k = 0;
            bool sawKey = false;
            foreach (var raw in combo.Split('+'))
            {
                var part = raw.Trim().ToLowerInvariant();
                if (part.Length == 0) return false;
                switch (part)
                {
                    case "alt": m |= MOD_ALT; continue;
                    case "ctrl":
                    case "control": m |= MOD_CONTROL; continue;
                    case "shift": m |= MOD_SHIFT; continue;
                    case "win": m |= MOD_WIN; continue;
                }
                uint mapped = VirtualKey(part);
                if (mapped == 0 || sawKey) return false;
                k = mapped;
                sawKey = true;
            }
            if (m == 0 || k == 0) return false;
            mods = m;
            vk = k;
            return true;
        }

        static uint VirtualKey(string part)
        {
            if (part.Length == 1)
            {
                char c = part[0];
                if (c >= 'a' && c <= 'z') return (uint)(0x41 + (c - 'a'));
                if (c >= '0' && c <= '9') return (uint)(0x30 + (c - '0'));
                switch (c)
                {
                    case '`': return 0xC0;  // VK_OEM_3
                    case '-': return 0xBD;  // VK_OEM_MINUS
                    case '=': return 0xBB;  // VK_OEM_PLUS
                    case '[': return 0xDB;  // VK_OEM_4
                    case ']': return 0xDD;  // VK_OEM_6
                    case ';': return 0xBA;  // VK_OEM_1
                    case '\'': return 0xDE; // VK_OEM_7
                    case ',': return 0xBC;  // VK_OEM_COMMA
                    case '.': return 0xBE;  // VK_OEM_PERIOD
                    case '/': return 0xBF;  // VK_OEM_2
                    case '\\': return 0xDC; // VK_OEM_5
                }
                return 0;
            }

            if (part[0] == 'f' && int.TryParse(part.Substring(1), out int fn) && fn >= 1 && fn <= 24)
                return (uint)(0x70 + fn - 1);

            switch (part)
            {
                case "space": return 0x20;
                case "enter":
                case "return": return 0x0D;
                case "tab": return 0x09;
                case "escape":
                case "esc": return 0x1B;
                case "backspace": return 0x08;
                case "insert": return 0x2D;
                case "delete": return 0x2E;
                case "home": return 0x24;
                case "end": return 0x23;
                case "pageup": return 0x21;
                case "pagedown": return 0x22;
                case "left": return 0x25;
                case "up": return 0x26;
                case "right": return 0x27;
                case "down": return 0x28;
                case "printscreen": return 0x2C;
                case "pause": return 0x13;
                case "numlock": return 0x90;
                case "capslock": return 0x14;
            }
            return 0;
        }
    }
}
