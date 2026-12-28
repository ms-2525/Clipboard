using System;
using System.Collections.Generic;
using System.Linq;
using Clip.Core;
using Microsoft.Data.Sqlite;

namespace Clip.Host
{
    /// <summary>
    /// Read queries; protocol/dispatch lives in ClipHost.cs. Everything that can load a
    /// list runs on <see cref="ReadQueue"/> with its own read-only connection, so ClipboardStore's connection
    /// never leaves the UI thread.
    /// </summary>
    internal sealed partial class ClipHost
    {
        // ---- background reads -----------------------------------------------------------------

        /// <summary>
        /// Read-only and unpooled: WAL lets it run beside the store's writer, and a fresh handle can never point
        /// at a file that a corruption recovery has renamed aside.
        /// </summary>
        internal static SqliteConnection OpenRead(string dbPath)
        {
            var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            conn.Open();
            // A fresh handle starts with a 2 MB page cache and no memory mapping, so the first
            // list read after a cold start re-reads every index page from disk. Both settings are
            // per-connection (no file-state change, nothing for the writer to disagree with) and a
            // read-only handle can never dirty the mapping.
            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA cache_size=-32000; PRAGMA mmap_size=268435456;";
                pragma.ExecuteNonQuery();
            }
            return conn;
        }

        /// <summary>Rows one reply may carry; a longer list is read as consecutive offset pages (host.ts loops).</summary>
        internal const int PageMax = 1000;

        /// <summary>
        /// Rows + badges + tags for one page. Main history is the newest MainHistoryLimit(MaxItems) rows, the same scope
        /// <see cref="ReadSearch"/> searches; a tab is exempt from the cap and pages all of its items.
        /// </summary>
        internal static PageResult ReadPage(string dbPath, long pinnedTabId, int maxItems, long? tabId,
            int offset, int limit, string query, int total)
        {
            offset = Math.Max(0, offset);
            limit = Math.Clamp(limit, 1, PageMax);
            int cap = ClipboardStore.MainHistoryLimit(maxItems);

            using var conn = OpenRead(dbPath);
            if (total < 0)
            {
                // Counted on the same read connection: the writer lock is never taken for a list read.
                if (tabId.HasValue)
                {
                    using var count = conn.CreateCommand();
                    count.CommandText = "SELECT COUNT(*) FROM items WHERE tab_id = $tab";
                    count.Parameters.AddWithValue("$tab", tabId.Value);
                    total = Convert.ToInt32(count.ExecuteScalar());
                }
                else
                {
                    var (clips, images) = ClipboardStore.ReadCounts(conn);
                    total = Math.Min(clips + images, cap);
                }
            }
            List<ClipboardItem> rows;
            if (!string.IsNullOrWhiteSpace(query))
            {
                var all = tabId.HasValue
                    ? ClipboardStore.ReadTabItems(conn, -1, tabId.Value)
                    : ClipboardStore.ReadRecent(conn, cap);
                var hits = SearchService.Filter(all, query);
                total = hits.Count;
                rows = hits.Skip(offset).Take(limit).ToList();
            }
            else
            {
                int take = tabId.HasValue ? offset + limit : Math.Min(offset + limit, cap);
                var all = tabId.HasValue
                    ? ClipboardStore.ReadTabItems(conn, take, tabId.Value)
                    : ClipboardStore.ReadRecent(conn, take);
                rows = all.Skip(offset).Take(limit).ToList();
            }

            return new PageResult { Total = total, Items = Dtos(conn, pinnedTabId, rows) };
        }

