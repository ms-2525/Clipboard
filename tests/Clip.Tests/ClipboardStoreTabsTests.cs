using System;
using System.IO;
using System.Linq;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>The pure store tab rules: create/rename/delete, ordering, moving items and restoring into a deleted tab.</summary>
    public sealed class ClipboardStoreTabsTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
        readonly ClipboardStore _store;

        public ClipboardStoreTabsTests() => _store = new ClipboardStore(_dbPath);

        public void Dispose()
        {
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        static ClipboardItem Text(string body = "clip") => new ClipboardItem
        {
            Kind = "text",
            Text = body,
            CapturedAt = "2026-12-28T10:00:00.000",
            SizeBytes = body.Length,
        };

        long CountRows(string table, string column, long id)
        {
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {column} = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        [Fact]
        public void CreateTab_TrimsAndRejectsInvalidNames()
        {
            long id = _store.CreateTab("  Work  ");
            var tab = _store.ListTabs().Single(t => t.id == id);
            Assert.Equal("Work", tab.name);
            Assert.Equal("custom", tab.kind);

            var blank = Assert.Throws<ArgumentException>(() => _store.CreateTab("   "));
            Assert.Equal("Enter a tab name.", blank.Message);
            var tooLong = Assert.Throws<ArgumentException>(() => _store.CreateTab(new string('a', 25)));
            Assert.Equal("Tab names are 24 characters at most.", tooLong.Message);
            var control = Assert.Throws<ArgumentException>(() => _store.CreateTab("Bad\tName"));
            Assert.Equal("Tab names cannot contain line breaks or other special characters.", control.Message);

            long max = _store.CreateTab(new string('b', 24));
            Assert.Contains(_store.ListTabs(), t => t.id == max && t.name == new string('b', 24));
        }

        [Fact]
        public void CreateTab_RejectsDuplicateNamesIncludingPinned()
        {
            _store.CreateTab("Work");
            var duplicate = Assert.Throws<ArgumentException>(() => _store.CreateTab("  work  "));
            Assert.Equal("A tab with that name already exists.", duplicate.Message);
            var pinnedDuplicate = Assert.Throws<ArgumentException>(() => _store.CreateTab("Pinned"));
            Assert.Equal("A tab with that name already exists.", pinnedDuplicate.Message);
        }

        [Fact]
        public void RenameTab_RejectsPinnedUnknownAndDuplicate_AcceptsCustom()
        {
            long work = _store.CreateTab("Work");
            long ideas = _store.CreateTab("Ideas");

            Assert.False(_store.RenameTab(_store.PinnedTabId, "Other"));
            Assert.False(_store.RenameTab(999999, "Ghost"));
            Assert.False(_store.RenameTab(ideas, "work"));
            Assert.False(_store.RenameTab(ideas, "Pinned"));
            Assert.Equal("Ideas", _store.ListTabs().Single(t => t.id == ideas).name);

            Assert.True(_store.RenameTab(work, "  Clients  "));
            Assert.Equal("Clients", _store.ListTabs().Single(t => t.id == work).name);

            var blank = Assert.Throws<ArgumentException>(() => _store.RenameTab(ideas, " "));
            Assert.Equal("Enter a tab name.", blank.Message);
        }

        [Fact]
        public void DeleteTab_UnknownOrPinnedReturnsMinusOneAndKeepsRows()
        {
            var pinnedItem = Text("pinned");
            _store.Insert(pinnedItem);
            _store.MoveItemToTab(pinnedItem.Id, _store.PinnedTabId);

            Assert.Equal(-1, _store.DeleteTab(_store.PinnedTabId));
            Assert.Equal(-1, _store.DeleteTab(999999));
            Assert.Equal(-1, _store.DeleteTab(-1));

            Assert.Contains(_store.ListTabs(), t => t.id == _store.PinnedTabId && t.name == "Pinned");
            Assert.Single(_store.GetTabItems(-1, _store.PinnedTabId));
            Assert.Equal("pinned", _store.GetText(pinnedItem.Id));
        }

        [Fact]
        public void DeleteTab_RemovesCustomTabItemsBodiesAndFormats()
        {
            var main = Text("keep main");
            _store.Insert(main);
            long tab = _store.CreateTab("Temp");
            var inTab = Text("tab body");
            inTab.Formats = new() { ("HTML Format", new byte[] { 1, 2, 3 }) };
            _store.InsertWithFormats(inTab);
            _store.MoveItemToTab(inTab.Id, tab);

            Assert.Equal(1, _store.DeleteTab(tab));

            Assert.DoesNotContain(_store.ListTabs(), t => t.id == tab);
            Assert.Empty(_store.GetTabItems(-1, tab));
            Assert.Null(_store.GetText(inTab.Id));
            Assert.Empty(_store.GetFormats(inTab.Id));
            Assert.Equal(0, CountRows("items", "id", inTab.Id));
            Assert.Equal(0, CountRows("item_bodies", "item_id", inTab.Id));
            Assert.Equal(0, CountRows("item_formats", "item_id", inTab.Id));
            Assert.Equal("keep main", _store.GetText(main.Id));
        }

        [Fact]
        public void SetTabOrder_KeepsPinnedFirst_DropsDuplicates_IgnoresUnknown_KeepsMissingAtEnd()
        {
            long a = _store.CreateTab("A");
            long b = _store.CreateTab("B");
            long c = _store.CreateTab("C");

            _store.SetTabOrder(new[] { b, 999999, b, c });
            Assert.Equal(new[] { _store.PinnedTabId, b, c, a }, _store.ListTabs().Select(t => t.id).ToArray());

            _store.SetTabOrder(new[] { _store.PinnedTabId, a });
            Assert.Equal(new[] { _store.PinnedTabId, a, b, c }, _store.ListTabs().Select(t => t.id).ToArray());
        }

        [Fact]
        public void MoveItemToTab_UnknownTabIsNoOp_AndNullReturnsToMainHistory()
        {
            var item = Text("move me");
            _store.Insert(item);

            _store.MoveItemToTab(item.Id, 999999);
            var row = _store.GetRecent(10).Single(c => c.Id == item.Id);
            Assert.Null(row.TabId);
            Assert.Single(_store.ListTabs());

            long tab = _store.CreateTab("Work");
            _store.MoveItemToTab(item.Id, tab);
            Assert.Single(_store.GetTabItems(-1, tab));
            Assert.DoesNotContain(_store.GetRecent(10), c => c.Id == item.Id);

            _store.MoveItemToTab(item.Id, null);
            var back = _store.GetRecent(10).Single(c => c.Id == item.Id);
            Assert.Null(back.TabId);
            Assert.Empty(_store.GetTabItems(-1, tab));
        }

        [Fact]
        public void Restore_IntoDeletedTab_LandsInMainHistory()
        {
            long tab = _store.CreateTab("Gone");
            var item = Text("bring me back");
            item.Formats = new() { ("Rich Text Format", new byte[] { 9, 8, 7 }) };
            _store.InsertWithFormats(item);
            _store.MoveItemToTab(item.Id, tab);
            Assert.Equal(1, _store.DeleteTab(tab));

            long restored = _store.Restore(item);

            Assert.Equal(item.Id, restored);
            var row = _store.GetRecent(10).Single(c => c.Id == item.Id);
            Assert.Null(row.TabId);
            Assert.Null(item.TabId);
            Assert.Equal("bring me back", _store.GetText(item.Id));
            Assert.Empty(_store.GetTabItems(-1, tab));
        }
    }
}
