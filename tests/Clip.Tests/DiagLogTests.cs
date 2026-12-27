using System.IO;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class DiagLogTests
    {
        [Fact]
        public void Rotate_KeepsThreeFiles_DropsOldest_StartsFresh()
        {
            string dir = Path.Combine(Path.GetTempPath(), "clip-diag-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "diag.log"), "newest");
                File.WriteAllText(Path.Combine(dir, "diag.1.log"), "middle");
                File.WriteAllText(Path.Combine(dir, "diag.2.log"), "oldest");

                DiagLog.Rotate(dir);

                Assert.False(File.Exists(Path.Combine(dir, "diag.log")));
                Assert.Equal("newest", File.ReadAllText(Path.Combine(dir, "diag.1.log")));
                Assert.Equal("middle", File.ReadAllText(Path.Combine(dir, "diag.2.log")));
                Assert.Equal(2, Directory.GetFiles(dir).Length);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void BlockedMs_IsNeverNegativeAndMeasuresFromThePostedPing()
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            Assert.Equal(0, DiagLog.BlockedMs(t, t));
            Assert.Equal(0, DiagLog.BlockedMs(t, t - 1));
            long tenth = System.Diagnostics.Stopwatch.Frequency / 10;
            Assert.InRange(DiagLog.BlockedMs(t, t + tenth), 99L, 101L);
        }

        [Fact]
        public void DeleteOldDumps_RemovesOnlyDumpsOlderThanTwoDays()
        {
            string dir = Path.Combine(Path.GetTempPath(), "clip-diag-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                var now = System.DateTime.UtcNow;
                string old = Path.Combine(dir, "freeze.dmp"), fresh = Path.Combine(dir, "other.dmp"), log = Path.Combine(dir, "diag.log");
                foreach (var f in new[] { old, fresh, log }) File.WriteAllText(f, "x");
                File.SetLastWriteTimeUtc(old, now.AddDays(-3));
                File.SetLastWriteTimeUtc(log, now.AddDays(-30));

                DiagLog.DeleteOldDumps(dir, now);

                Assert.False(File.Exists(old));
                Assert.True(File.Exists(fresh));
                Assert.True(File.Exists(log)); // logs rotate on their own; only dumps age out here
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
