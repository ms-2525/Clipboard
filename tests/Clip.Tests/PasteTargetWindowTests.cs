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
    }
}
