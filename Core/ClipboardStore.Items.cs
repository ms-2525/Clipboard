using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Clip.Core
{
    public sealed partial class ClipboardStore
    {
        /// <summary>Row only. Use <see cref="InsertWithFormats"/> so the row and its format blobs commit together.</summary>
        public void Insert(ClipboardItem it)
        {
            var (ih, th) = Hashes(it); // SHA-256 of a multi-MB body stays outside the lock
            lock (_gate)
            {
                using var tx = _conn.BeginTransaction();
                InsertRow(it, tx, ih, th);
                tx.Commit();
            }
            AfterWrite();
        }

        /// <summary>The capture write path: item row + all format blobs in ONE transaction (A2-07).</summary>
        public void InsertWithFormats(ClipboardItem it)
        {
            var (ih, th) = Hashes(it);
            lock (_gate)
            {
                using var tx = _conn.BeginTransaction();
                InsertRow(it, tx, ih, th);
                InsertFormatsCore(it.Id, it.Formats, tx);
                tx.Commit();
            }
            AfterWrite();
        }

        void InsertRow(ClipboardItem it, SqliteTransaction tx, string imageHash, string textHash)
        {
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            // The preview is cut by SQLite itself with the same substr() the list index covers, so the stored
            // preview is byte-identical to what the old Query used to cut per read. Bodies go to item_bodies
            // in the same transaction; FTS and the cascade trigger fire from there.
            cmd.CommandText = @"
INSERT INTO items (kind, preview, text_len, thumb, uris, app_name, window_title, captured_at, size_bytes, image_hash, text_hash, sort_seq)
VALUES ($kind, substr($text,1,1200), COALESCE(length($text),0), $thumb, $uris, $app, $title, $at, $size, $hash, $thash,
  (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items))";
            cmd.Parameters.AddWithValue("$kind", it.Kind);
            cmd.Parameters.AddWithValue("$text", (object)it.Text ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$thumb", (object)it.Thumb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$uris", (object)it.Uris ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$app", (object)it.AppName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", (object)it.WindowTitle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", it.CapturedAt);
            cmd.Parameters.AddWithValue("$size", it.SizeBytes);
            cmd.Parameters.AddWithValue("$hash", (object)imageHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$thash", (object)textHash ?? DBNull.Value);
            cmd.ExecuteNonQuery();

            using var id = _conn.CreateCommand();
            id.Transaction = tx;
            id.CommandText = "SELECT last_insert_rowid()";
            it.Id = (long)id.ExecuteScalar();

            InsertBody(it, tx);
        }

        /// <summary>One body row per item row, same transaction: a body never exists without its item.</summary>
        void InsertBody(ClipboardItem it, SqliteTransaction tx)
        {
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO item_bodies (item_id, text, html, rtf, image) VALUES ($id, $text, $html, $rtf, $image)";
            cmd.Parameters.AddWithValue("$id", it.Id);
            cmd.Parameters.AddWithValue("$text", (object)it.Text ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$html", NullIfEmpty(it.Html));
            cmd.Parameters.AddWithValue("$rtf", NullIfEmpty(it.Rtf));
            cmd.Parameters.AddWithValue("$image", (object)it.Image ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Undo primitive for a deleted row: same id, tab, formats and captured_at, re-inserted in one transaction.
        /// No dedupe (an explicit user action) and no eviction — the cap re-applies on the next capture. A
        /// restored clip takes the next sort_seq, so undo brings it back at the top where the user is looking.
        /// The retired `pinned` flag is not restored; tab_id carries the pin state.
        /// </summary>
        public long Restore(ClipboardItem it)
        {
            var (ih, th) = Hashes(it);
            lock (_gate)
            {
                return RestoreLocked(it, ih, th);
            }
        }

        long RestoreLocked(ClipboardItem it, string imageHash, string textHash)
        {
            // The tab may have been deleted after the row was removed. A restored row pointing at a tab that
            // no longer exists is in no list at all (AUDIT P1), so it lands in main history where it is visible.
            if (it.TabId.HasValue && !TabExists(it.TabId.Value)) it.TabId = null;

            using var tx = _conn.BeginTransaction();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO items (id, kind, preview, text_len, thumb, uris, app_name, window_title, captured_at, size_bytes, tab_id, image_hash, text_hash, sort_seq)
VALUES ($id, $kind, substr($text,1,1200), COALESCE(length($text),0), $thumb, $uris, $app, $title, $at, $size, $tab, $hash, $thash,
  (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items))";
                cmd.Parameters.AddWithValue("$id", it.Id);
                cmd.Parameters.AddWithValue("$kind", it.Kind);
                cmd.Parameters.AddWithValue("$text", (object)it.Text ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$thumb", (object)it.Thumb ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$uris", (object)it.Uris ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$app", (object)it.AppName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$title", (object)it.WindowTitle ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$at", it.CapturedAt);
                cmd.Parameters.AddWithValue("$size", it.SizeBytes);
                cmd.Parameters.AddWithValue("$tab", (object)it.TabId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$hash", (object)imageHash ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$thash", (object)textHash ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            InsertBody(it, tx);
            InsertFormatsCore(it.Id, it.Formats, tx);
            tx.Commit();
            return it.Id;
        }

        /// <summary>
        /// F2 editor: rewrites an item's body in ONE transaction (A2-22). The stored time is bumped for the
        /// display/grouping stamp; list position follows sort_seq (<see cref="Query"/>), so an edited clip keeps
        /// its place. Refuses (false, nothing written) when the item only carries a list preview: its Text is then
        /// the first <see cref="PreviewChars"/> code points, and saving it would destroy the stored body (AUDIT P0).
        /// </summary>
        public bool Update(ClipboardItem it)
        {
            if (it.IsTruncated) return false;
            var now = ClipboardItem.Stamp();
            string thash = TextHash(it); // the dedupe key follows the edited body, or a stale hash would swallow a copy
            lock (_gate)
            {
                using var tx = _conn.BeginTransaction();
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                // The old format blobs no longer match the edited body, so drop them rather than paste stale content.
                // A files row becomes text: FileDrop is gone, so the row must stop claiming file paste.
                cmd.CommandText = @"
UPDATE item_bodies SET text = $text, html = $html, rtf = $rtf WHERE item_id = $id;
UPDATE items SET preview = substr($text,1,1200), text_len = COALESCE(length($text),0), kind = $kind, text_hash = $thash, captured_at = $at WHERE id = $id;
DELETE FROM item_formats WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$text", (object)it.Text ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$html", NullIfEmpty(it.Html));
                cmd.Parameters.AddWithValue("$rtf", NullIfEmpty(it.Rtf));
                cmd.Parameters.AddWithValue("$kind", (object)it.Kind ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$thash", (object)thash ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$at", now);
                cmd.Parameters.AddWithValue("$id", it.Id);
                // Zero rows: the clip was evicted or deleted while the editor was open; never report a save that did not happen.
                if (cmd.ExecuteNonQuery() == 0) return false;
                tx.Commit();
            }
            it.CapturedAt = now;
            it.TextLength = 0; // this object now carries the whole body it just wrote
            return true;
        }

        /// <summary>
        /// Saves the words on an image clip (a corrected read, or a re-read the user then saved).
        /// Only an image row is touched. The picture, kind, formats and captured time stay, so paste
        /// still pastes the image. Any stored HTML is cleared: the editor was loading that instead of
        /// these words, so a save looked like it had not stuck.
        /// </summary>
        public bool OverwriteOcrText(long id, string text)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(text)) return false;
                using var tx = _conn.BeginTransaction();
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"UPDATE item_bodies SET text = $text, html = NULL, rtf = NULL WHERE item_id = $id AND
  EXISTS (SELECT 1 FROM items WHERE id = $id AND kind = 'image')";
                cmd.Parameters.AddWithValue("$text", text);
                cmd.Parameters.AddWithValue("$id", id);
                if (cmd.ExecuteNonQuery() != 1) return false;
                using var meta = _conn.CreateCommand();
                meta.Transaction = tx;
                meta.CommandText = "UPDATE items SET preview = substr($text,1,1200), text_len = COALESCE(length($text),0) WHERE id = $id";
                meta.Parameters.AddWithValue("$text", text);
                meta.Parameters.AddWithValue("$id", id);
                meta.ExecuteNonQuery();
                tx.Commit(); // the FTS trigger re-indexes from the bodies row in the same commit
                return true;
            }
        }
        /// <summary>
        /// The OCR write path: the recognised text becomes an image row's body so search finds the picture.
        /// Deliberately not <see cref="Update"/> — that guard exists to stop a <see cref="PreviewChars"/>-char
        /// PREVIEW from replacing a body, while OCR text is the whole recognised body and must not bump
        /// captured_at or drop the image's format blobs. Only an image row is touched, so a late result can
        /// never overwrite a text clip. Reads derive <see cref="ClipboardItem.TextLength"/> from length(text),
        /// so the row reports the full recognised length, never the preview.
        /// Writes only while the image has no text: once the user edits the row, it is theirs, and a later
        /// OCR pass (a re-copy of the same image enqueues one) must not replace it.
        /// </summary>
        public bool SetOcrText(long id, string text)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(text)) return false;
                using var tx = _conn.BeginTransaction();
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"UPDATE item_bodies SET text = $text WHERE item_id = $id AND text IS NULL AND
  EXISTS (SELECT 1 FROM items WHERE id = $id AND kind = 'image')";
                cmd.Parameters.AddWithValue("$text", text);
                cmd.Parameters.AddWithValue("$id", id);
                if (cmd.ExecuteNonQuery() != 1) return false;
                using var meta = _conn.CreateCommand();
                meta.Transaction = tx;
                meta.CommandText = "UPDATE items SET preview = substr($text,1,1200), text_len = COALESCE(length($text),0) WHERE id = $id";
                meta.Parameters.AddWithValue("$text", text);
                meta.Parameters.AddWithValue("$id", id);
                meta.ExecuteNonQuery();
                tx.Commit(); // the FTS trigger indexes the recognised words in the same commit
                return true;
            }
        }

        public List<ClipboardItem> GetRecent(int max) => GetRecent(max, null);

        /// <summary>
        /// How many characters of a body a list row carries. The page's row preview draws far fewer,
        /// so anything past this is never shown. Keep the literal in sync with
        /// ix_list in <see cref="CreateSchema"/>: SQLite only uses an expression index for an identical expression.
        /// </summary>
        public const int PreviewChars = 1200;

        /// <summary>
        /// Clipboard/Images view = main history only (tab_id IS NULL). kind null = all rows, "text", "image" or "files".
        /// Returns list metadata plus a <see cref="PreviewChars"/>-char preview of the body — never the image,
        /// html, rtf or thumb blobs. Ask <see cref="GetRich"/>, <see cref="GetText"/> or <see cref="GetThumb"/>
        /// for one row (a Word table's CF_HTML is 50-200 KB, and a 10 k-row history would load gigabytes).
        /// Newest first means highest sort_seq, never the wall-clock string: a DST fall-back made a new clip sort
        /// below older ones, and id alone left a re-copied clip in place (AUDIT P1).
        /// The preview and length are stored columns (cut by the same substr() at write time), so the list is one
        /// covering-index scan that never touches a body row.
        /// </summary>
        public List<ClipboardItem> GetRecent(int max, string kind)
        {
            lock (_gate) return Query(_conn, max, kind, null);
        }

        /// <summary>
        /// Row limit that shows the WHOLE main history: <see cref="EnforceCap"/> keeps up to
        /// <paramref name="perKindCap"/> text-kind clips AND as many images, so the list can hold twice the cap.
        /// </summary>
        public static int MainHistoryLimit(int perKindCap) => checked(Math.Max(1, perKindCap) * 2);

        /// <summary>Container view (Pinned or a custom tab), newest first, same shape as GetRecent. max -1 = no limit.</summary>
        public List<ClipboardItem> GetTabItems(int max, long tabId)
        {
            lock (_gate) return Query(_conn, max, null, tabId);
        }

        /// <summary>
        /// Same rows and order as <see cref="GetRecent(int)"/>, read through a caller-owned connection. The bridge's
        /// reader thread opens one of these per request so ClipboardStore's own connection stays on the UI thread.
        /// </summary>
        internal static List<ClipboardItem> ReadRecent(SqliteConnection conn, int max) => Query(conn, max, null, null);

        /// <summary>Same rows and order as <see cref="GetTabItems"/>, on a caller-owned connection.</summary>
        internal static List<ClipboardItem> ReadTabItems(SqliteConnection conn, int max, long tabId) =>
            Query(conn, max, null, tabId);

        static List<ClipboardItem> Query(SqliteConnection conn, int max, string kind, long? tabId)
        {
            var list = new List<ClipboardItem>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT id, kind, preview, text_len, uris, app_name, window_title, captured_at, tab_id, size_bytes
FROM items WHERE " + (tabId.HasValue ? "tab_id = $tab" : "tab_id IS NULL")
                + (kind == null ? "" : " AND kind = $kind") + @"
ORDER BY sort_seq DESC, id DESC LIMIT $m";
            if (tabId.HasValue) cmd.Parameters.AddWithValue("$tab", tabId.Value);
            if (kind != null) cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$m", max);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ClipboardItem
                {
                    Id = r.GetInt64(0),
                    Kind = r.IsDBNull(1) ? null : r.GetString(1),
                    Text = r.IsDBNull(2) ? null : r.GetString(2),
                    TextLength = r.IsDBNull(3) ? 0 : r.GetInt64(3),
                    Uris = r.IsDBNull(4) ? null : r.GetString(4),
                    AppName = r.IsDBNull(5) ? null : r.GetString(5),
                    WindowTitle = r.IsDBNull(6) ? null : r.GetString(6),
                    CapturedAt = r.IsDBNull(7) ? null : r.GetString(7),
                    TabId = r.IsDBNull(8) ? (long?)null : r.GetInt64(8),
                    SizeBytes = r.IsDBNull(9) ? 0 : r.GetInt64(9)
                });
            }
            return list;
        }

        /// <summary>The full body for one row — paste, edit, undo and the row tooltip need all of it.</summary>
        public string GetText(long id)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT text FROM item_bodies WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                return r.Read() && !r.IsDBNull(0) ? r.GetString(0) : null;
            }
        }

        /// <summary>Stored length in SQLite code points without loading the body (save-guard + stats).</summary>
        public long GetTextLength(long id)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT text_len FROM items WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                return r.Read() && !r.IsDBNull(0) ? r.GetInt64(0) : 0;
            }
        }

        /// <summary>
        /// Power Query head for one row: the first maxRows lines plus exact totals, without ever
        /// handing the UI the full multi-MB body. Paste/export/Open-in-app still read the full body
        /// via GetText/ReadFullItem, so previewing never truncates data — only the display is capped.
        /// Single-row cost (one read + two O(n) char scans); never called for list pages.
        /// </summary>
        public (string preview, long totalChars, int totalRows, int totalCols, int previewRows) GetItemPreview(long id, int maxRows)
        {
            string full = GetText(id);
            if (full == null) return (null, 0, 0, 0, 0);
            var (rows, cols) = LargeClipPolicy.Shape(full);
            string preview = LargeClipPolicy.TakeTopRows(full, maxRows);
            var (previewRows, _) = LargeClipPolicy.Shape(preview);
            return (preview, full.Length, rows, cols, previewRows);
        }

        /// <summary>One stored 96 px preview — the Images strip decodes only the tiles on screen.</summary>
        public byte[] GetThumb(long id)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT thumb FROM items WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                return r.Read() && !r.IsDBNull(0) ? (byte[])r.GetValue(0) : null;
            }
        }

        /// <summary>Tab-strip counts without loading a single row (ix_kind is index-only).</summary>
        public (int clips, int images) Counts()
        {
            lock (_gate) return ReadCounts(_conn);
        }

        /// <summary>Counts on a caller-owned connection (the bridge reader), never waiting on the writer lock.</summary>
        internal static (int clips, int images) ReadCounts(SqliteConnection conn)
        {
            int clips = 0, images = 0;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT kind, COUNT(*) FROM items WHERE tab_id IS NULL GROUP BY kind";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string kind = r.IsDBNull(0) ? null : r.GetString(0);
                int n = r.GetInt32(1);
                if (kind == "image") images += n;
                else clips += n;
            }
            return (clips, images);
        }

        /// <summary>
        /// Per term, the ids of rows whose FULL body carries it: the half a list row's
        /// <see cref="PreviewChars"/> preview cannot answer (a word at character 3,000 is invisible in the
        /// preview). Only a truncated body is scanned, with the same C# comparison as
        /// <see cref="SearchService.Filter"/> (registered below as the <c>clip_search_match</c> SQL function),
        /// so the caller adds these ids to its own in-memory match without reading long bodies into memory.
        /// </summary>
        internal static List<HashSet<long>> ReadTailMatches(SqliteConnection conn, List<string> terms,
            int max, long? tabId, bool prefilter = true)
        {
            var sets = new List<HashSet<long>>(terms.Count);
            EnsureExactMatch(conn);
            foreach (string term in terms)
            {
                var ids = new HashSet<long>();
                // Symbol terms (emails, paths, URLs) scan only bodies the word index says can hold them:
                // a full scan pushes every long body (hundreds of MB at stress scale) through the callback.
                // A word term the index returned empty for cannot be prefiltered: its own letters may sit mid-token.
                string pre = prefilter ? ClipSearch.ToFtsPrefilter(term) : null;
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT b.item_id FROM item_bodies b JOIN items i ON i.id = b.item_id WHERE " + (tabId.HasValue ? "i.tab_id = $tab" : "i.tab_id IS NULL") + @"
  AND length(b.text) > $preview" + (pre != null ? " AND b.item_id IN (SELECT rowid FROM items_fts WHERE items_fts MATCH $pre)" : "") + @"
  AND clip_search_match(b.text, $q) = 1
ORDER BY i.sort_seq DESC, i.id DESC LIMIT $m";
                if (pre != null) cmd.Parameters.AddWithValue("$pre", pre);
                if (tabId.HasValue) cmd.Parameters.AddWithValue("$tab", tabId.Value);
                cmd.Parameters.AddWithValue("$preview", PreviewChars);
                cmd.Parameters.AddWithValue("$q", term);
                cmd.Parameters.AddWithValue("$m", max);
                using var r = cmd.ExecuteReader();
                while (r.Read()) ids.Add(r.GetInt64(0));
                sets.Add(ids);
            }
            return sets;
        }

        /// <summary>Registers SearchService's exact predicate once per connection; CreateFunction rejects duplicates.</summary>
        static readonly ConditionalWeakTable<SqliteConnection, object> _exactMatchRegistered = new();

        static void EnsureExactMatch(SqliteConnection conn) =>
            _exactMatchRegistered.GetValue(conn, _ =>
            {
                conn.CreateFunction("clip_search_match", (string value, string q) =>
                    SearchService.Matches(value, q) ? 1L : 0L);
                return new object();
            });

        /// <summary>Empty rich bodies store as NULL: ReadMeta's typeof() counts '' as present (pending small bug).</summary>
        static object NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? DBNull.Value : (object)s;

        /// <summary>
        /// FTS fast path for <see cref="ReadTailMatches"/> (pending item #3 in the perf handoff): one index
        /// lookup per term instead of a full-body scan per term (~0.5 s at stress scale). Each set holds the
        /// ids whose FULL body carries the term; the caller reuses the same preview/tag/order logic, so
        /// answers are unchanged. Terms the index cannot express (symbols, e.g. "C:") and databases without
        /// the table fall back to the exact scan for those terms only. Tab scope is enforced in SQL via the
        /// join, so a bounded LIMIT can never cut an in-tab hit.
        /// A multi-word FTS phrase can match across punctuation ("foo-bar" for "foo bar"), so phrase hits
        /// are verified against SearchService's exact rule. A term with no index hit may still be a mid-word
        /// substring ("udget" in "budget"), so it gets one unfiltered exact scan of the long bodies.
        /// shortcut: mid-word matching runs only when the index returned zero hits, so a whole-word hit on
        /// another row still misses rows containing that term only mid-token; add trigram for full infix search.
        /// </summary>
        internal static List<HashSet<long>> ReadFtsMatches(SqliteConnection conn, List<string> terms,
            int max, long? tabId)
        {
            var sets = new List<HashSet<long>>(terms.Count);
            for (int i = 0; i < terms.Count; i++) sets.Add(null);
            var missing = new List<int>();
            var midWord = new List<int>();
            bool ftsUnavailable;
            using (var probe = conn.CreateCommand())
            {
                probe.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'items_fts'";
                ftsUnavailable = probe.ExecuteScalar() == null;
            }
            string scope = tabId.HasValue ? "items.tab_id = $tab" : "items.tab_id IS NULL";
            for (int i = 0; i < terms.Count; i++)
            {
                if (ftsUnavailable) { missing.Add(i); continue; } // old database: exact scan, no MATCH
                string match = ClipSearch.ToFtsTerm(terms[i]);
                if (match == null) { missing.Add(i); continue; } // symbols: the exact scan below
                bool phrase = match.Contains(' ');
                try
                {
                    var ids = new HashSet<long>();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
SELECT fts.rowid FROM items_fts AS fts JOIN items ON items.id = fts.rowid" +
                        (phrase ? " JOIN item_bodies b ON b.item_id = fts.rowid" : "") + @"
WHERE items_fts MATCH $q AND " + scope +
                        (phrase ? " AND clip_search_match(b.text, $t) = 1" : "") + @"
ORDER BY items.sort_seq DESC, items.id DESC LIMIT $m";
                    cmd.Parameters.AddWithValue("$q", match);
                    if (phrase) { EnsureExactMatch(conn); cmd.Parameters.AddWithValue("$t", terms[i]); }
                    if (tabId.HasValue) cmd.Parameters.AddWithValue("$tab", tabId.Value);
                    cmd.Parameters.AddWithValue("$m", max);
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) ids.Add(r.GetInt64(0));
                    sets[i] = ids;
                    if (ids.Count == 0) midWord.Add(i);
                }
                catch (SqliteException)
                {
                    ftsUnavailable = true;
                    missing.Add(i); // no FTS table on an old database, or a term the index rejects
                }
            }
            if (missing.Count > 0)
            {
                var words = new List<string>(missing.Count);
                foreach (int i in missing) words.Add(terms[i]);
                // A missing FTS table also breaks the prefilter's MATCH: scan the bodies directly instead.
                var scanned = ReadTailMatches(conn, words, max, tabId, prefilter: !ftsUnavailable);
                for (int k = 0; k < missing.Count; k++) sets[missing[k]] = scanned[k];
            }
            if (midWord.Count > 0)
            {
                var words = new List<string>(midWord.Count);
                foreach (int i in midWord) words.Add(terms[i]);
                var scanned = ReadTailMatches(conn, words, max, tabId, prefilter: false);
                for (int k = 0; k < midWord.Count; k++) sets[midWord[k]] = scanned[k];
            }
            return sets;
        }

        /// <summary>Rich bodies for one row, loaded when the card or the paste path actually needs them.</summary>
        public ClipboardItem GetRich(long id)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT html, rtf FROM item_bodies WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                return new ClipboardItem
                {
                    Id = id,
                    Html = r.IsDBNull(0) ? null : r.GetString(0),
                    Rtf = r.IsDBNull(1) ? null : r.GetString(1)
                };
            }
        }

        /// <summary>Full PNG for one item, for Images-tab paste-back.</summary>
        public ClipboardItem GetImage(long id)
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT i.kind, b.image, i.tab_id FROM items i LEFT JOIN item_bodies b ON b.item_id = i.id WHERE i.id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                return new ClipboardItem
                {
                    Id = id,
                    Kind = r.IsDBNull(0) ? null : r.GetString(0),
                    Image = r.IsDBNull(1) ? null : (byte[])r.GetValue(1),
                    TabId = r.IsDBNull(2) ? (long?)null : r.GetInt64(2)
                };
            }
        }

        void InsertFormatsCore(long itemId, List<(string fmt, byte[] bytes)> formats, SqliteTransaction tx)
        {
            if (formats == null || formats.Count == 0) return;
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO item_formats (item_id, fmt, data) VALUES ($item, $fmt, $data)";
            var pItem = cmd.Parameters.Add("$item", SqliteType.Integer);
            var pFmt = cmd.Parameters.Add("$fmt", SqliteType.Text);
            var pData = cmd.Parameters.Add("$data", SqliteType.Blob);
            pItem.Value = itemId;
            foreach (var (fmt, bytes) in formats)
            {
                if (string.IsNullOrEmpty(fmt) || bytes == null) continue;
                pFmt.Value = fmt;
                pData.Value = bytes;
                cmd.ExecuteNonQuery();
            }
        }

        public List<(string fmt, byte[] bytes)> GetFormats(long itemId)
        {
            lock (_gate)
            {
                var list = new List<(string fmt, byte[] bytes)>();
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT fmt, data FROM item_formats WHERE item_id = $item ORDER BY id";
                cmd.Parameters.AddWithValue("$item", itemId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    list.Add((r.GetString(0), (byte[])r.GetValue(1)));
                return list;
            }
        }

        /// <summary>
        /// Reusing a clip (copy/paste from history) makes it the newest: next sort_seq + fresh stamp,
        /// so it returns to the top of every list like a re-copied clip. Returns the new stamp, or null
        /// when the row is gone.
        /// </summary>
        public string Touch(long id)
        {
            lock (_gate)
            {
                var now = ClipboardItem.Stamp();
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = @"
    UPDATE items SET sort_seq = (SELECT COALESCE(MAX(sort_seq),0)+1 FROM items), captured_at = $at WHERE id = $id";
                cmd.Parameters.AddWithValue("$at", now);
                cmd.Parameters.AddWithValue("$id", id);
                bool moved = cmd.ExecuteNonQuery() == 1;
                if (moved) AfterWrite();
                return moved ? now : null;
            }
        }
    }
}
