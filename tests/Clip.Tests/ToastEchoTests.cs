using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class ToastEchoTests
    {
        [Theory]
        [InlineData(false, "a", "a", 0, false)]
        [InlineData(true, "a", "a", 0, true)]
        [InlineData(true, "a", "a", 2.9, true)]
        [InlineData(true, "a", "a", 3, false)]
        [InlineData(true, "a", "b", 1, false)]
        [InlineData(true, null, null, 0, true)]
        public void Swallow_HiddenCardShowsAgain_AndTheWindowIsThreeSeconds(
            bool onScreen, string signature, string last, double elapsed, bool swallow)
        {
            Assert.Equal(swallow, ToastEcho.Swallow(onScreen, signature, last, elapsed));
        }

        [Theory]
        [InlineData(1, 1, false)]
        [InlineData(1, 2, true)]
        [InlineData(0, 0, false)]
        public void StaleDismiss_OnlyTheTickForTheToastNowShowingHidesIt(int armed, int generation, bool stale)
        {
            Assert.Equal(stale, ToastEcho.StaleDismiss(armed, generation));
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(2999, false)]
        [InlineData(3000, true)]
        [InlineData(51374, true)]
        public void IsStale_DropsAToastThatWaitedBehindAFrozenUiThread(double waitedMs, bool stale)
        {
            Assert.Equal(stale, ToastEcho.IsStale(waitedMs));
        }

        [Fact]
        public void Signature_ImagesUseTheHash_SoEqualLengthPicturesDoNotSwallowEachOther()
        {
            var a = new ClipboardItem { Kind = "image", Image = new byte[10], ImageHash = "AA" };
            var b = new ClipboardItem { Kind = "image", Image = new byte[10], ImageHash = "BB" };
            Assert.NotEqual(ToastEcho.Signature(a), ToastEcho.Signature(b));
            Assert.Equal(ToastEcho.Signature(a), ToastEcho.Signature(new ClipboardItem { Kind = "image", Image = new byte[99], ImageHash = "AA" }));
        }

        [Fact]
        public void Signature_TextIsLengthAndHash_SoDifferentTextNeverMatchesAndHugeBodiesAllocateLittle()
        {
            string huge = new string('x', 1_000_000);
            Assert.NotEqual(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alpha" }),
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alphb" }));
            Assert.Equal(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = huge }),
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = huge }));
            ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = huge });
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            string signature = ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = huge });
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.StartsWith("t:1000000:", signature);
            Assert.True(allocated < 4096, $"signature allocated {allocated} bytes");
        }
    }
}
