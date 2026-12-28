using System;
using System.Collections.Generic;
using System.Linq;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>Dedupe is an indexed hash lookup, never a body scan.</summary>
    public sealed class ClipboardStoreHashDedupeTests : IDisposable
    {
        readonly TempStore _temp = new();
        string _dbPath => _temp.Path;
        ClipboardStore _store => _temp.Store;

        public void Dispose() => _temp.Dispose();

        static ClipboardItem Text(string text, string kind = "text") => new ClipboardItem
        {
            Kind = kind, Text = text, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = text.Length,
        };

        static ClipboardItem Image(int seed) => new ClipboardItem
        {
            Kind = "image", Image = Enumerable.Range(0, 64).Select(i => (byte)(i + seed)).ToArray(),
            Thumb = new byte[] { 1 }, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 64,
        };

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
        public void PrecomputedHashes_MatchNormalInsertAndDedupe()
        {
            var first = Text("alpha");
            _store.InsertWithFormats(first, _store.HashesOf(first));
            _store.InsertWithFormats(Text("beta"));

            var again = Text("alpha");
            Assert.True(_store.TryDedupeMoveToTop(again, hashes: _store.HashesOf(again)));
            Assert.Equal(first.Id, again.Id);
            Assert.Equal(first.Id, _store.GetRecent(5)[0].Id);

            var miss = Text("gamma");
            var missHashes = _store.HashesOf(miss);
            Assert.False(_store.TryDedupeMoveToTop(miss, hashes: missHashes));
            _store.InsertWithFormats(miss, missHashes);
            Assert.Equal(3, _store.GetRecent(10).Count);
        }

        [Fact]
        public void PrecomputedHashes_PartialRecopyKeepsStoredBodyAndFormats()
        {
            var stored = Text("hello");
            stored.Html = "<p>hello</p>";
            stored.Rtf = "{\\rtf1 hello}";
            stored.Formats = new List<(string fmt, byte[] bytes)> { ("HTML Format", new byte[] { 1, 2, 3 }) };
            _store.InsertWithFormats(stored, _store.HashesOf(stored));

            var again = Text("hello");
            again.Formats = new List<(string fmt, byte[] bytes)>();
            Assert.True(_store.TryDedupeMoveToTop(again, keepStoredBody: true, hashes: _store.HashesOf(again)));
            Assert.Equal(stored.Id, again.Id);
            Assert.Equal("<p>hello</p>", _store.GetRich(stored.Id).Html);
            Assert.Equal("{\\rtf1 hello}", _store.GetRich(stored.Id).Rtf);
            Assert.Contains(_store.GetFormats(stored.Id), f => f.fmt == "HTML Format");
        }

        [Fact]
        public void EmptyText_IsNeverDeduped()
        {
            _store.InsertWithFormats(Text(""));
            Assert.False(_store.TryDedupeMoveToTop(Text("")));
        }

        [Fact]
        public void DedupeLookup_UsesTheHashIndex_AndTheListQueriesNeverTouchTheTable()
        {
            _store.InsertWithFormats(Text("x"));
            Assert.Contains("ix_text_hash", Plan("SELECT id FROM items INDEXED BY ix_text_hash WHERE text_hash = 'h' AND tab_id IS NULL AND kind = 'text'"));
            Assert.Contains("COVERING INDEX ix_kind", Plan("SELECT kind, COUNT(*) FROM items WHERE tab_id IS NULL GROUP BY kind"));
            Assert.Contains("COVERING INDEX ix_items_tab", Plan("SELECT t.id, (SELECT COUNT(*) FROM items i WHERE i.tab_id = t.id) FROM tabs t"));
            Assert.Contains("COVERING INDEX ix_list", Plan("SELECT id, kind, preview, text_len, uris, app_name, window_title, captured_at, tab_id, size_bytes FROM items WHERE tab_id IS NULL ORDER BY sort_seq DESC, id DESC LIMIT 10"));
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
