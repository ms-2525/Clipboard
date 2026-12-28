using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The single hotkey combo parser: the settings validator and the hotkey window both use
    /// HotkeyRules.TryParse, so a combo accepted in Settings is the same one registration parses.
    /// </summary>
    public class HotkeyRulesTests
    {
        [Theory]
        [InlineData("Ctrl+A", 2u, 0x41u)]
        [InlineData("control+shift+z", 6u, 0x5Au)]
        [InlineData("Alt+F1", 1u, 0x70u)]
        [InlineData("Win+F24", 8u, 0x87u)]
        [InlineData("Ctrl+Alt+0", 3u, 0x30u)]
        [InlineData(" Ctrl + a ", 2u, 0x41u)]
        [InlineData("Ctrl+`", 2u, 0xC0u)]
        [InlineData("Ctrl+-", 2u, 0xBDu)]
        [InlineData("Ctrl+=", 2u, 0xBBu)]
        [InlineData("Ctrl+[", 2u, 0xDBu)]
        [InlineData("Ctrl+]", 2u, 0xDDu)]
        [InlineData("Ctrl+;", 2u, 0xBAu)]
        [InlineData("Ctrl+'", 2u, 0xDEu)]
        [InlineData("Ctrl+,", 2u, 0xBCu)]
        [InlineData("Ctrl+.", 2u, 0xBEu)]
        [InlineData("Ctrl+/", 2u, 0xBFu)]
        [InlineData(@"Ctrl+\", 2u, 0xDCu)]
        [InlineData("Ctrl+Enter", 2u, 0x0Du)]
        [InlineData("Ctrl+Return", 2u, 0x0Du)]
        [InlineData("Ctrl+Esc", 2u, 0x1Bu)]
        [InlineData("Ctrl+Escape", 2u, 0x1Bu)]
        [InlineData("Ctrl+Space", 2u, 0x20u)]
        [InlineData("Ctrl+Tab", 2u, 0x09u)]
        [InlineData("Alt+PrintScreen", 1u, 0x2Cu)]
        public void TryParse_ValidCombos(string combo, uint expectedMods, uint expectedVk)
        {
            Assert.True(HotkeyRules.TryParse(combo, out uint mods, out uint vk));
            Assert.Equal(expectedMods, mods);
            Assert.Equal(expectedVk, vk);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("Ctrl")]
        [InlineData("Ctrl+Alt")]
        [InlineData("A")]
        [InlineData("F1")]
        [InlineData("Ctrl+Unknown")]
        [InlineData("Ctrl+A+B")]
        [InlineData("Ctrl+A+Unknown")]
        [InlineData("Ctrl+")]
        [InlineData("+A")]
        [InlineData("Ctrl+F0")]
        [InlineData("Ctrl+F25")]
        [InlineData("Ctrl+AB")]
        public void TryParse_InvalidCombos_ReturnsFalse(string combo)
        {
            Assert.False(HotkeyRules.TryParse(combo, out uint mods, out uint vk));
            Assert.Equal(0u, mods);
            Assert.Equal(0u, vk);
        }
    }
}
