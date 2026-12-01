using System;
using System.IO;
using System.Linq;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Clear must shrink what the Settings storage meter measures (clip.db plus its WAL), not just free
    /// pages: the journal is WAL mode, so the compaction only reaches the files at a truncating checkpoint.
    /// Pinned and tab rows survive a clear and still count towards the size.
    /// </summary>
    public sealed class ClipboardStoreClearTests : IDisposable
    {
        const int RowBytes = 1024 * 1024;

        readonly string _dbPath;
        readonly ClipboardStore _store;

        public ClipboardStoreClearTests()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
            _store = new ClipboardStore(_dbPath);
        }

        public void Dispose()
        {
            _store.Dispose();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { }
            }
        }

        /// <summary>Whole megabytes of distinct image bytes: no dedupe, and the file has to grow to hold them.</summary>
        ClipboardItem Image(int seed) => new ClipboardItem
        {
            Kind = "image",
            Text = "image " + seed,
            Image = Enumerable.Repeat((byte)seed, RowBytes).ToArray(),
            CapturedAt = "2026-11-28T10:00:00.000",
        };

        long MeasuredBytes()
        {
            long total = 0;
            foreach (var path in new[] { _dbPath, _dbPath + "-wal" })
                if (File.Exists(path)) total += new FileInfo(path).Length;
            return total;
        }

        /// <summary>
        /// Compaction runs on a worker (never the UI thread), so poll until it lands instead of asserting inline.
        /// </summary>
        void WaitForShrink(long smallerThan, string what)
        {
            for (int i = 0; i < 100 && MeasuredBytes() >= smallerThan; i++)
                System.Threading.Thread.Sleep(150);
            Assert.True(MeasuredBytes() < smallerThan,
                $"{what} left {MeasuredBytes()} bytes: the compaction never reached the file");
        }

        [Fact]
        public void Clear_ShrinksDatabaseAndJournalToTheSurvivors()
        {
            for (int i = 1; i <= 8; i++) _store.Insert(Image(i));
            Assert.True(MeasuredBytes() > 6L * RowBytes, "seeding did not grow the database");

            _store.Clear();

            Assert.Empty(_store.GetRecent(10));
            WaitForShrink(2L * RowBytes, "clear");
        }

        [Fact]
        public void Clear_KeepsPinnedRows_AndTheirSize()
        {
            for (int i = 1; i <= 6; i++) _store.Insert(Image(i));
            var pinned = _store.GetRecent(10).Single(c => c.Id == 1);
            _store.MoveItemToTab(pinned.Id, _store.PinnedTabId);
            long before = MeasuredBytes();

            _store.Clear();

            Assert.Single(_store.GetTabItems(-1, _store.PinnedTabId));
            Assert.Empty(_store.GetRecent(10));
            for (int i = 0; i < 100 && MeasuredBytes() >= before / 2; i++)
                System.Threading.Thread.Sleep(150);
            Assert.True(MeasuredBytes() < before / 2,
                $"clear left {MeasuredBytes()} of {before} bytes with one pinned row surviving");
        }

        [Fact]
        public void DeleteMany_ShrinksDatabaseFile()
        {
            for (int i = 1; i <= 8; i++) _store.Insert(Image(i));
            long before = MeasuredBytes();
            Assert.True(before > 6L * RowBytes, "seeding did not grow the database");

            var ids = _store.GetRecent(10).Take(6).Select(c => c.Id).ToList();
            _store.DeleteMany(ids);

            Assert.Equal(2, _store.GetRecent(10).Count);
            WaitForShrink(before / 2, "delete");
        }
    }
}
