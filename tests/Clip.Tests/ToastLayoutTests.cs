using System;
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
            // The image must get everything except the chrome reserve (40 measured + 2 slack), not a 70px strip.
            var (w, h) = ToastLayout.ImageBounds(420, 160);
            Assert.Equal(420, w);
            Assert.Equal(118, h);
            Assert.True(h <= 160);
        }

        [Fact]
        public void ImageBounds_TallCaps_GrowsWithHeightSetting()
        {
            var (w, h) = ToastLayout.ImageBounds(900, 700);
            Assert.Equal(900, w);
            Assert.Equal(658, h);
        }

        [Fact]
        public void ImageBounds_TinyCaps_ShrinkInsideTheCap_NotAboveIt()
        {
            var (w, h) = ToastLayout.ImageBounds(240, 60);
            Assert.Equal(240, w);
            Assert.Equal(Math.Max(0, 60 - ToastLayout.ImageChromeReserve), h);
            Assert.True(h <= 60);
        }

        [Theory]
        [InlineData(240, 60)]
        [InlineData(420, 160)]
        [InlineData(900, 700)]
        public void ImageBounds_NeverExceedEitherConfiguredCap(double capW, double capH)
        {
            var (w, h) = ToastLayout.ImageBounds(capW, capH);
            Assert.InRange(w, 0, capW);
            Assert.InRange(h, 0, capH);
        }

        [Fact]
        public void Caps_ClampToMonitor()
        {
            var (w, h) = ToastLayout.Caps(900, 700, 1920, 1040, 1.0);
            Assert.Equal(900, w);
            Assert.Equal(700, h);
            var (cw, ch) = ToastLayout.Caps(900, 700, 500, 300, 1.0);
            Assert.Equal(500, cw);
            Assert.Equal(300, ch);
        }

        [Fact]
        public void Caps_DefaultCaps_AreNotScaledUp()
        {
            // 420x160 settings at 150 % DPI give exactly those DIPs — image toasts share the cap.
            var (w, h) = ToastLayout.Caps(420, 160, 1256, 728, 1.5);
            Assert.Equal(420, w);
            Assert.Equal(160, h);
        }

        [Theory]
        [InlineData(1.25, 250, 249.6)]
        [InlineData(1.5, 251, 250.6666666667)]
        [InlineData(1.75, 250, 249.7142857143)]
        [InlineData(1.5, 160, 160)]
        [InlineData(1.25, 420, 420)]
        public void Caps_NeverRoundAboveTheConfiguredMaximum(double scale, double setting, double expected)
        {
            var (w, h) = ToastLayout.Caps(setting, setting, 5000, 5000, scale);
            Assert.True(w <= setting, $"width {w} exceeded {setting} at {scale:0.##}x");
            Assert.True(h <= setting, $"height {h} exceeded {setting} at {scale:0.##}x");
            Assert.Equal(expected, w, 6);
            Assert.Equal(expected, h, 6);
        }

        [Fact]
        public void SnapWithinCap_RoundsUpToWholePhysicalPixels_WithoutCrossingCap()
        {
            Assert.Equal(160, ToastLayout.SnapWithinCap(160, 160, 1.5));
            Assert.Equal(100.6666666667, ToastLayout.SnapWithinCap(100.1, 420, 1.5), 6);
            Assert.Equal(420, ToastLayout.SnapWithinCap(420, 420, 1.25));
            Assert.Equal(249.6, ToastLayout.SnapWithinCap(250, 249.6, 1.25), 6);
        }
    }
}
