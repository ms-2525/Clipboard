using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>Startup recovery: an unreadable clip.db is moved aside and a fresh store opens instead of a dead start.</summary>
    public sealed class CorruptRecoveryTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            var dir = Path.GetDirectoryName(_dbPath);
            var stem = Path.GetFileName(_dbPath);
            foreach (var f in Directory.GetFiles(dir, stem + "*"))
            {
                try { File.Delete(f); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        [Fact]
        public void GarbageFile_is_moved_aside_and_a_fresh_store_opens()
        {
            File.WriteAllBytes(_dbPath, Enumerable.Repeat((byte)0xAB, 4096).ToArray());

            using var store = new ClipboardStore(_dbPath);

            Assert.True(store.RecoveredFromCorruption);
            Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(_dbPath), Path.GetFileName(_dbPath) + ".corrupt-*"));
            // The fresh store is usable, not just constructible.
            store.Insert(new ClipboardItem { Kind = "text", Text = "after recovery", CapturedAt = "2026-12-27T10:00:00.000", SizeBytes = 14 });
            Assert.Equal(1, store.Counts().clips);
        }

        [Fact]
        public void FailedWalMove_DoesNotLeaveMainDbRenamedAside()
        {
            File.WriteAllBytes(_dbPath, Enumerable.Repeat((byte)0xAB, 4096).ToArray());
            File.WriteAllBytes(_dbPath + "-wal", Enumerable.Repeat((byte)0xCD, 4096).ToArray());
            using var blocker = new FileStream(_dbPath + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            Assert.Throws<IOException>(() => new ClipboardStore(_dbPath));
            Assert.True(File.Exists(_dbPath)); // a locked WAL must never strand a fresh db beside the old WAL
        }

        [Fact]
        public async Task Recovery_waits_out_an_inflight_reader_before_moving_aside()
        {
            // Windows blocks File.Move while a read-only bridge connection holds the file, even when the
            // data is unreadable. A 400 ms reader used to defeat recovery's 300 ms retry window.
            File.WriteAllBytes(_dbPath, Enumerable.Repeat((byte)0xAB, 4096).ToArray());
            var blocker = new FileStream(_dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var release = Task.Run(() =>
            {
                Thread.Sleep(400);
                blocker.Dispose();
            });

            using var store = new ClipboardStore(_dbPath);
            await release;
            Assert.True(store.RecoveredFromCorruption);
            Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(_dbPath), Path.GetFileName(_dbPath) + ".corrupt-*"));
        }

        [Fact]
        public void HealthyFile_does_not_report_recovery()
        {
            using (var store = new ClipboardStore(_dbPath))
            {
                Assert.False(store.RecoveredFromCorruption);
            }
            using var reopened = new ClipboardStore(_dbPath);
            Assert.False(reopened.RecoveredFromCorruption);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_dbPath), Path.GetFileName(_dbPath) + ".corrupt-*"));
        }
    }
}
