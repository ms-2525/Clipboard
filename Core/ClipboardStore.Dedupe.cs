using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    public enum DedupeResult { Miss, Updated, KeptStoredBody }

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
        /// write that changes a body (insert, restore, <see cref="Update"/>) keeps it in step.
        /// </summary>
        static string TextHash(ClipboardItem it) =>
            it.Kind == "image" || string.IsNullOrEmpty(it.Text)
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(it.Text)));

        /// <summary>Both keys, computed by the caller BEFORE it takes the store lock (hashing 10 MB takes tens of ms).</summary>
        static (string image, string text) Hashes(ClipboardItem it) => (ImageHash(it), TextHash(it));

        /// <summary>Hash once per capture; the write path passes the pair to both dedupe and insert.</summary>
        internal (string image, string text) HashesOf(ClipboardItem it) => Hashes(it);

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
        public DedupeResult DedupeMoveToTop(ClipboardItem it, bool keepStoredBody = false, (string image, string text)? hashes = null)
        {
            bool preserveRequested = keepStoredBody || IsPlainOnlyText(it);
            var (hash, thash) = hashes ?? Hashes(it);
            if (hash == null && thash == null) return DedupeResult.Miss;

            DedupeResult result;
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
                    if (hit == null) return DedupeResult.Miss;
                    id = (long)hit;
                }

                using var tx = _conn.BeginTransaction();
                using (var upd = _conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    // Metadata only: stamp, provenance and sort key. The bodies table is untouched, so
                    // re-copying a 20,000-row table moves it to the top by rewriting bytes, never megabytes.
                    upd.CommandText = @"UPDATE items SET captured_at = $at, app_name = $app, window_title = $title,
  sort_seq = (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items) WHERE id = $id";
                    upd.Parameters.AddWithValue("$at", it.CapturedAt);
                    upd.Parameters.AddWithValue("$app", (object)it.AppName ?? DBNull.Value);
                    upd.Parameters.AddWithValue("$title", (object)it.WindowTitle ?? DBNull.Value);
                    upd.Parameters.AddWithValue("$id", id);
                    upd.ExecuteNonQuery();
                }
                bool preserved = preserveRequested && StoredRowIsRich(id, tx);
                if (!preserved)
                {
                    // The text matched by hash, so only the alternate planes can differ: refresh them.
                    using var body = _conn.CreateCommand();
                    body.Transaction = tx;
                    body.CommandText = "UPDATE item_bodies SET html = $html, rtf = $rtf WHERE item_id = $id";
                    body.Parameters.AddWithValue("$html", NullIfEmpty(it.Html));
                    body.Parameters.AddWithValue("$rtf", NullIfEmpty(it.Rtf));
                    body.Parameters.AddWithValue("$id", id);
                    body.ExecuteNonQuery();
                    using var th = _conn.CreateCommand();
                    th.Transaction = tx;
                    th.CommandText = "UPDATE items SET thumb = COALESCE($thumb, thumb) WHERE id = $id";
                    th.Parameters.AddWithValue("$thumb", (object)it.Thumb ?? DBNull.Value);
                    th.Parameters.AddWithValue("$id", id);
                    th.ExecuteNonQuery();
                    using var fmt = _conn.CreateCommand();
                    fmt.Transaction = tx;
                    // Old blobs are replaced, not kept: drop them before inserting the fresh set.
                    fmt.CommandText = "DELETE FROM item_formats WHERE item_id = $id";
                    fmt.Parameters.AddWithValue("$id", id);
                    fmt.ExecuteNonQuery();
                    InsertFormatsCore(id, it.Formats, tx);
                    using var size = _conn.CreateCommand();
                    size.Transaction = tx;
                    size.CommandText = "UPDATE items SET size_bytes = " + WholeSizeBytesSql + " WHERE id = $id";
                    size.Parameters.AddWithValue("$id", id);
                    size.ExecuteNonQuery();
                }
                tx.Commit();
                it.Id = id;
                result = preserved ? DedupeResult.KeptStoredBody : DedupeResult.Updated;
            }
            if (result == DedupeResult.Updated) it.SizeBytes = it.ComputeSizeBytes();
            AfterWrite();
            return result;
        }

        bool StoredRowIsRich(long id, SqliteTransaction tx)
        {
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"SELECT EXISTS(
  SELECT 1 FROM item_bodies WHERE item_id = $id AND (
    (html IS NOT NULL AND html <> '') OR (rtf IS NOT NULL AND rtf <> '')))";
                cmd.Parameters.AddWithValue("$id", id);
                if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) return true;
            }
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT fmt FROM item_formats WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (!r.IsDBNull(0) && !IsPlainFormatName(r.GetString(0))) return true;
            }
            return false;
        }

        public bool TryDedupeMoveToTop(ClipboardItem it, bool keepStoredBody = false, (string image, string text)? hashes = null) =>
            DedupeMoveToTop(it, keepStoredBody, hashes) != DedupeResult.Miss;

        static bool IsPlainFormatName(string fmt)
        {
            if (fmt == null) return false;
            var name = fmt.Trim();
            return name.Equals("Text", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UnicodeText", StringComparison.OrdinalIgnoreCase)
                || name.Equals("OemText", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Locale", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsPlainOnlyText(ClipboardItem it) =>
            it.Kind == "text" && string.IsNullOrEmpty(it.Html) && string.IsNullOrEmpty(it.Rtf)
            && (it.Formats == null || it.Formats.TrueForAll(f => IsPlainFormatName(f.fmt)));

        static long ScalarLong(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }
}
