using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    /// <summary>
    /// SQLite persistence for items / tabs / item_formats. This file owns the connection, the schema and
    /// the PRAGMAs; the queries live in the partial files next to it (Items, Dedupe, Eviction, Tabs).
    /// <para>
    /// Schema is created fresh and idempotently with no data migrations (the owner can delete the data folder);
    /// the one legacy accommodation is rebuilding an empty FTS index from existing bodies in Open.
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
            "Clip could not read its history file, so it started a new, empty history. The old file was kept in the data folder.";

        /// <summary>
        /// Incremented by every successful recovery (startup or mid-session): capture compares it around a write
        /// to raise its notice only after the capture/skip events for that same save.
        /// </summary>
        public int RecoveryCount { get; private set; }

        int _recoveryPending;
        volatile bool _recovering;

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
            // A previous move-aside failed (file still held): retry it before writing on the disposed connection.
            if (Volatile.Read(ref _recoveryPending) != 0) Recover();
            try
            {
                write(); // not under _gate: the write takes it per store call, and the caller may do CPU work too
            }
            catch (SqliteException ex) when (IsCorruption(ex))
            {
                Volatile.Write(ref _recoveryPending, 1);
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
                _recovering = true;
                try
                {
                    _conn?.Dispose();
                    SqliteConnection.ClearAllPools();
                    MoveAside(_path);
                    var conn = Open(_path);
                    Migrate(conn);
                    _conn = conn;
                    RecoveredFromCorruption = true;
                    RecoveryCount++;
                    Volatile.Write(ref _recoveryPending, 0);
                }
                finally
                {
                    _recovering = false;
                }
            }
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
                    // auto_vacuum INCREMENTAL takes effect only on a fresh database (a silent no-op on an old one),
                // and only when set BEFORE journal_mode=WAL: once WAL is on, the flag is frozen at 0. Frees go
                // to the freelist and CompactInBackground returns them in small idle pieces instead of one
                // write-locking VACUUM rewrite.
                using (var pragma = conn.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; " +
                                         "PRAGMA busy_timeout=3000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-8000; " +
                                         "PRAGMA secure_delete=OFF; PRAGMA wal_autocheckpoint=0; PRAGMA journal_size_limit=67108864;";
                    pragma.ExecuteNonQuery();
                }
                CreateSchema(conn);
                // A database from before the FTS table has bodies but an empty index: build it once on open
                // so later searches (especially symbol terms that use the index as a prefilter) see old rows.
                try
                {
                    using var fts = conn.CreateCommand();
                    // The FTS5 docsize shadow table (not the external-content view) is empty until a row is indexed.
                    fts.CommandText = "SELECT EXISTS(SELECT 1 FROM item_bodies WHERE text IS NOT NULL AND text <> '' LIMIT 1) " +
                                      "AND NOT EXISTS(SELECT 1 FROM items_fts_docsize LIMIT 1)";
                    if (Convert.ToInt64(fts.ExecuteScalar()) != 0)
                    {
                        fts.CommandText = "INSERT INTO items_fts(items_fts) VALUES('rebuild')";
                        fts.ExecuteNonQuery();
                    }
                }
                catch (SqliteException ex)
                {
                    // A failed rebuild must not abort startup: drop the triggers/table so search uses the exact scan.
                    DiagLog.Write("store", "legacy FTS rebuild FAILED: " + ex.Message);
                    try
                    {
                        using var drop = conn.CreateCommand();
                        drop.CommandText = "DROP TRIGGER IF EXISTS items_fts_ai; DROP TRIGGER IF EXISTS items_fts_ad; " +
                                           "DROP TRIGGER IF EXISTS items_fts_au; DROP TABLE IF EXISTS items_fts;";
                        drop.ExecuteNonQuery();
                    }
                    catch (SqliteException dropEx) { DiagLog.Write("store", "FTS fallback drop FAILED: " + dropEx.Message); }
                }
                return conn;
            }
            catch
            {
                conn.Dispose(); // close the half-open handle before the caller sees the failure
                throw;
            }
        }

        /// <summary>
        /// The whole schema in one place, every statement idempotent. Bodies (full text, HTML, RTF, full
        /// image) live in <c>item_bodies</c>, one row per item; <c>items</c> carries only the small metadata
        /// a list page, count or reorder needs (preview, lengths, thumb, hashes, sort key). Touch, pin, move
        /// and dedupe-hit updates therefore rewrite bytes, never megabytes. The 1200 literal must stay
        /// identical to <see cref="PreviewChars"/>: SQLite only uses an expression for an identical one, and
        /// INSERT computes the preview with the same substr() the old covering index used, so the stored
        /// preview is byte-identical to what Query used to cut. WHEN old.text IS NOT new.text keeps
        /// metadata rewrites from re-indexing an unchanged body.
        /// </summary>
        static void CreateSchema(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS items (
  id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, preview TEXT,
  text_len INTEGER NOT NULL DEFAULT 0, thumb BLOB, uris TEXT, app_name TEXT, window_title TEXT,
  captured_at TEXT NOT NULL, size_bytes INTEGER,
  tab_id INTEGER, image_hash TEXT, text_hash TEXT, sort_seq INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS item_bodies (
  item_id INTEGER PRIMARY KEY, text TEXT, html TEXT, rtf TEXT, image BLOB);
CREATE TABLE IF NOT EXISTS item_formats (
  id INTEGER PRIMARY KEY AUTOINCREMENT, item_id INTEGER NOT NULL, fmt TEXT NOT NULL, data BLOB NOT NULL);
CREATE INDEX IF NOT EXISTS ix_fmt_item ON item_formats(item_id);
CREATE TABLE IF NOT EXISTS tabs (
  id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE UNIQUE,
  kind TEXT NOT NULL, sort_order INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_sort_seq ON items(sort_seq DESC);
CREATE INDEX IF NOT EXISTS ix_items_tab ON items(tab_id);
CREATE INDEX IF NOT EXISTS ix_image_hash ON items(image_hash);
CREATE INDEX IF NOT EXISTS ix_text_hash ON items(text_hash);
-- Counts the tab strip needs, narrow enough to stay an index-only scan.
CREATE INDEX IF NOT EXISTS ix_kind ON items(tab_id, kind);
-- One covering index answers the whole list, so opening the popup or switching tabs never reads
-- a body row or a table row; captured_at stays a trailing column because Query returns it.
CREATE INDEX IF NOT EXISTS ix_list ON items(tab_id, sort_seq DESC, id DESC, kind, app_name,
  window_title, uris, preview, text_len, captured_at, size_bytes);
INSERT INTO tabs (name, kind, sort_order, created_at)
SELECT 'Pinned', 'builtin', 0, strftime('%Y-%m-%dT%H:%M:%S','now','localtime')
WHERE NOT EXISTS (SELECT 1 FROM tabs WHERE name = 'Pinned');
-- Deleting a row takes its format blobs AND its body with it, in the same statement: evict/clear/delete
-- never sweep for orphans.
CREATE TRIGGER IF NOT EXISTS tr_items_formats AFTER DELETE ON items
BEGIN DELETE FROM item_formats WHERE item_id = old.id; END;
CREATE TRIGGER IF NOT EXISTS tr_items_bodies AFTER DELETE ON items
BEGIN DELETE FROM item_bodies WHERE item_id = old.id; END;
-- Word index over item bodies: one FTS lookup per search term instead of a full-body scan per term.
-- One indexed column only: app/uris/title already ride in the list row, so only the body past
-- PreviewChars needs an index. remove_diacritics 0 keeps 'cafe' from matching 'café', like the ordinal
-- case-insensitive rule SearchService.Contains uses. Content lives in item_bodies now, so the
-- triggers fire there; rowids are the item ids, so joins and ORDER BY sort_seq are unchanged.
CREATE VIRTUAL TABLE IF NOT EXISTS items_fts USING fts5(text, content='item_bodies', content_rowid='item_id', tokenize='unicode61 remove_diacritics 0');
CREATE TRIGGER IF NOT EXISTS items_fts_ai AFTER INSERT ON item_bodies BEGIN
  INSERT INTO items_fts(rowid, text) VALUES (new.item_id, new.text);
END;
CREATE TRIGGER IF NOT EXISTS items_fts_ad AFTER DELETE ON item_bodies BEGIN
  INSERT INTO items_fts(items_fts, rowid, text) VALUES ('delete', old.item_id, old.text);
END;
CREATE TRIGGER IF NOT EXISTS items_fts_au AFTER UPDATE ON item_bodies WHEN old.text IS NOT new.text BEGIN
  INSERT INTO items_fts(items_fts, rowid, text) VALUES ('delete', old.item_id, old.text);
  INSERT INTO items_fts(rowid, text) VALUES (new.item_id, new.text);
END;";
            cmd.ExecuteNonQuery();
        }

        /// <summary>Resolves the built-in Pinned tab on every open; the only legacy fix is the FTS rebuild in Open.</summary>
        void Migrate(SqliteConnection conn)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM tabs WHERE name = 'Pinned' LIMIT 1";
                var id = cmd.ExecuteScalar();
                if (id == null) throw new InvalidOperationException("Clip database is missing the built-in Pinned tab.");
                PinnedTabId = (long)id;
            }
        }

        // Only a genuinely unreadable file is moved aside; a busy or locked one is somebody else's session and is
        // rethrown, never renamed (renaming it would take the history away from a healthy running instance).
        static bool IsCorruption(SqliteException ex) =>
            ex.SqliteErrorCode == 11 || ex.SqliteErrorCode == 26; // SQLITE_CORRUPT, SQLITE_NOTADB

        void MoveAside(string dbPath)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var moved = new List<(string from, string to)>();
            try
            {
                // WAL/SHM first: renaming clip.db before a held -wal fails leaves a fresh db beside the old WAL.
                foreach (var suffix in new[] { "-wal", "-shm", "" })
                {
                    var from = dbPath + suffix;
                    if (!File.Exists(from)) continue;
                    var to = $"{dbPath}.corrupt-{stamp}{suffix}";
                    MoveFileWithRetry(from, to);
                    moved.Add((from, to));
                }
            }
            catch
            {
                foreach (var (from, to) in moved)
                    try { File.Move(to, from, overwrite: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // best-effort rollback of a partial recovery
                throw;
            }
        }

        /// <summary>
        /// A bridge read connection stays open while its query runs, and Windows lets that handle block the rename
        /// even though the data is unreadable. 1.5 s of retries cover a slow full-body read; after that the
        /// failure is real (a foreign process holding the file) and must surface.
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
                catch (IOException) when (attempt < 16)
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
                    if (_disposed || _recovering) return;
                    using var conn = new SqliteConnection($"Data Source={_path};Pooling=False");
                    conn.Open();
                    if (_disposed || _recovering) return;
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
