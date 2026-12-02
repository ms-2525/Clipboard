using System;
using System.Collections.Generic;
using System.Linq;

namespace Clip.Interop
{
    /// <summary>
    /// The pure key-sequence rules behind paste and the hotkey release, with the keyboard state passed in so they
    /// are testable. The one rule: a key-up is only ever sent for a key that is actually down. A key-up for a key
    /// that was never down leaves the synthetic keyboard state inconsistent and the chord that follows is swallowed.
    /// </summary>
    internal static class KeyChords
    {
        internal const uint KeyUp = 0x2;
        internal const ushort Shift = 0x10;
        internal const ushort Control = 0x11;
        internal const ushort Menu = 0x12;
        internal const ushort V = 0x56;
        internal const ushort LWin = 0x5B;
        internal const ushort RWin = 0x5C;
        internal const ushort Mask = 0xE8; // unassigned: no character, no accelerator, nothing to react

        static readonly ushort[] Modifiers = { Control, Menu, Shift, LWin, RWin };

        /// <summary>The modifiers currently held down, in a fixed order.</summary>
        internal static List<ushort> Held(Func<ushort, bool> isDown) => Modifiers.Where(isDown).ToList();

        /// <summary>Ctrl+V, preceded by a key-up for each modifier that is still held (the last-resort release).</summary>
        internal static List<(ushort vk, uint flags)> Paste(Func<ushort, bool> isDown)
        {
            var sequence = Held(isDown).Select(vk => (vk, KeyUp)).ToList();
            sequence.Add((Control, 0));
            sequence.Add((V, 0));
            sequence.Add((V, KeyUp));
            sequence.Add((Control, KeyUp));
            return sequence;
        }

        /// <summary>
        /// What WM_HOTKEY sends for a combo with Alt/Win: nothing when no modifier is held; otherwise, if Alt or Win
        /// is held, an unassigned-key tap first (AutoHotkey's menu-mask trick, so the old window's Alt release is
        /// not read as a bare Alt press that opens its menu), then a key-up for each held modifier only.
        /// </summary>
        internal static List<(ushort vk, uint flags)> HotkeyRelease(Func<ushort, bool> isDown)
        {
            var held = Held(isDown);
            var sequence = new List<(ushort vk, uint flags)>();
            if (held.Count == 0) return sequence;
            if (held.Contains(Menu) || held.Contains(LWin) || held.Contains(RWin))
            {
                sequence.Add((Mask, 0));
                sequence.Add((Mask, KeyUp));
            }
            sequence.AddRange(held.Select(vk => (vk, KeyUp)));
            return sequence;
        }
    }
}
