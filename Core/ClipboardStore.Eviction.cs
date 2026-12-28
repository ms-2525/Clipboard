using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    public sealed partial class ClipboardStore
    {
        public void Delete(long id) => DeleteMany(new[] { id });

        /// <summary>
        /// One history delete (single or multi-select) in ONE transaction. The tr_items_formats trigger removes the
        /// row's format blobs. No compaction here: VACUUM rewrites the whole file, and doing that synchronously on
        /// the UI thread froze the popup for seconds. SQLite reuses the freed pages for the next captures; the file
        /// shrinks in the background when enough of it is free.
        /// </summary>
        public void DeleteMany(IReadOnlyList<long> ids)
        {
            if (ids == null || ids.Count == 0) return;
            var distinct = new HashSet<long>(ids);
            if (distinct.Count == 0) return;

            bool compact;
            lock (_gate)
            {
                using (var tx = _conn.BeginTransaction())
                {
                    using var itm = _conn.CreateCommand();
                    itm.Transaction = tx;
                    itm.CommandText = "DELETE FROM items WHERE id = $id";
                    var pItm = itm.Parameters.Add("$id", SqliteType.Integer);
                    foreach (long id in distinct)
                    {
                        pItm.Value = id;
                        itm.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                // Best-effort shrink without blocking the UI: SQLite reuses the freed pages either way, but the
                // Settings meter only drops after a VACUUM, so kick one off in the background when enough is free.
                compact = ShouldCompactBackground();
            }
            if (compact) CompactInBackground();
        }

        /// <summary>
        /// Cheap gate (three PRAGMAs, no file rewrite): compaction is worth it only once a
        /// quarter of the file is free and at least 512 KB. Deleting a few KB of text never triggers it.
        /// Caller holds the store lock.
        /// </summary>
        bool ShouldCompactBackground() => NeedsCompaction(_conn);

        /// <summary>Freelist share on any connection; the worker opens a short-lived one per check.</summary>
        static bool NeedsCompaction(SqliteConnection conn)
        {
            try
            {
                long freelist = ScalarLong(conn, "PRAGMA freelist_count");
                long pages = ScalarLong(conn, "PRAGMA page_count");
                if (freelist * 4 < pages) return false;
                long pageSize = ScalarLong(conn, "PRAGMA page_size");
                return freelist * pageSize >= 512 * 1024;
            }
            catch { return false; } // advisory only: the rows are already gone
        }

        bool NeedsCompaction(string path)
        {
            if (_disposed || _recovering) return false;
            try
            {
                using var conn = OpenCompact(path);
                if (_disposed || _recovering) return false;
                return NeedsCompaction(conn);
            }
            catch { return false; } // unreadable state: stop this pass
        }

        /// <summary>
        /// Shrink in small idle pieces on a worker with its own short-lived connection. The UI thread never
        /// waits: each step frees a few MB and holds the lock for milliseconds, with a breather between steps
        /// so captures interleave. Every connection is disposed before a sleep or backoff, so a corruption
        /// recovery can rename the file without a worker handle in the way. A step that finds the writer busy
        /// skips at once instead of queuing behind it — the old full VACUUM held the write lock for seconds,
        /// and a copy landing mid-shrink waited on it. The pass retries for a while because a busy checkpoint
        /// or a missed lock is transient; giving up leaves rows already gone, just a larger file until the
        /// next Clear or delete re-triggers. Best-effort throughout.
        /// </summary>
        int _compacting, _compactAgain;

        void CompactInBackground()
        {
            // One shrink pass at a time; a request during it re-runs the pass once it ends, so none is lost.
            if (Interlocked.Exchange(ref _compacting, 1) == 1) { Volatile.Write(ref _compactAgain, 1); return; }
            string path = _path;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (_disposed) return;
                    // Fresh databases run auto_vacuum=INCREMENTAL, so each step below returns pages to the
                    // file. On an older database the steps are no-ops and the file simply does not shrink.
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        if (_disposed || _recovering) return;
                        if (IsCompact(path)) return;
                        if (attempt > 0)
                        {
                            Thread.Sleep(500); // back off; captures and checkpoints interleave
                            if (_disposed || _recovering) return;
                        }
                        for (int i = 0; i < 20; i++)
                        {
                            if (_disposed || _recovering) return;
                            if (!CompactStep(path)) break; // busy or failed: retry the whole pass later
                            Thread.Sleep(50); // breather so captures interleave between pieces
                            if (!NeedsCompaction(path)) break;
                        }
                        if (_disposed || _recovering) return;
                        TruncateWal(path);
                    }
                }
                catch { } // advisory only
                finally
                {
                    Volatile.Write(ref _compacting, 0);
                    if (Interlocked.Exchange(ref _compactAgain, 0) == 1 && !_disposed) CompactInBackground();
                }
            });
        }

        /// <summary>One 1000-page incremental vacuum under the store lock, on a short-lived connection.</summary>
        bool CompactStep(string path)
        {
            if (_disposed || _recovering) return false;
            SqliteConnection conn;
            try { conn = OpenCompact(path); }
            catch (SqliteException) { return false; } // busy/unreadable: retry later
            bool entered = false;
            try
            {
                if (_disposed || _recovering) return false;
                entered = Monitor.TryEnter(_gate);
                if (!entered) return false; // a capture is writing: never queue behind it, retry later
                if (_disposed || _recovering) return false;
                using var vac = conn.CreateCommand();
                vac.CommandText = "PRAGMA incremental_vacuum(1000)";
                vac.CommandTimeout = 30;
                try { vac.ExecuteNonQuery(); }
                catch (SqliteException) { return false; } // locked/busy: retry later
                return true;
            }
            finally
            {
                try { conn.Dispose(); }
                finally { if (entered) Monitor.Exit(_gate); }
            }
        }

        /// <summary>
        /// The meter counts db + WAL, and with autocheckpoint off the dead frames sit in the WAL: pages freed
        /// above never reach the meter until a checkpoint truncates it. Truncate, but only a small live image
        /// and only while no capture is writing — copying a gigabyte image would hold the lock for seconds,
        /// the exact freeze this piece-work replaces. A big live image keeps its WAL (capped at 64 MB by
        /// journal_size_limit) until the next Clear.
        /// </summary>
        void TruncateWal(string path)
        {
            if (_disposed || _recovering) return;
            bool truncating = false;
            try
            {
                truncating = Monitor.TryEnter(_gate);
                if (truncating && !_disposed && !_recovering)
                {
                    using var conn = OpenCompact(path);
                    long live = ScalarLong(conn, "PRAGMA page_count") - ScalarLong(conn, "PRAGMA freelist_count");
                    if (live * ScalarLong(conn, "PRAGMA page_size") <= 128L * 1024 * 1024)
                    {
                        using var checkpoint = conn.CreateCommand();
                        checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                        checkpoint.ExecuteNonQuery();
                    }
                }
            }
            catch (SqliteException) { } // a reader held on: back off, rows are already gone
            finally { if (truncating) Monitor.Exit(_gate); }
        }

        /// <summary>Compact enough for the Settings meter: no freelist worth freeing and a small WAL.</summary>
        bool IsCompact(string path)
        {
            if (_disposed || _recovering) return true;
            try
            {
                using var conn = OpenCompact(path);
                if (_disposed || _recovering) return true;
                if (NeedsCompaction(conn)) return false;
                long wal = 0;
                try
                {
                    var info = new FileInfo(path + "-wal");
                    if (info.Exists) wal = info.Length;
                }
                catch (IOException) { } // the file may vanish mid-check; treat as compact
                return wal < 1024 * 1024;
            }
            catch { return true; } // unreadable state: stop retrying
        }

        /// <summary>Worker connection: unpooled so Dispose closes the handle, short busy timeout, disk temp store.</summary>
        static SqliteConnection OpenCompact(string path)
        {
            var conn = new SqliteConnection($"Data Source={path};Pooling=False");
            try
            {
                conn.Open();
                using var pragma = conn.CreateCommand();
                pragma.CommandText = "PRAGMA busy_timeout=300; PRAGMA temp_store=FILE;";
                pragma.ExecuteNonQuery();
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        /// <summary>"Clear History" means main history: Clipboard and Images. Pinned and tab items are kept.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                using var tx = _conn.BeginTransaction();
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                // One transaction: a crash can never leave a half-cleared list. The trigger drops the format blobs.
                cmd.CommandText = "DELETE FROM items WHERE tab_id IS NULL";
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            // The file shrink runs off the UI thread (see CompactInBackground).
            CompactInBackground();
        }

        /// <summary>
        /// Main history keeps up to <paramref name="max"/> text-kind clips (text, rich, files) AND, separately, up to
        /// <paramref name="max"/> image clips: copying 1000 photos never evicts a text clip. Called on every capture,
        /// so the common case is one covering-index GROUP BY and nothing else. Tab items (Pinned, custom) are never
        /// evicted: they limit the main-history budget only, so protection never makes a fresh capture fail.
        /// Eviction is one DELETE per kind driven by the covering index (no body read, no row-by-row loop); the
        /// tr_items_formats trigger removes the format blobs. "Oldest" is sort_seq: a DST fall-back must not evict
        /// the clip just copied, and a re-copied clip counts as newest.
        /// </summary>
        public void EnforceCap(int max)
        {
            lock (_gate)
            {
                var (clips, images) = Counts();
                bool evictClips = clips > max, evictImages = images > max;
                if (!evictClips && !evictImages) return;

                using var tx = _conn.BeginTransaction();
                if (evictImages) EvictBeyond(tx, "kind = 'image'", max);
                if (evictClips) EvictBeyond(tx, "kind <> 'image'", max);
                tx.Commit();
            }
        }

        // kindPredicate is one of two compile-time constants from EnforceCap.
        void EvictBeyond(SqliteTransaction tx, string kindPredicate, int keep)
        {
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
DELETE FROM items WHERE id IN (
  SELECT id FROM items WHERE tab_id IS NULL AND " + kindPredicate + @"
  ORDER BY sort_seq DESC, id DESC LIMIT -1 OFFSET $m)";
            cmd.Parameters.AddWithValue("$m", keep);
            cmd.ExecuteNonQuery();
        }
    }
}
