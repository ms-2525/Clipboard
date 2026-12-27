using System;
using System.IO;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>The bridge reader uses these on its own read-only connection instead of the writer's lock.</summary>
    public sealed class ReadOnlyQueriesTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        static ClipboardItem Text(int n) => new ClipboardItem
        {
            Kind = "text", Text = "clip " + n, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 8,
        };

        static ClipboardItem Image(int n) => new ClipboardItem
        {
            Kind = "image", Image = BitConverter.GetBytes(n), Thumb = new byte[] { 1 },
            CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 36,
            Formats = new() { ("PNG", new byte[] { 9 }) },
        };

        [Fact]
        public void ReadListItem_MapsOneProjectionWithNullsAndTabId()
        {
            using var store = new ClipboardStore(_dbPath);
            var row = Text(1);
            row.Uris = null;
            store.Insert(row);
            long tab = store.CreateTab("Work");
            store.MoveItemToTab(row.Id, tab);

            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT " + ClipboardStore.ItemListColumns + " FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", row.Id);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read());
            var mapped = ClipboardStore.ReadListItem(r);
            Assert.Equal(row.Id, mapped.Id);
            Assert.Equal("text", mapped.Kind);
            Assert.Equal("clip 1", mapped.Text);
            Assert.Equal(6, mapped.TextLength);
            Assert.Null(mapped.Uris);
            Assert.Null(mapped.AppName);
            Assert.Equal(row.CapturedAt, mapped.CapturedAt);
            Assert.Equal(tab, mapped.TabId);
            Assert.Equal(8, mapped.SizeBytes);
        }

        [Fact]
        public void ReadOnly_conn_counts_and_tabs_match_the_writer_store()
        {
            using var store = new ClipboardStore(_dbPath);
            var first = Text(1);
            store.Insert(first);
            store.Insert(Text(2));
            store.Insert(Image(1));
            store.Insert(Image(2));
            store.MoveItemToTab(first.Id, store.PinnedTabId);
            long custom = store.CreateTab("Work");
            store.MoveItemToTab(first.Id, custom);

            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            conn.Open();

            Assert.Equal(store.Counts(), ClipboardStore.ReadCounts(conn));
            Assert.Equal(store.ListTabs(), ClipboardStore.ReadTabs(conn));
        }

        [Fact]
        public void ReadOnly_counts_do_not_wait_on_an_open_writer_transaction()
        {
            using var store = new ClipboardStore(_dbPath);
            store.Insert(Text(1));

            using var writer = new SqliteConnection($"Data Source={_dbPath}");
            writer.Open();
            using (var begin = writer.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE";
                begin.ExecuteNonQuery();
            }
            using (var insert = writer.CreateCommand())
            {
                insert.CommandText = "INSERT INTO items (kind, preview, captured_at, size_bytes) VALUES ('text', 'uncommitted', '2026-11-30T10:00:00.000', 1)";
                insert.ExecuteNonQuery();
            }

            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            conn.Open();
            // A reader on the writer's lock would hang here until the transaction ended.
            Assert.Equal(1, ClipboardStore.ReadCounts(conn).clips);

            using var rollback = writer.CreateCommand();
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
        }
    }
}
