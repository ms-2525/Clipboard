using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Data.Sqlite;
using Clip.Core;

namespace Clip.Host
{
    internal sealed partial class ClipHost
    {
        // ---- single-row background reads ----------------------------------------------------

        /// <summary>
        /// One-row reads for getItem/getThumb/getImage/getItemPreview, on the read thread with their own
        /// read-only connection. These used to run on the UI thread (blob load + base64 on every Images-tile
        /// scroll), hitching input; now only the finished string posts back.
        /// </summary>
        internal static string ReadTextAt(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT text FROM item_bodies WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() as string;
        }

        internal static (string html, string rtf) ReadRichAt(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT html, rtf FROM item_bodies WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read()
                ? (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1))
                : (null, null);
        }

        /// <summary>One cached picture per id, at most about 24 MB; the list asks for the same rows again on every tab switch.</summary>
        static readonly Dictionary<long, byte[]> PreviewCache = new Dictionary<long, byte[]>();
        static readonly Queue<long> PreviewOrder = new Queue<long>();
        static long _previewBytes;
        const long PreviewCacheBytes = 24L * 1024 * 1024;

        /// <summary>
        /// A <see cref="PreviewPx"/>-px copy of a stored image for list rows (stored thumbs are 96 px, too small for
        /// a 260 px row). Decodes once on the reader thread; the full PNG only leaves the database for getImage.
        /// </summary>
        internal static byte[] ReadImagePreviewAt(string dbPath, long id)
        {
            lock (PreviewCache)
                if (PreviewCache.TryGetValue(id, out var hit)) return hit;
            var (_, image) = ReadImageAt(dbPath, id);
            if (image == null) return null;
            byte[] preview = ImagePreview.Make(image, PreviewPx) ?? ReadThumbAt(dbPath, id);
            if (preview == null) return null;
            lock (PreviewCache)
            {
                if (PreviewCache.ContainsKey(id)) return preview;
                PreviewCache[id] = preview;
                PreviewOrder.Enqueue(id);
                _previewBytes += preview.Length;
                while (_previewBytes > PreviewCacheBytes && PreviewOrder.Count > 1)
                {
                    long old = PreviewOrder.Dequeue();
                    if (PreviewCache.Remove(old, out var gone)) _previewBytes -= gone.Length;
                }
            }
            return preview;
        }

        /// <summary>Long side of a list preview; 2x the row's 260 px so a 150% display stays sharp.</summary>
        const int PreviewPx = 520;

        internal static byte[] ReadThumbAt(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT thumb FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() && !r.IsDBNull(0) ? (byte[])r.GetValue(0) : null;
        }

        /// <summary>One getItem row: existence, body text/rich and format metadata on ONE read connection.</summary>
        internal sealed class BodyAt
        {
            public string Text;
            public string Html;
            public string Rtf;
            public Dictionary<long, ItemMeta> Meta;
        }

        /// <summary>Null when the row does not exist. Image bytes are not read: only existence of the row is needed here.</summary>
        internal static BodyAt ReadBodyAt(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            BodyAt body = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT b.text, b.html, b.rtf FROM items i LEFT JOIN item_bodies b ON b.item_id = i.id WHERE i.id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    body = new BodyAt
                    {
                        Text = r.IsDBNull(0) ? null : r.GetString(0),
                        Html = r.IsDBNull(1) ? null : r.GetString(1),
                        Rtf = r.IsDBNull(2) ? null : r.GetString(2)
                    };
                }
            }
            if (body == null) return null;
            body.Meta = ReadMeta(conn, new List<long> { id });
            return body;
        }

        internal static (string kind, byte[] image) ReadImageAt(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT i.kind, b.image FROM items i LEFT JOIN item_bodies b ON b.item_id = i.id WHERE i.id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read()
                ? (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : (byte[])r.GetValue(1))
                : (null, null);
        }

        // ---- list metadata --------------------------------------------------------------------

        internal sealed class ItemMeta
        {
            public bool HasHtml;
            public bool HasRtf;
            public List<string> Formats;
        }

        /// <summary>
        /// SQLite allows 32 766 bound variables per statement, so ids are asked for in chunks; 500 measured
        /// 47.5 ms for 10 000 ids against 206 ms in one statement, and never trips the limit.
        /// </summary>
        const int MetaChunk = 500;

        static bool _metaFailureLogged;

        /// <summary>
        /// Format names and presences without Core changes or payload blobs. typeof() is answered from the row
        /// header, so a page never reads an html/rtf body (a comparison with '' or IS NOT NULL does, and 1000 Excel
        /// tables meant hundreds of MB per page). Bodies live in item_bodies now; the LEFT JOIN reads only that
        /// row's header, never its blobs. An empty-string body would count as present; capture stores null
        /// for a missing format. A failed chunk logs once and returns
        /// the rows already loaded: one bad chunk must not erase every badge on the page (AUDIT).
        /// </summary>
        internal static Dictionary<long, ItemMeta> ReadMeta(SqliteConnection conn, List<long> ids)
        {
            var map = new Dictionary<long, ItemMeta>();
            for (int start = 0; start < ids.Count; start += MetaChunk)
            {
                try
                {
                    using var cmd = conn.CreateCommand();
                    var names = new List<string>(Math.Min(MetaChunk, ids.Count - start));
                    for (int i = start; i < ids.Count && i < start + MetaChunk; i++)
                    {
                        names.Add("$p" + i);
                        cmd.Parameters.AddWithValue(names[names.Count - 1], ids[i]);
                    }
                    cmd.CommandText = $@"
SELECT i.id,
       CASE WHEN typeof(b.html) = 'text' THEN 1 ELSE 0 END,
       CASE WHEN typeof(b.rtf) = 'text' THEN 1 ELSE 0 END,
       (SELECT group_concat(f.fmt, char(31)) FROM item_formats f WHERE f.item_id = i.id)
FROM items i LEFT JOIN item_bodies b ON b.item_id = i.id WHERE i.id IN ({string.Join(",", names)})";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        map[r.GetInt64(0)] = new ItemMeta
                        {
                            HasHtml = r.GetInt32(1) != 0,
                            HasRtf = r.GetInt32(2) != 0,
                            Formats = r.IsDBNull(3)
                                ? new List<string>()
                                : r.GetString(3).Split('\u001f', StringSplitOptions.RemoveEmptyEntries).ToList()
                        };
                    }
                }
                catch (Exception ex)
                {
                    if (!_metaFailureLogged)
                    {
                        _metaFailureLogged = true;
                        Trace.WriteLine("Clip: item metadata failed; badges are partial for this reply. " + ex.Message);
                    }
                    return map;
                }
            }
            return map;
        }

        /// <summary>
        /// Metadata for the single-row getItem call, on a connection that is opened and closed inside the call.
        /// A persistent read-only handle would block ClipboardStore's recovery rename on Windows (File.Move fails
        /// while SQLite holds the file), and would then point at the renamed file. With no handle held between
        /// calls, the next call always opens whatever file is current (AUDIT P1).
        /// </summary>
        internal static Dictionary<long, ItemMeta> ReadMetaAt(string dbPath, List<long> ids)
        {
            try
            {
                using var conn = OpenRead(dbPath);
                return ReadMeta(conn, ids);
            }
            catch (Exception)
            {
                return new Dictionary<long, ItemMeta>(); // badges are cosmetic; getItem still returns the body
            }
        }
    }
}
