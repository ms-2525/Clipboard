using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    public sealed partial class ClipboardStore
    {
        /// <summary>Full SHA-256 of the PNG, hex. Deterministic and collision-safe enough to be the dedupe key.</summary>
        static string ImageHash(ClipboardItem it) =>
            it.Kind == "image" && it.Image != null && it.Image.Length > 0
                ? it.ImageHash ?? Convert.ToHexString(SHA256.HashData(it.Image))
                : null;

        /// <summary>
        /// Dedupe key for text/files rows: SHA-256 over UTF-8, hex. Null for images and empty bodies, which are
        /// never deduped. The lookup trusts the hash alone (256 bits), so it never reads a stored body: every
        /// write that changes a body (insert, restore, <see cref="Update"/>, the one-time backfill) keeps it in step.
        /// </summary>
        static string TextHash(ClipboardItem it) =>
            it.Kind == "image" || string.IsNullOrEmpty(it.Text)
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(it.Text)));

        /// <summary>Both keys, computed by the caller BEFORE it takes the store lock (hashing 10 MB takes tens of ms).</summary>
        static (string image, string text) Hashes(ClipboardItem it) => (ImageHash(it), TextHash(it));

        /// <summary>
        /// Exact-match dedupe against main history only, by indexed hash lookup (ix_image_hash / ix_text_hash):
        /// no body or blob is read to decide. A copy in a tab is never matched, so it cannot swallow a fresh
        /// history copy. Empty or null text is never deduped. On a hit the existing row takes the new metadata,
        /// formats and display timestamp AND the next sort_seq, so re-copying an old clip returns it to the top.
        /// </summary>
        /// <param name="keepStoredBody">
        /// True when this copy could not read the clipboard's formats. The row still moves to the top,
        /// and its stored HTML, RTF and format blobs stay. Replacing them would wipe a good earlier copy.
        /// A plain-only text copy (no HTML, no RTF, only Text/UnicodeText/OemText/Locale formats) is treated
        /// the same way, so re-copying the same words from Notepad keeps the earlier Word formatting.
        /// </param>
        public bool TryDedupeMoveToTop(ClipboardItem it, bool keepStoredBody = false)
        {
            keepStoredBody |= IsPlainOnlyText(it);
            var (hash, thash) = Hashes(it);
            if (hash == null && thash == null) return false;

            lock (_gate)
            {
                long id;
                using (var find = _conn.CreateCommand())
                {
                    // INDEXED BY pins the plan: a candidate is one index probe, never a scan of the table.
                    if (hash != null)
                    {
                        find.CommandText = "SELECT id FROM items INDEXED BY ix_image_hash WHERE image_hash = $h"
                            + " AND tab_id IS NULL AND kind = 'image' ORDER BY sort_seq DESC, id DESC LIMIT 1";
                        find.Parameters.AddWithValue("$h", hash);
                    }
                    else
                    {
                        find.CommandText = "SELECT id FROM items INDEXED BY ix_text_hash WHERE text_hash = $h"
                            + " AND tab_id IS NULL AND kind = $kind ORDER BY sort_seq DESC, id DESC LIMIT 1";
                        find.Parameters.AddWithValue("$h", thash);
                        find.Parameters.AddWithValue("$kind", it.Kind);
                    }
                    var hit = find.ExecuteScalar();
                    if (hit == null) return false;
                    id = (long)hit;
                }

                using var tx = _conn.BeginTransaction();
                using (var upd = _conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = keepStoredBody
                        ? @"UPDATE items SET captured_at = $at, app_name = $app, window_title = $title,
  sort_seq = (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items) WHERE id = $id"
                        : @"UPDATE items SET captured_at = $at, app_name = $app, window_title = $title, html = $html, rtf = $rtf,
  thumb = COALESCE($thumb, thumb),
  sort_seq = (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items) WHERE id = $id;
DELETE FROM item_formats WHERE item_id = $id";
                    upd.Parameters.AddWithValue("$at", it.CapturedAt);
                    upd.Parameters.AddWithValue("$app", (object)it.AppName ?? DBNull.Value);
                    upd.Parameters.AddWithValue("$title", (object)it.WindowTitle ?? DBNull.Value);
                    if (!keepStoredBody)
                    {
                        upd.Parameters.AddWithValue("$html", (object)it.Html ?? DBNull.Value);
                        upd.Parameters.AddWithValue("$rtf", (object)it.Rtf ?? DBNull.Value);
                        upd.Parameters.AddWithValue("$thumb", (object)it.Thumb ?? DBNull.Value);
                    }
                    upd.Parameters.AddWithValue("$id", id);
                    upd.ExecuteNonQuery();
                }
                if (!keepStoredBody) InsertFormatsCore(id, it.Formats, tx);
                tx.Commit();
                it.Id = id;
                AfterWrite();
                return true;
            }
        }

        static bool IsPlainOnlyText(ClipboardItem it) =>
            it.Kind == "text" && string.IsNullOrEmpty(it.Html) && string.IsNullOrEmpty(it.Rtf)
            && (it.Formats == null || it.Formats.TrueForAll(f => f.fmt is "Text" or "UnicodeText" or "OemText" or "Locale"));

        /// <summary>PRAGMA user_version at or above this means every row already has its dedupe hash.</summary>
        const int HashesBackfilledVersion = 1;
        const int BackfillBatch = 16; // rows per transaction: bounds the WAL growth when bodies are megabytes

        /// <summary>
        /// ONE-TIME migration (runs inside <see cref="Migrate"/>): rows written before the hash columns existed get
        /// their text_hash / image_hash so the dedupe lookup never needs a body-comparing fallback. Resumable:
        /// batches commit separately, user_version is set only at the end, and a re-run only sees rows still NULL
        /// (found through the hash index, never by scanning bodies). Rows with an empty body stay NULL on purpose.
        /// </summary>
        static void BackfillHashes(SqliteConnection conn)
        {
            if (ScalarLong(conn, "PRAGMA user_version") >= HashesBackfilledVersion) return;
            var sw = Stopwatch.StartNew();
            int texts = BackfillColumn(conn, "text", "text_hash", "ix_text_hash", "kind <> 'image'", forImages: false);
            int images = BackfillColumn(conn, "image", "image_hash", "ix_image_hash", "kind = 'image'", forImages: true);
            using (var done = conn.CreateCommand())
            {
                done.CommandText = $"PRAGMA user_version = {HashesBackfilledVersion}";
                done.ExecuteNonQuery();
            }
            if (texts + images > 0)
                DiagLog.Write("store", $"hash backfill done: {texts} text + {images} image rows in {sw.ElapsedMilliseconds} ms");
        }

        // All string arguments are compile-time constants from BackfillHashes, never user input.
        static int BackfillColumn(SqliteConnection conn, string bodyCol, string hashCol, string index, string kindPredicate,
            bool forImages)
        {
            int total = 0;
            long last = 0;
            for (int batch = 1; ; batch++)
            {
                var ids = new List<long>(BackfillBatch);
                using (var q = conn.CreateCommand())
                {
                    q.CommandText = $"SELECT id FROM items INDEXED BY {index} WHERE {hashCol} IS NULL AND id > $last"
                        + $" AND {kindPredicate} ORDER BY id LIMIT {BackfillBatch}";
                    q.Parameters.AddWithValue("$last", last);
                    using var r = q.ExecuteReader();
                    while (r.Read()) ids.Add(r.GetInt64(0));
                }
                if (ids.Count == 0) return total;

                using var tx = conn.BeginTransaction();
                using var read = conn.CreateCommand();
                read.Transaction = tx;
                read.CommandText = $"SELECT {bodyCol} FROM items WHERE id = $id";
                var pReadId = read.Parameters.Add("$id", SqliteType.Integer);
                using var write = conn.CreateCommand();
                write.Transaction = tx;
                write.CommandText = $"UPDATE items SET {hashCol} = $h WHERE id = $id";
                var pHash = write.Parameters.Add("$h", SqliteType.Text);
                var pWriteId = write.Parameters.Add("$id", SqliteType.Integer);
                foreach (long id in ids)
                {
                    pReadId.Value = id;
                    byte[] bytes;
                    using (var r = read.ExecuteReader())
                    {
                        if (!r.Read() || r.IsDBNull(0)) continue;
                        bytes = forImages ? (byte[])r.GetValue(0) : Encoding.UTF8.GetBytes(r.GetString(0));
                    }
                    if (bytes.Length == 0) continue;
                    pHash.Value = Convert.ToHexString(SHA256.HashData(bytes));
                    pWriteId.Value = id;
                    write.ExecuteNonQuery();
                    total++;
                }
                tx.Commit();
                last = ids[^1];
                if (batch % 8 == 0) DiagLog.Write("store", $"hash backfill {hashCol}: {total} rows so far");
            }
        }

        static long ScalarLong(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }
}
