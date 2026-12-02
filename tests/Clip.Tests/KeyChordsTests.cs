using System.Collections.Generic;
using System.Linq;
using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    /// <summary>The key-up rule: a key-up goes out only for a modifier that is actually down.</summary>
    public class KeyChordsTests
    {
        static System.Func<ushort, bool> Down(params ushort[] keys) => vk => keys.Contains(vk);

        static readonly (ushort, uint) CtrlV = (KeyChords.Control, 0);

        [Fact]
        public void PasteWithNothingHeldIsJustTheChord()
        {
            var seq = KeyChords.Paste(Down());
            Assert.Equal(new List<(ushort, uint)>
            {
                (KeyChords.Control, 0), (KeyChords.V, 0), (KeyChords.V, KeyChords.KeyUp), (KeyChords.Control, KeyChords.KeyUp)
            }, seq);
        }

        [Fact]
        public void PasteReleasesOnlyTheHeldModifiers()
        {
            var seq = KeyChords.Paste(Down(KeyChords.Menu, KeyChords.Shift));
            Assert.Equal((KeyChords.Menu, KeyChords.KeyUp), seq[0]);
            Assert.Equal((KeyChords.Shift, KeyChords.KeyUp), seq[1]);
            Assert.Equal(CtrlV, seq[2]);
            Assert.Equal(6, seq.Count);
            Assert.DoesNotContain((KeyChords.LWin, KeyChords.KeyUp), seq);
            Assert.DoesNotContain((KeyChords.RWin, KeyChords.KeyUp), seq);
        }

        [Fact]
        public void HotkeyReleaseSendsNothingWhenNoModifierIsHeld()
        {
            Assert.Empty(KeyChords.HotkeyRelease(Down()));
        }

        [Fact]
        public void HotkeyReleaseForAltMasksThenReleasesOnlyAlt()
        {
            var seq = KeyChords.HotkeyRelease(Down(KeyChords.Menu));
            Assert.Equal(new List<(ushort, uint)>
            {
                (KeyChords.Mask, 0), (KeyChords.Mask, KeyChords.KeyUp), (KeyChords.Menu, KeyChords.KeyUp)
            }, seq);
        }

        [Fact]
        public void HotkeyReleaseForCtrlShiftNeedsNoMask()
        {
            var seq = KeyChords.HotkeyRelease(Down(KeyChords.Control, KeyChords.Shift));
            Assert.Equal(new List<(ushort, uint)>
            {
                (KeyChords.Control, KeyChords.KeyUp), (KeyChords.Shift, KeyChords.KeyUp)
            }, seq);
        }

        [Fact]
        public void HeldReportsOnlyModifiersNotPlainKeys()
        {
            Assert.Equal(new List<ushort> { KeyChords.Control }, KeyChords.Held(Down(KeyChords.Control, KeyChords.V)));
        }
    }
}