        /// <summary>The tag search on the reader thread; the reply is the same rows, order and unknownTags as before.</summary>
        internal static SearchResult ReadSearch(string dbPath, long pinnedTabId, int maxItems, long? tabId,
            int offset, int limit, string query)
        {
            offset = Math.Max(0, offset);
            limit = Math.Clamp(limit, 1, PageMax);

            var q = ClipSearch.Parse(query);
            using var conn = OpenRead(dbPath);
            // Tabs are exempt from the history cap, so a container searches all of its items.
            var all = tabId.HasValue
                ? ClipboardStore.ReadTabItems(conn, -1, tabId.Value)
                : ClipboardStore.ReadRecent(conn, ClipboardStore.MainHistoryLimit(maxItems));

            bool byTag = q.Include.Length > 0 || q.Exclude.Length > 0;
            // A row is an "image" tag only by kind; the tag:image view needs no formats read or text pass for
            // the hundreds of image rows, and formats for the returned page are read below like any word search.
            var terms = TextTerms(q);
            bool imageTagOnly = byTag && terms.Count == 0 && q.Exclude.Length == 0 && q.Terms.Length == 0 &&
                Array.TrueForAll(q.Include, tag => tag == "image");
            var meta = byTag && !imageTagOnly ? ReadMeta(conn, all.Select(r => r.Id).ToList()) : null;

            // A row carries only the preview, so a term past it is invisible in memory: the store answers
            // that half with one full-body query per term. Only truncated rows whose preview did not already
            // match need a body read; a database of short clips pays nothing.
            if (terms.Count > 0 && all.Exists(r => r.IsTruncated))
            {
                var candidates = new List<HashSet<long>>(terms.Count);
                foreach (var term in terms)
                {
                    var need = new HashSet<long>();
                    foreach (var row in all)
                        if (row.IsTruncated && !ClipSearch.Matches(row, null, term.Preview)) need.Add(row.Id);
                    candidates.Add(need);
                }
                var ids = ClipboardStore.ReadFtsMatches(conn, terms.ConvertAll(t => t.Text),
                    tabId.HasValue ? -1 : ClipboardStore.MainHistoryLimit(maxItems), tabId, candidates);
                for (int i = 0; i < terms.Count; i++) terms[i].Ids = ids[i];
            }
            // The tag half of the query, with no terms, so it reuses ClipSearch's tag rules alone. Unknown
            // tags stay in q.Terms (they search as text) and in q.UnknownTags for the page's hint.
            var tagQuery = byTag
                ? new ClipSearchQuery(Array.Empty<string>(), q.Include, q.Exclude, Array.Empty<string>())
                : null;

            var hits = new List<ClipboardItem>(Math.Min(all.Count, 64));
            var hitTags = byTag ? new List<string[]>(hits.Capacity) : null;
            foreach (var row in all)
            {
                string[] tags = null;
                if (byTag)
                {
                    if (imageTagOnly)
                    {
                        if (!string.Equals(row.Kind, "image", StringComparison.OrdinalIgnoreCase)) continue;
                        tags = ImageTag;
                    }
                    else
                    {
                        meta.TryGetValue(row.Id, out var info);
                        tags = ClipTags.Classify(row, info?.Formats);
                    }
                }
                if (!TextPasses(row, terms)) continue;
                if (byTag && !imageTagOnly && !ClipSearch.Matches(row, tags, tagQuery)) continue;
                hits.Add(row);
                hitTags?.Add(tags);
            }

            // The reply carries only this page, so a word query pays for tags on those rows alone.
            if ((!byTag || imageTagOnly) && hits.Count > 0)
                meta = ReadMeta(conn, hits.Skip(offset).Take(limit).Select(r => r.Id).ToList());

            var items = new List<ItemDto>(Math.Min(limit, hits.Count));
            meta ??= new Dictionary<long, ItemMeta>();
            for (int i = offset; i < hits.Count && items.Count < limit; i++)
            {
                meta.TryGetValue(hits[i].Id, out var info);
                var tags = byTag ? hitTags[i] : ClipTags.Classify(hits[i], info?.Formats);
                items.Add(ToDto(hits[i], info, tags, pinnedTabId));
            }
            return new SearchResult { Total = hits.Count, Items = items, UnknownTags = q.UnknownTags };
        }

        static readonly string[] ImageTag = { "image" };

        /// <summary>
        /// One text term of the query: the preview check as the same one-term <see cref="ClipSearch"/> query,
        /// the sign, and the store's full-body ids when a truncated row exists.
        /// </summary>
        sealed class TextTerm
        {
            public string Text;
            public bool Negated;
            public ClipSearchQuery Preview;
            public HashSet<long> Ids;
        }

