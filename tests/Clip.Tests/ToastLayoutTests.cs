using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class ToastLayoutTests
    {
        [Fact]
        public void ImageBounds_DefaultCaps_FillsNearlyFullHeight()
        {
            // Default notification caps are 420x160 (Config.NotificationSettings).
            // The image must get everything except the ~42 DIP header chrome, not a 70px strip.
            var (w, h) = ToastLayout.ImageBounds(420, 160);
            Assert.Equal(420, w);
            Assert.True(h >= 100, $"Image toast regressed to {h}px tall at default caps.");
        }

        [Fact]
        public void ImageBounds_WidthIsNeverSqueezed()
        {
            var (w, _) = ToastLayout.ImageBounds(900, 700);
            Assert.Equal(900, w);
        }

        [Fact]
        public void ImageBounds_TinyCaps_KeepsRecognizableThumbnail()
        {
            var (_, h) = ToastLayout.ImageBounds(240, 60);
            Assert.Equal(60, h);
        }

        [Fact]
        public void ImageBounds_TallCaps_GrowsWithHeightSetting()
        {
            var (_, h) = ToastLayout.ImageBounds(900, 700);
            Assert.Equal(650, h);
        }
    }
}
