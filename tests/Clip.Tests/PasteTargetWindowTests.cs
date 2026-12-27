using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class PasteTargetWindowTests
    {
        [Theory]
        [InlineData("Shell_TrayWnd")]
        [InlineData("Shell_SecondaryTrayWnd")]
        [InlineData("NotifyIconOverflowWindow")]
        [InlineData("TopLevelWindowForOverflowXamlIsland")]
        public void TaskbarAndOverflowAreNotPasteTargets(string className)
        {
            Assert.True(PasteTargetWindow.IsTaskbarOrOverflow(className));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Chrome_WidgetWin_1")]
        public void ANormalWindowIsAPasteTarget(string className)
        {
            Assert.False(PasteTargetWindow.IsTaskbarOrOverflow(className));
        }

        [Theory]
        [InlineData(true, false, true)]   // Clip's shell still owns the foreground: normal Enter paste
        [InlineData(false, true, true)]   // target already came forward: no steal needed
        [InlineData(false, false, false)] // user switched to another app while Clip was preparing: leave focus alone
        public void OnlyClipOrTheTargetMayHoldTheForegroundWhenPasting(bool clip, bool target, bool allowed)
        {
            Assert.Equal(allowed, PasteTargetWindow.MayTakeFocusForPaste(clip, target));
        }
    }
}