        static List<TextTerm> TextTerms(ClipSearchQuery q)
        {
            var terms = new List<TextTerm>(q.Terms.Length);
            foreach (string term in q.Terms)
            {
                // ClipSearch owns the sign rule ("-1" is an amount, "-foo" an exclusion).
                bool negated = ClipSearch.IsExcluded(term);
                string text = negated ? term.Substring(1) : term;
                terms.Add(new TextTerm
                {
                    Text = text,
                    Negated = negated,
                    Preview = new ClipSearchQuery(new[] { text }, Array.Empty<string>(),
                        Array.Empty<string>(), Array.Empty<string>())
                });
            }
            return terms;
        }

        /// <summary>
        /// The text half of the query, term for term: found = the preview rule or a stored tail hit, and the
        /// sign decides which way it counts. Same answer as ClipSearch.Matches, with the full body behind it.
        /// </summary>
        static bool TextPasses(ClipboardItem row, List<TextTerm> terms)
        {
            foreach (var term in terms)
            {
                bool found = ClipSearch.Matches(row, null, term.Preview) ||
                             (term.Ids != null && term.Ids.Contains(row.Id));
                if (found == term.Negated) return false;
            }
            return true;
        }

        static List<ItemDto> Dtos(SqliteConnection conn, long pinnedTabId, List<ClipboardItem> rows)
        {
            var meta = ReadMeta(conn, rows.Select(r => r.Id).ToList());
            var items = new List<ItemDto>(rows.Count);
            foreach (var row in rows)
            {
                meta.TryGetValue(row.Id, out var info);
                items.Add(ToDto(row, info, ClipTags.Classify(row, info?.Formats), pinnedTabId));
            }
            return items;
        }

        static ItemDto ToDto(ClipboardItem row, ItemMeta info, string[] tags, long pinnedTabId)
        {
            return new ItemDto
            {
                Id = row.Id,
                Kind = row.Kind,
                App = row.AppName,
                Title = row.WindowTitle,
                Time = row.CapturedAt,
                Pinned = row.TabId == pinnedTabId,
                TabId = row.TabId,
                Text = row.Text, // the stored PreviewChars-code-point preview; never re-cut it by Text.Length
                HasImage = row.Kind == "image",
                HasHtml = info?.HasHtml ?? false,
                HasRtf = info?.HasRtf ?? false,
                Formats = info?.Formats ?? new List<string>(),
                Tags = tags,
                Truncated = row.IsTruncated,
                RemainingChars = (int)Math.Min(int.MaxValue, row.RemainingChars),
                SizeBytes = row.SizeBytes
            };
        }

        // ---- DTO ------------------------------------------------------------------------------

        internal sealed class PageResult
        {
            public int Total { get; set; }
            public List<ItemDto> Items { get; set; }
        }

        internal sealed class SearchResult
        {
            public int Total { get; set; }
            public List<ItemDto> Items { get; set; }
            public string[] UnknownTags { get; set; }
        }

        internal sealed class ItemDto
        {
            public long Id { get; set; }
            public string Kind { get; set; }
            public string App { get; set; }
            public string Title { get; set; }
            /// <summary>The stored local timestamp (yyyy-MM-ddTHH:mm:ss.fff), so the page owns formatting.</summary>
            public string Time { get; set; }
            public bool Pinned { get; set; }
            public long? TabId { get; set; }
            public string Text { get; set; }
            public bool HasImage { get; set; }
            public bool HasHtml { get; set; }
            public bool HasRtf { get; set; }
            public List<string> Formats { get; set; }
            public string[] Tags { get; set; }
            /// <summary>True when the body is longer than the preview: the page must load getItem before paste/edit.</summary>
            public bool Truncated { get; set; }
            /// <summary>Stored characters (SQLite code points) past the preview; 0 unless <see cref="Truncated"/>.</summary>
            public int RemainingChars { get; set; }
            /// <summary>Bytes the whole clip occupies (body + formats + image); the Info dialog shows it.</summary>
            public long SizeBytes { get; set; }
        }
    }
}
