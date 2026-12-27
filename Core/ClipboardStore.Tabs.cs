using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    public sealed partial class ClipboardStore
    {
        /// <summary>All tabs in bar order (Pinned first), with the number of items currently in each.</summary>
        public List<(long id, string name, string kind, int count)> ListTabs()
        {
            lock (_gate) return ReadTabs(_conn);
        }

        /// <summary>Tabs on a caller-owned connection (the bridge reader), never waiting on the writer lock.</summary>
        internal static List<(long id, string name, string kind, int count)> ReadTabs(SqliteConnection conn)
        {
            var list = new List<(long id, string name, string kind, int count)>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
    SELECT t.id, t.name, t.kind, (SELECT COUNT(*) FROM items i WHERE i.tab_id = t.id)
    FROM tabs t ORDER BY t.sort_order, t.id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));
            return list;
        }

        /// <summary>Creates a custom tab. Throws ArgumentException with a UI-ready message on a blank or duplicate name.</summary>
        public long CreateTab(string name)
        {
            lock (_gate)
            {
                name = CleanTabName(name);
                if (TabNameTaken(name, 0)) throw new ArgumentException("A tab with that name already exists.");

                using var cmd = _conn.CreateCommand();
                cmd.CommandText = @"
    INSERT INTO tabs (name, kind, sort_order, created_at)
    VALUES ($name, 'custom', (SELECT COALESCE(MAX(sort_order), 0) + 1 FROM tabs), $at);
    SELECT last_insert_rowid()";
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
                return (long)cmd.ExecuteScalar();
            }
        }

        /// <summary>Renames a custom tab. false for the built-in Pinned tab, unknown ids and duplicate names.</summary>
        public bool RenameTab(long id, string name)
        {
            lock (_gate)
            {
                name = CleanTabName(name);
                if (id == PinnedTabId || TabNameTaken(name, id)) return false;

                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "UPDATE tabs SET name = $name WHERE id = $id AND kind = 'custom'";
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        /// <summary>
        /// Deletes a custom tab and purges its items and their formats, returning the purge count for the
        /// confirmation. -1 for the built-in Pinned tab (never deletable) or an unknown id.
        /// </summary>
        public int DeleteTab(long id)
        {
            lock (_gate)
            {
                if (id == PinnedTabId) return -1;
                using (var kind = _conn.CreateCommand())
                {
                    kind.CommandText = "SELECT kind FROM tabs WHERE id = $id";
                    kind.Parameters.AddWithValue("$id", id);
                    if (!(kind.ExecuteScalar() is string k) || k != "custom") return -1;
                }

                using var tx = _conn.BeginTransaction();
                int count;
                using (var countCmd = _conn.CreateCommand())
                {
                    countCmd.Transaction = tx;
                    countCmd.CommandText = "SELECT COUNT(*) FROM items WHERE tab_id = $id";
                    countCmd.Parameters.AddWithValue("$id", id);
                    count = Convert.ToInt32(countCmd.ExecuteScalar());
                }

                using (var cmd = _conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
DELETE FROM items WHERE tab_id = $id;
DELETE FROM tabs WHERE id = $id";
                    cmd.Parameters.AddWithValue("$id", id);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                return count;
            }
        }

        /// <summary>
        /// Moves an item into a tab, or back to main history when tabId is null. No dedupe and no timestamp
        /// rewrite (shortcut: pinning two identical clips keeps two rows; tabs are curated, add dedupe on move if
        /// users complain). A move to the tab it already sits in is a no-op.
        /// </summary>
        public void MoveItemToTab(long itemId, long? tabId)
        {
            lock (_gate)
            {
                if (tabId.HasValue && !TabExists(tabId.Value)) return;

                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "UPDATE items SET tab_id = $tab WHERE id = $id AND tab_id IS NOT $tab";
                cmd.Parameters.AddWithValue("$tab", (object)tabId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$id", itemId);
                cmd.ExecuteNonQuery();
                AfterWrite();
            }
        }

        /// <summary>Ctrl+P: an item in Pinned goes back to main history; anything else goes into Pinned.</summary>
        public void TogglePin(long itemId)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "UPDATE items SET tab_id = CASE WHEN tab_id = $pinned THEN NULL ELSE $pinned END WHERE id = $id";
                cmd.Parameters.AddWithValue("$pinned", PinnedTabId);
                cmd.Parameters.AddWithValue("$id", itemId);
                cmd.ExecuteNonQuery();
                AfterWrite();
            }
        }

        /// <summary>
        /// Persists the strip order for custom tabs; Pinned always stays first. Unknown ids are ignored and
        /// tabs missing from the list keep their relative order at the end, so a stale page cannot lose a tab.
        /// </summary>
        public void SetTabOrder(long[] orderedIds)
        {
            lock (_gate)
            {
                var wanted = new List<long>();
                if (orderedIds != null)
                    foreach (var id in orderedIds)
                        if (id != PinnedTabId && !wanted.Contains(id)) wanted.Add(id);

                var existing = new List<long>();
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id FROM tabs WHERE kind = 'custom' ORDER BY sort_order, id";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) existing.Add(r.GetInt64(0));
                }

                var final = wanted.Where(existing.Contains).Concat(existing.Where(id => !wanted.Contains(id))).ToList();
                using var tx = _conn.BeginTransaction();
                using (var pin = _conn.CreateCommand())
                {
                    pin.Transaction = tx;
                    pin.CommandText = "UPDATE tabs SET sort_order = 0 WHERE id = $id";
                    pin.Parameters.AddWithValue("$id", PinnedTabId);
                    pin.ExecuteNonQuery();
                }
                int order = 1;
                foreach (var id in final)
                {
                    using var cmd = _conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE tabs SET sort_order = $o WHERE id = $id";
                    cmd.Parameters.AddWithValue("$o", order++);
                    cmd.Parameters.AddWithValue("$id", id);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        static string CleanTabName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("Enter a tab name.");
            if (name.Length > 24) throw new ArgumentException("Tab names are 24 characters at most.");
            foreach (var c in name)
                if (char.IsControl(c)) throw new ArgumentException("Tab names cannot contain line breaks or other special characters.");
            return name;
        }

        bool TabNameTaken(string name, long exceptId)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM tabs WHERE name = $name AND id <> $id LIMIT 1";
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$id", exceptId);
            return cmd.ExecuteScalar() != null;
        }

        bool TabExists(long id)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM tabs WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() != null;
        }
    }
}
