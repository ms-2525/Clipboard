using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Dedupe is an indexed hash lookup (never a body scan), and rows written before the hash columns existed
    /// are backfilled once at open.
    /// </summary>
    public sealed class ClipboardStoreHashDedupeTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
        ClipboardStore _store;

        public ClipboardStoreHashDedupeTests() => _store = new ClipboardStore(_dbPath);

        public void Dispose()
        {
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        static ClipboardItem Text(string text, string kind = "text") => new ClipboardItem
        {
            Kind = kind, Text = text, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = text.Length,
        };

        static ClipboardItem Image(int seed) => new ClipboardItem
        {
            Kind = "image", Image = Enumerable.Range(0, 64).Select(i => (byte)(i + seed)).ToArray(),
            Thumb = new byte[] { 1 }, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 64,
        };

        long Scalar(string sql)
        {
            using var c = new SqliteConnection($"Data Source={_dbPath}");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        [Fact]
        public void TextHit_MovesTheExistingRowToTheTop_AndMissInsertsNothing()
        {
            var first = Text("alpha");
            _store.InsertWithFormats(first);
            _store.InsertWithFormats(Text("beta"));

            var again = Text("alpha");
            Assert.True(_store.TryDedupeMoveToTop(again));
            Assert.Equal(first.Id, again.Id);
            Assert.Equal(first.Id, _store.GetRecent(5)[0].Id);

            Assert.False(_store.TryDedupeMoveToTop(Text("gamma")));
            Assert.Equal(2, _store.GetRecent(10).Count);
        }

        [Fact]
        public void ImageHit_AndMiss()
        {
            var img = Image(1);
            _store.InsertWithFormats(img);
            var hit = Image(1);
            Assert.True(_store.TryDedupeMoveToTop(hit));
            Assert.Equal(img.Id, hit.Id);
            Assert.False(_store.TryDedupeMoveToTop(Image(2)));
        }

        [Fact]
        public void SameTextDifferentKind_AndTabRows_AreNotMatched()
        {
            var files = Text("C:\\a.txt", "files");
            _store.InsertWithFormats(files);
            Assert.False(_store.TryDedupeMoveToTop(Text("C:\\a.txt", "text")));

            var pinned = Text("pinned words");
            _store.InsertWithFormats(pinned);
            _store.MoveItemToTab(pinned.Id, _store.PinnedTabId);
            Assert.False(_store.TryDedupeMoveToTop(Text("pinned words")));
        }

        [Fact]
        public void EditedBody_RefreshesTheHash_SoOldAndNewTextDedupeCorrectly()
        {
            var it = Text("before");
            _store.InsertWithFormats(it);
            var edit = new ClipboardItem { Id = it.Id, Kind = "text", Text = "after" };
            Assert.True(_store.Update(edit));

            Assert.False(_store.TryDedupeMoveToTop(Text("before")));
            Assert.True(_store.TryDedupeMoveToTop(Text("after")));
        }

        [Fact]
        public void EmptyText_IsNeverDeduped()
        {
            _store.InsertWithFormats(Text(""));
            Assert.False(_store.TryDedupeMoveToTop(Text("")));
        }

        [Fact]
        public void Open_BackfillsRowsWithMissingHashes_AndTheyDedupe()
        {
            var t = Text("legacy text"); _store.InsertWithFormats(t);
            var i = Image(7); _store.InsertWithFormats(i);
            var empty = Text(""); _store.InsertWithFormats(empty);
            _store.Dispose();
            SqliteConnection.ClearAllPools();

            // Simulate a database written by a build that had no hash columns filled.
            using (var c = new SqliteConnection($"Data Source={_dbPath}"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE items SET text_hash = NULL, image_hash = NULL; PRAGMA user_version = 0";
                cmd.ExecuteNonQuery();
            }

            _store = new ClipboardStore(_dbPath);

            Assert.Equal(1, Scalar("SELECT COUNT(*) FROM items WHERE kind = 'text' AND text_hash IS NOT NULL"));
            Assert.Equal(1, Scalar("SELECT COUNT(*) FROM items WHERE kind = 'image' AND image_hash IS NOT NULL"));
            Assert.Equal(1, Scalar("SELECT COUNT(*) FROM items WHERE text = '' AND text_hash IS NULL")); // empty stays NULL
            Assert.Equal(1, Scalar("PRAGMA user_version"));
            Assert.True(_store.TryDedupeMoveToTop(Text("legacy text")));
            Assert.True(_store.TryDedupeMoveToTop(Image(7)));
        }

        [Fact]
        public void Backfill_IsResumable_OnlyRowsStillNullAreTouched()
        {
            for (int n = 0; n < 40; n++) _store.InsertWithFormats(Text("row " + n)); // > 2 backfill batches
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            using (var c = new SqliteConnection($"Data Source={_dbPath}"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                // Half done: even ids still NULL, version not yet set (an interrupted first run).
                cmd.CommandText = "UPDATE items SET text_hash = NULL WHERE id % 2 = 0; PRAGMA user_version = 0";
                cmd.ExecuteNonQuery();
            }
            _store = new ClipboardStore(_dbPath);
            Assert.Equal(0, Scalar("SELECT COUNT(*) FROM items WHERE text_hash IS NULL"));
        }

        [Fact]
        public void DedupeLookup_UsesTheHashIndex_AndTheListQueriesNeverTouchTheTable()
        {
            _store.InsertWithFormats(Text("x"));
            Assert.Contains("ix_text_hash", Plan("SELECT id FROM items INDEXED BY ix_text_hash WHERE text_hash = 'h' AND tab_id IS NULL AND kind = 'text'"));
            Assert.Contains("COVERING INDEX ix_kind", Plan("SELECT kind, COUNT(*) FROM items WHERE tab_id IS NULL GROUP BY kind"));
            Assert.Contains("COVERING INDEX ix_items_tab", Plan("SELECT t.id, (SELECT COUNT(*) FROM items i WHERE i.tab_id = t.id) FROM tabs t"));
            Assert.Contains("COVERING INDEX ix_list", Plan("SELECT id, kind, substr(text,1,1200), length(text), uris, app_name, window_title, captured_at, tab_id, size_bytes FROM items WHERE tab_id IS NULL ORDER BY sort_seq DESC, id DESC LIMIT 10"));
            Assert.DoesNotContain("SCAN items", Plan("SELECT id FROM items INDEXED BY ix_image_hash WHERE image_hash = 'h' AND tab_id IS NULL AND kind = 'image'"));
        }

        string Plan(string sql)
        {
            using var c = new SqliteConnection($"Data Source={_dbPath}");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
            var rows = new List<string>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add(r.GetString(3));
            return string.Join(" | ", rows);
        }
    }
}
