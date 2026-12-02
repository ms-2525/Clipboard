using System;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    /// <summary>
    /// SQLite persistence for items / tabs / item_formats. This file owns the connection, schema, migrations and
    /// the PRAGMAs; the queries live in the partial files next to it (Items, Dedupe, Eviction, Tabs).
    /// <para>
    /// THREAD SAFETY: there is exactly ONE writer connection and every public member is safe to call from any
    /// thread. Each one takes the single private <c>_gate</c> lock around its database calls only (hashing and other
    /// CPU work happen before the lock is taken; events are raised after it is released), so the capture thread
    /// and the UI thread serialise instead of racing on the connection. The lock is reentrant, so a public method
    /// may call another. The static <c>Read*</c> helpers run on a caller-owned connection and need no lock.
    /// </para>
    /// </summary>
    public sealed partial class ClipboardStore : IDisposable
    {
        SqliteConnection _conn; // replaced in place by the corruption recovery; touch it only under _gate
        readonly object _gate = new object();
        readonly string _path;

        /// <summary>Built-in Pinned container. Any item with a tab_id is exempt from cap eviction and Clear.</summary>
        public long PinnedTabId { get; private set; }

        /// <summary>
        /// True when the old database could not be read and was moved to clip.db.corrupt-&lt;timestamp&gt; instead of
        /// killing startup. History is a cache; the App may toast the loss.
        /// </summary>
        public bool RecoveredFromCorruption { get; private set; }

        /// <summary>Word-for-word what the App tells the user after a recovery; one home for the sentence.</summary>
        public const string CorruptionNotice =
            "Clip history could not be read and was moved aside. A fresh history has started.";

        /// <summary>
        /// Raised after a MID-SESSION recovery — a capture hit a damaged data page, which the constructor never
        /// sees because the header still opens. The App shows one notice and reloads; a startup recovery is
        /// reported by <see cref="RecoveredFromCorruption"/> instead.
        /// </summary>
        public event Action CorruptionRecovered;

        public ClipboardStore(string dbPath)
        {
            _path = dbPath;
            try
            {
                _conn = Open(dbPath);
                Migrate(_conn);
            }
            catch (SqliteException ex) when (IsCorruption(ex))
            {
                // Never start with no app: move the unreadable file aside and carry on with a fresh one (A2-05).
                Recover();
            }
        }

        /// <summary>
        /// Runs one capture write. A file that opens but fails to write (SQLITE_CORRUPT on a damaged data page)
        /// is recovered ONCE and the write retried on the fresh file; a second failure is a real error and
        /// propagates. Without this the app starts fine, then dies on every copy (AUDIT P1).
        /// </summary>
        public void WriteWithRecovery(Action write)
        {
            try
            {
                write(); // not under _gate: the write takes it per store call, and the caller may do CPU work too
            }
            catch (SqliteException ex) when (IsCorruption(ex))
            {
                Recover();
                write();
            }
        }

        /// <summary>
        /// The one corruption recovery: a genuinely unreadable file (SQLITE_CORRUPT / SQLITE_NOTADB) is renamed
        /// aside and a fresh database is created. Startup and a failed capture share this routine.
        /// </summary>
        void Recover()
        {
            lock (_gate)
            {
                _conn?.Dispose();
                SqliteConnection.ClearAllPools();
                MoveAside(_path);
                var conn = Open(_path);
                Migrate(conn);
                _conn = conn;
                RecoveredFromCorruption = true;
            }
            CorruptionRecovered?.Invoke(); // outside the lock: a handler may call back into the store from any thread
        }

        static SqliteConnection Open(string dbPath)
        {
            var conn = new SqliteConnection($"Data Source={dbPath}");
            try
            {
                conn.Open();
                // WAL + NORMAL: 100 autocommit inserts measured 444-465 ms before, 10-15 ms after.
                // busy_timeout turns a locked database into a 3-second wait instead of the 30-second
                // provider default, so one busy reader can never freeze the shell for half a minute.
                // secure_delete OFF: ON zero-writes every deleted byte, so evicting or clearing multi-MB bodies
                // wrote the same volume again. wal_autocheckpoint OFF: the default checkpoint (copy + fsync of a
                // multi-GB file) ran inside the committing call, up to ~0.5 s measured; AfterWrite runs a PASSIVE
                // one on a worker instead. journal_size_limit truncates the WAL back afterwards.
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; " +
                                         "PRAGMA busy_timeout=3000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-8000; " +
                                         "PRAGMA secure_delete=OFF; PRAGMA wal_autocheckpoint=0; PRAGMA journal_size_limit=67108864;";
                    pragma.ExecuteNonQuery();
                }
                CreateSchema(conn);
                return conn;
            }
            catch
            {
                conn.Dispose(); // close the half-open handle before the caller sees the failure
                throw;
            }
        }

        static void CreateSchema(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS items (
  id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, text TEXT, html TEXT,
  rtf TEXT, image BLOB, thumb BLOB, uris TEXT, app_name TEXT, window_title TEXT,
  captured_at TEXT NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, size_bytes INTEGER,
  tab_id INTEGER, image_hash TEXT, sort_seq INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS item_formats (
  id INTEGER PRIMARY KEY AUTOINCREMENT, item_id INTEGER NOT NULL, fmt TEXT NOT NULL, data BLOB NOT NULL);
CREATE INDEX IF NOT EXISTS ix_fmt_item ON item_formats(item_id);
CREATE TABLE IF NOT EXISTS tabs (
  id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE UNIQUE,
  kind TEXT NOT NULL, sort_order INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);";
            cmd.ExecuteNonQuery();
        }

        /// <summary>Schema upgrades for databases created by older builds. Runs on every open; every step is idempotent.</summary>
        void Migrate(SqliteConnection conn)
        {
            AddColumnIfMissing(conn, "rtf", "TEXT");
            AddColumnIfMissing(conn, "tab_id", "INTEGER");
            AddColumnIfMissing(conn, "image_hash", "TEXT");
            // Text-dedupe key: without it every copy scans all main-history bodies on the UI thread.
            AddColumnIfMissing(conn, "text_hash", "TEXT");
            AddColumnIfMissing(conn, "sort_seq", "INTEGER NOT NULL DEFAULT 0");

            using (var cmd = conn.CreateCommand())
            {
                // pinned is retired: tab_id is the only pin state, so an item the user unpins stays unpinned on the
                // next start instead of being re-adopted (A2-04). Adopt first, then clear the dead flag everywhere.
                // sort_seq is the one monotonic sort key: insert and a dedupe hit take MAX+1, so a re-copied clip
                // returns to the top while captured_at stays the display stamp. Backfilling from id preserves the
                // order this database already had (552e648 ordered by id DESC) exactly, and is a no-op afterwards.
                cmd.CommandText = @"
UPDATE items SET sort_seq = id WHERE sort_seq = 0;
DROP INDEX IF EXISTS ix_captured;
CREATE INDEX IF NOT EXISTS ix_sort_seq ON items(sort_seq DESC);
CREATE INDEX IF NOT EXISTS ix_items_tab ON items(tab_id);
CREATE INDEX IF NOT EXISTS ix_image_hash ON items(image_hash);
-- Counts the tab strip needs, narrow enough to stay an index-only scan.
CREATE INDEX IF NOT EXISTS ix_kind ON items(tab_id, kind);
-- Text-dedupe key: an indexed hash lookup instead of a full body scan per copy.
CREATE INDEX IF NOT EXISTS ix_text_hash ON items(text_hash);
INSERT INTO tabs (name, kind, sort_order, created_at)
SELECT 'Pinned', 'builtin', 0, strftime('%Y-%m-%dT%H:%M:%S','now','localtime')
WHERE NOT EXISTS (SELECT 1 FROM tabs WHERE name = 'Pinned');
UPDATE items SET tab_id = (SELECT id FROM tabs WHERE name = 'Pinned') WHERE pinned = 1 AND tab_id IS NULL;
UPDATE items SET pinned = 0 WHERE pinned = 1;
DELETE FROM item_formats WHERE item_id NOT IN (SELECT id FROM items);
-- Deleting a row takes its format blobs with it, in the same statement: evict/clear/delete never sweep for orphans.
CREATE TRIGGER IF NOT EXISTS tr_items_formats AFTER DELETE ON items
BEGIN DELETE FROM item_formats WHERE item_id = old.id; END";
                cmd.ExecuteNonQuery();
            }

            // ix_list is the old clock-order definition on databases from before sort_seq. Its key order cannot
            // provide ORDER BY sort_seq DESC, id DESC, so rebuild it once. One covering index answers the whole
            // list (metadata + preview + body length + size), so opening the popup or switching tabs never reads
            // a payload blob or a table row; captured_at stays a trailing column because Query returns it. The
            // 1200 literal must stay identical to ClipboardStore.PreviewChars and the substr() in Query.
            if (!IndexHasColumn(conn, "ix_list", "sort_seq") || !IndexHasColumn(conn, "ix_list", "size_bytes"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
DROP INDEX IF EXISTS ix_list;
CREATE INDEX ix_list ON items(tab_id, sort_seq DESC, id DESC, kind, app_name,
  window_title, uris, substr(text,1,1200), length(text), captured_at, size_bytes);";
                cmd.ExecuteNonQuery();
            }

            BackfillHashes(conn); // one-time: rows from older builds get their dedupe hash (see ClipboardStore.Dedupe.cs)

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM tabs WHERE name = 'Pinned' LIMIT 1";
                var id = cmd.ExecuteScalar();
                if (id == null) throw new InvalidOperationException("Clip database is missing the built-in Pinned tab.");
                PinnedTabId = (long)id;
            }
        }

        /// <summary>A column ADD guarded by the real schema, not by matching an English error message (A2-13).</summary>
        static void AddColumnIfMissing(SqliteConnection conn, string name, string type)
        {
            using (var info = conn.CreateCommand())
            {
                info.CommandText = "SELECT 1 FROM pragma_table_info('items') WHERE name = $n";
                info.Parameters.AddWithValue("$n", name);
                if (info.ExecuteScalar() != null) return;
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"ALTER TABLE items ADD COLUMN {name} {type}"; // name/type are compile-time constants
            cmd.ExecuteNonQuery();
        }

        /// <summary>True when the index exists and lists the column among its keys. Both names are compile-time constants.</summary>
        static bool IndexHasColumn(SqliteConnection conn, string index, string column)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT 1 FROM pragma_index_info('{index}') WHERE name = '{column}'";
            return cmd.ExecuteScalar() != null;
        }

        // Only a genuinely unreadable file is moved aside; a busy or locked one is somebody else's session and is
        // rethrown, never renamed (renaming it would take the history away from a healthy running instance).
        static bool IsCorruption(SqliteException ex) =>
            ex.SqliteErrorCode == 11 || ex.SqliteErrorCode == 26; // SQLITE_CORRUPT, SQLITE_NOTADB

        void MoveAside(string dbPath)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var from = dbPath + suffix;
                if (File.Exists(from)) MoveFileWithRetry(from, $"{dbPath}.corrupt-{stamp}{suffix}");
            }
        }

        /// <summary>
        /// A bridge read connection stays open for the ~80 ms one list read takes, and Windows lets that handle
        /// block the rename even though the data is unreadable. Three 100 ms retries cover a request-sized read;
        /// after that the failure is real (a foreign process holding the file) and must surface.
        /// </summary>
        static void MoveFileWithRetry(string from, string to)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(from, to, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(100);
                }
            }
        }

        const long CheckpointWalBytes = 16L * 1024 * 1024;
        int _checkpointing;
        volatile bool _disposed;

        /// <summary>
        /// Called after a capture write, outside the lock. Once the WAL passes 16 MB a PASSIVE checkpoint runs on a
        /// worker with its own connection: it never blocks the writer or readers, so no capture or paste pays for the
        /// copy + fsync. At most one runs at a time; failure is harmless (the WAL just stays until the next one).
        /// </summary>
        void AfterWrite()
        {
            try
            {
                if (new FileInfo(_path + "-wal").Length < CheckpointWalBytes) return;
            }
            catch (IOException) { return; } // no WAL file yet: nothing to checkpoint
            if (Interlocked.Exchange(ref _checkpointing, 1) == 1) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (_disposed) return;
                    using var conn = new SqliteConnection($"Data Source={_path}");
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA busy_timeout=3000; PRAGMA wal_checkpoint(PASSIVE)";
                    cmd.ExecuteNonQuery();
                }
                catch { } // advisory only: the next write past the threshold tries again
                finally { Volatile.Write(ref _checkpointing, 0); }
            });
        }

        public void Dispose()
        {
            _disposed = true;
            lock (_gate) _conn.Dispose();
        }
    }
}
