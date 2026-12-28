using System.Diagnostics;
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
        [InlineData(true, "a", "a", -0.5, false)]
        public void Swallow_HiddenCardShowsAgain_AndTheDefaultWindowIsThreeSeconds(
            bool onScreen, string signature, string last, double elapsed, bool swallow)
        {
            Assert.Equal(swallow, ToastEcho.Swallow(onScreen, signature, last, elapsed));
        }

        [Theory]
        [InlineData(1000, 1.0)]
        [InlineData(3000, 3.0)]
        [InlineData(10_000, 10.0)]
        [InlineData(0, 0.0)]
        [InlineData(-500, 0.0)]
        public void WindowSeconds_FollowsTheConfiguredToastDuration(int durationMs, double seconds)
        {
            Assert.Equal(seconds, ToastEcho.WindowSeconds(durationMs));
        }

        [Theory]
        [InlineData(true, "a", "a", 0.9, 1, true)]
        [InlineData(true, "a", "a", 1.0, 1, false)]
        [InlineData(true, "a", "a", 9.9, 10, true)]
        [InlineData(true, "a", "a", 10.0, 10, false)]
        [InlineData(true, "a", "a", 2.9, 3, true)]
        [InlineData(false, "a", "a", 0.5, 10, false)]
        [InlineData(true, "a", "a", -0.1, 10, false)]
        [InlineData(true, "a", "a", 0, 0, false)]
        public void Swallow_DurationAwareWindowMatchesHowLongTheCardIsUp(
            bool onScreen, string signature, string last, double elapsed, double windowSeconds, bool swallow)
        {
            Assert.Equal(swallow, ToastEcho.Swallow(onScreen, signature, last, elapsed, windowSeconds));
        }

        [Fact]
        public void SwallowSince_UsesAMonotonicTimestampAndTheConfiguredDuration()
        {
            long now = Stopwatch.GetTimestamp();
            Assert.True(ToastEcho.SwallowSince(true, "a", "a", now, 1000));
            long sixSecondsAgo = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 6;
            Assert.False(ToastEcho.SwallowSince(true, "a", "a", sixSecondsAgo, 3000));
            Assert.True(ToastEcho.SwallowSince(true, "a", "a", sixSecondsAgo, 10_000));
            Assert.False(ToastEcho.SwallowSince(false, "a", "a", now, 10_000));
            Assert.False(ToastEcho.SwallowSince(true, "a", "a", now, 0));
            Assert.True(ToastEcho.SecondsSince(sixSecondsAgo) >= 6);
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
        public void Signature_ImageWithoutHashNeverMatches_SoDistinctSameLengthPicturesAreNeverSwallowed()
        {
            var a = new ClipboardItem { Kind = "image", Image = new byte[10] };
            var b = new ClipboardItem { Kind = "image", Image = new byte[10] };
            string first = ToastEcho.Signature(a);
            string second = ToastEcho.Signature(a);
            Assert.NotEqual(first, second);
            Assert.NotEqual(ToastEcho.Signature(a), ToastEcho.Signature(b));
            Assert.False(ToastEcho.Swallow(true, second, first, 0));
            var thumbOnly = new ClipboardItem { Kind = "image", Thumb = new byte[10] };
            Assert.NotEqual(ToastEcho.Signature(thumbOnly), ToastEcho.Signature(thumbOnly));
        }

        [Fact]
        public void Signature_TextIsLengthAndStableSha256_SoDifferentTextNeverMatches()
        {
            Assert.NotEqual(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alpha" }),
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alphb" }));
            Assert.Equal(
                "t:5:8ED3F6AD685B959EAD7022518E1AF76CD816F8E8EC7CCDDA1ED4018E8F2223F8",
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alpha" }));
            Assert.Equal(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "same" }),
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "same" }));
            Assert.NotEqual(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "café" }),
                ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "cafe" }));
        }

        [Fact]
        public void Signature_TextCacheFollowsEdits_AndReadsPrecomputedHashWithoutRehashing()
        {
            var item = new ClipboardItem { Kind = "text", Text = "alpha" };
            string before = ToastEcho.Signature(item);
            item.Text = "alphb";
            Assert.NotEqual(before, ToastEcho.Signature(item));

            var edited = new ClipboardItem { Kind = "text", Text = "alpha", TextHash = ClipboardItem.HashUtf8("alpha") };
            string first = ToastEcho.Signature(edited);
            edited.Text = "alphb";
            Assert.NotEqual(first, ToastEcho.Signature(edited));
            Assert.Equal(ToastEcho.Signature(new ClipboardItem { Kind = "text", Text = "alphb" }), ToastEcho.Signature(edited));

            string huge = new string('x', 1_000_000);
            string unrelatedHash = ClipboardItem.HashUtf8("x");
            var withHash = new ClipboardItem { Kind = "text", Text = huge, TextHash = unrelatedHash };
            long beforeAlloc = System.GC.GetAllocatedBytesForCurrentThread();
            string signature = ToastEcho.Signature(withHash);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
            Assert.Equal("t:1000000:" + unrelatedHash, signature);
            Assert.True(allocated < 4096, $"signature allocated {allocated} bytes");

            var lazy = new ClipboardItem { Kind = "text", Text = huge };
            ToastEcho.Signature(lazy); // first read computes and caches the hash (capture should precompute it)
            long warmBefore = System.GC.GetAllocatedBytesForCurrentThread();
            string warm = ToastEcho.Signature(lazy);
            long warmAllocated = System.GC.GetAllocatedBytesForCurrentThread() - warmBefore;
            Assert.StartsWith("t:1000000:", warm);
            Assert.True(warmAllocated < 4096, $"cached signature allocated {warmAllocated} bytes");
        }

        [Fact]
        public void MessageSignature_IsLengthAndStableSha256()
        {
            Assert.Equal(ToastEcho.MessageSignature("hello"), ToastEcho.MessageSignature("hello"));
            Assert.NotEqual(ToastEcho.MessageSignature("hello"), ToastEcho.MessageSignature("hellp"));
            Assert.Equal("m:5:" + ClipboardItem.HashUtf8("hello"), ToastEcho.MessageSignature("hello"));
        }
    }
}
