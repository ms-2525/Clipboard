using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class FreezeSnapshotTests
    {
        [Theory]
        [InlineData(true, 0L, true)]
        [InlineData(true, 59999L, true)]
        [InlineData(true, 60000L, false)]
        [InlineData(false, 0L, false)]
        [InlineData(false, 59999L, false)]
        [InlineData(false, 60000L, false)]
        public void KeepSnapshot_OnlyAFastSuccessfulDumpConsumesTheOneShot(bool ok, long dumpMs, bool keep)
        {
            Assert.Equal(keep, DiagLog.KeepSnapshot(ok, dumpMs));
        }

        [Fact]
        public void SnapshotTooSlow_StartsAtOneMinute()
        {
            Assert.False(DiagLog.SnapshotTooSlow(59999));
            Assert.True(DiagLog.SnapshotTooSlow(DiagLog.SnapshotTooLongMs));
        }

        [Theory]
        [InlineData(false, true, 5000, true)]
        [InlineData(false, true, 4999, false)]
        [InlineData(true, true, 5000, false)]   // a failed or slow attempt must not retry on the next freeze
        [InlineData(false, false, 5000, false)] // no probe, no dump
        public void ShouldSnapshot_OneAttemptPerRun(bool attempted, bool hasProbe, long blockedMs, bool snapshot)
        {
            Assert.Equal(snapshot, DiagLog.ShouldSnapshot(attempted, hasProbe, blockedMs));
        }
    }
}
