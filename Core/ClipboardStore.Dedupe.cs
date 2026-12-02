using System;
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
        /// write that changes a body (insert, restore, <see cref="Update"/>) keeps it in step.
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
                if (!keepStoredBody)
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
                }
                tx.Commit();
                it.Id = id;
                AfterWrite();
                return true;
            }
        }

        static bool IsPlainOnlyText(ClipboardItem it) =>
            it.Kind == "text" && string.IsNullOrEmpty(it.Html) && string.IsNullOrEmpty(it.Rtf)
            && (it.Formats == null || it.Formats.TrueForAll(f => f.fmt is "Text" or "UnicodeText" or "OemText" or "Locale"));

        static long ScalarLong(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }
}
