using System;
using System.Collections.Generic;
using System.IO;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Bodies (full text, HTML, RTF, full image) live in item_bodies; items carries only the small
    /// metadata a list/count/reorder needs. Metadata ops must never rewrite or alter the bodies.
    /// </summary>
    public sealed class BodySplitTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
        readonly ClipboardStore _store;

        public BodySplitTests() => _store = new ClipboardStore(_dbPath);

        public void Dispose()
        {
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { }
            }
        }

        static ClipboardItem Text(string body) => new ClipboardItem
        {
            Kind = "text", Text = body, Html = "<p>" + body + "</p>",
            CapturedAt = "2026-12-03T10:00:00.000", SizeBytes = body.Length,
        };

        string BodyOf(long id, string col)
        {
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {col} FROM item_bodies WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read() || r.IsDBNull(0)) return null;
            return col == "image" ? Convert.ToBase64String((byte[])r.GetValue(0)) : r.GetString(0);
        }

        (string preview, long len) MetaOf(long id)
        {
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT preview, text_len FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            r.Read();
            return (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? 0 : r.GetInt64(1));
        }

        [Fact]
        public void Touch_TogglePin_MoveToTab_LeaveBodiesByteIdentical()
        {
            var body = new string('x', 50_000) + " tail";
            var it = Text(body);
            _store.InsertWithFormats(it);

            string beforeText = BodyOf(it.Id, "text");
            string beforeHtml = BodyOf(it.Id, "html");

            Assert.NotNull(_store.Touch(it.Id));
            _store.TogglePin(it.Id);
            _store.TogglePin(it.Id);
            _store.MoveItemToTab(it.Id, _store.PinnedTabId);
            _store.MoveItemToTab(it.Id, null);

            Assert.Equal(beforeText, BodyOf(it.Id, "text"));
            Assert.Equal(beforeHtml, BodyOf(it.Id, "html"));
            Assert.Equal(body, _store.GetText(it.Id));
            Assert.Equal(50_005, _store.GetTextLength(it.Id));
            var (preview, len) = MetaOf(it.Id);
            Assert.Equal(50_005, len);
            Assert.Equal(body.Substring(0, 1200), preview);
        }

        [Fact]
        public void DedupeHit_RefreshesMetadata_NotBodies()
        {
            var body = new string('y', 20_000);
            var first = Text(body);
            _store.InsertWithFormats(first);

            var copy = Text(body);
            copy.Html = "<p>fresh plane</p>";
            Assert.True(_store.TryDedupeMoveToTop(copy));
            Assert.Equal(first.Id, copy.Id);
            Assert.Equal(body, BodyOf(first.Id, "text"));
            Assert.Equal(body, _store.GetText(first.Id));
            Assert.Equal("<p>fresh plane</p>", BodyOf(first.Id, "html")); // the fresh copy's plane wins
        }

        [Fact]
        public void Preview_MatchesOldSubstrSemantics_ShortAndLong()
        {
            var shortIt = Text("short");
            _store.InsertWithFormats(shortIt);
            Assert.Equal(("short", 5), MetaOf(shortIt.Id));

            var longBody = new string('z', 5000);
            var longIt = Text(longBody);
            _store.InsertWithFormats(longIt);
            var (preview, len) = MetaOf(longIt.Id);
            Assert.Equal(5000, len);
            Assert.Equal(longBody.Substring(0, 1200), preview);
            Assert.True(_store.GetRecent(10)[0].IsTruncated || _store.GetRecent(10).Exists(r => r.Id == longIt.Id && r.IsTruncated));
        }

        [Fact]
        public void Delete_RemovesBodies_AndSearchIndex()
        {
            var it = Text(new string('w', 2000) + " splitword");
            _store.InsertWithFormats(it);
            _store.Delete(it.Id);

            Assert.Null(BodyOf(it.Id, "text"));
            Assert.Null(_store.GetText(it.Id));
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            var ids = ClipboardStore.ReadFtsMatches(conn, new List<string> { "splitword" }, -1, null);
            Assert.Empty(ids[0]);
        }

        [Fact]
        public void Restore_RecreatesBodies_AndSearchFindsThem()
        {
            var it = Text(new string('v', 2000) + " restoreword");
            _store.InsertWithFormats(it);
            _store.Delete(it.Id);
            _store.Restore(it);

            Assert.Equal(it.Text, _store.GetText(it.Id));
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            var ids = ClipboardStore.ReadFtsMatches(conn, new List<string> { "restoreword" }, -1, null);
            Assert.Equal(new HashSet<long> { it.Id }, ids[0]);
        }

        [Fact]
        public void OcrText_UpdatesPreview_AndIsIndexed()
        {
            var image = new ClipboardItem
            {
                Kind = "image", Image = new byte[] { 1, 2, 3 }, Thumb = new byte[] { 4 },
                CapturedAt = "2026-12-03T10:00:00.000", SizeBytes = 4,
            };
            _store.Insert(image);
            Assert.True(_store.SetOcrText(image.Id, "scanned split words"));
            Assert.Equal("scanned split words", _store.GetText(image.Id));
            Assert.Equal(("scanned split words", 19), MetaOf(image.Id));
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            var ids = ClipboardStore.ReadFtsMatches(conn, new List<string> { "scanned" }, -1, null);
            Assert.Equal(new HashSet<long> { image.Id }, ids[0]);
        }
    }
}
