using System;
using System.Collections.Generic;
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
        /// Cheap gate on the UI thread (three PRAGMAs, no file rewrite): VACUUM is worth it only once a
        /// quarter of the file is free and at least 512 KB. Deleting a few KB of text never triggers it.
        /// Caller holds the store lock.
        /// </summary>
        bool ShouldCompactBackground()
        {
            try
            {
                long freelist = ScalarLong(_conn, "PRAGMA freelist_count");
                long pages = ScalarLong(_conn, "PRAGMA page_count");
                if (freelist * 4 < pages) return false;
                return freelist * ScalarLong(_conn, "PRAGMA page_size") >= 512 * 1024;
            }
            catch { return false; } // advisory only: the rows are already gone
        }

        /// <summary>
        /// VACUUM + truncating checkpoint on a worker with its own connection. The UI thread never waits:
        /// a multi-hundred-MB rewrite used to freeze the popup for seconds with a disk-IO storm. Best-effort:
        /// a busy database simply skips the shrink, rows are already gone.
        /// </summary>
        void CompactInBackground()
        {
            string path = _path;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    using var conn = new SqliteConnection($"Data Source={path}");
                    conn.Open();
                    using (var pragma = conn.CreateCommand())
                    {
                        pragma.CommandText = "PRAGMA busy_timeout=3000; PRAGMA temp_store=FILE;";
                        pragma.ExecuteNonQuery();
                    }
                    using (var vacuum = conn.CreateCommand())
                    {
                        vacuum.CommandText = "VACUUM;";
                        vacuum.CommandTimeout = 60;
                        vacuum.ExecuteNonQuery();
                    }
                    using (var checkpoint = conn.CreateCommand())
                    {
                        checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                        checkpoint.ExecuteNonQuery();
                    }
                }
                catch { } // advisory only
            });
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
