using System;
using System.Collections.Generic;
using System.Linq;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Preview-first search against a real SQLite store: the bridge passes only truncated rows whose
    /// preview missed a term as body candidates. Results must stay byte-for-byte the exact substring
    /// semantics of a full-body ClipSearch scan.
    /// </summary>
    public sealed class TailSearchCandidateTests : IDisposable
    {
        readonly TempStore _temp = new();
        string _dbPath => _temp.Path;
        ClipboardStore Store => _temp.Store;

        public void Dispose() => _temp.Dispose();

        static ClipboardItem Text(string body, string app = null, string title = null) => new ClipboardItem
        {
            Kind = "text", Text = body, AppName = app, WindowTitle = title,
            CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = body.Length,
        };

        static string Long(string tail) => new string('x', 1300) + " " + tail;

        SqliteConnection OpenRead()
        {
            var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            conn.Open();
            return conn;
        }

        sealed class SearchTerm
        {
            public string Text;
            public bool Negated;
            public ClipSearchQuery Preview;
            public HashSet<long> Ids;
        }

        /// <summary>Same preview-first pipeline as ClipHost.ReadSearch (text terms only, no tag filters).</summary>
        static List<long> Search(SqliteConnection conn, string query, int maxItems = 1000,
            long? tabId = null, int offset = 0, int limit = 1000)
        {
            var q = ClipSearch.Parse(query);
            int cap = ClipboardStore.MainHistoryLimit(maxItems);
            var all = tabId.HasValue
                ? ClipboardStore.ReadTabItems(conn, -1, tabId.Value)
                : ClipboardStore.ReadRecent(conn, cap);

            var terms = new List<SearchTerm>(q.Terms.Length);
            foreach (string raw in q.Terms)
            {
                bool negated = ClipSearch.IsExcluded(raw);
                string text = negated ? raw.Substring(1) : raw;
                terms.Add(new SearchTerm
                {
                    Text = text,
                    Negated = negated,
                    Preview = new ClipSearchQuery(new[] { text }, Array.Empty<string>(),
                        Array.Empty<string>(), Array.Empty<string>()),
                });
            }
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
                    tabId.HasValue ? -1 : cap, tabId, candidates);
                for (int i = 0; i < terms.Count; i++) terms[i].Ids = ids[i];
            }

            var hits = new List<ClipboardItem>();
            foreach (var row in all)
            {
                bool passes = true;
                foreach (var term in terms)
                {
                    bool found = ClipSearch.Matches(row, null, term.Preview) ||
                                 (term.Ids != null && term.Ids.Contains(row.Id));
                    if (found == term.Negated) { passes = false; break; }
                }
                if (passes) hits.Add(row);
            }
            return Page(hits, offset, limit);
        }

        /// <summary>The full-body reference: every in-scope row carries its whole stored text.</summary>
        static List<long> Reference(SqliteConnection conn, string query, int maxItems = 1000,
            long? tabId = null, int offset = 0, int limit = 1000)
        {
            int cap = ClipboardStore.MainHistoryLimit(maxItems);
            var rows = tabId.HasValue
                ? ClipboardStore.ReadTabItems(conn, -1, tabId.Value)
                : ClipboardStore.ReadRecent(conn, cap);
            var full = new List<ClipboardItem>(rows.Count);
            foreach (var row in rows)
            {
                string body;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT text FROM item_bodies WHERE item_id = $id";
                    cmd.Parameters.AddWithValue("$id", row.Id);
                    body = cmd.ExecuteScalar() as string;
                }
                full.Add(new ClipboardItem
                {
                    Id = row.Id, Kind = row.Kind, Text = body ?? row.Text, TextLength = row.TextLength,
                    Uris = row.Uris, AppName = row.AppName, WindowTitle = row.WindowTitle,
                    CapturedAt = row.CapturedAt, TabId = row.TabId, SizeBytes = row.SizeBytes,
                });
            }
            return Page(SearchService.Filter(full, query), offset, limit);
        }

        static List<long> Page(List<ClipboardItem> hits, int offset, int limit)
        {
            var page = new List<long>();
            for (int i = offset; i < hits.Count && page.Count < limit; i++) page.Add(hits[i].Id);
            return page;
        }

        [Fact]
        public void PreviewOnlyTerm_OnTruncatedRow_StillMatches()
        {
            string body = "previewneedle " + new string('a', 1400);
            var row = Text(body);
            Store.Insert(row);

            using var conn = OpenRead();
            Assert.Equal(new long[] { row.Id }, Search(conn, "previewneedle"));
            Assert.Equal(new long[] { row.Id }, Reference(conn, "previewneedle"));

            var listed = ClipboardStore.ReadRecent(conn, 1000).Single(r => r.Id == row.Id);
            Assert.True(listed.IsTruncated);
            Assert.DoesNotContain("previewneedle", body.Substring(ClipboardStore.PreviewChars));
        }

        [Fact]
        public void TailOnlyWord_MatchesAsPrefix_WholeWord_AndInfix()
        {
            var tail = Text(Long("budget ledger"));
            var infixOnly = Text(Long("no other budget here"));
            var decoy = Text(Long("bud-get elsewhere"));
            Store.Insert(tail);
            Store.Insert(infixOnly);
            Store.Insert(decoy);

            using var conn = OpenRead();
            foreach (string query in new[] { "budg", "udget", "budget" })
            {
                Assert.Equal(new long[] { infixOnly.Id, tail.Id }, Search(conn, query));
                Assert.Equal(new long[] { infixOnly.Id, tail.Id }, Reference(conn, query));
            }
            Assert.DoesNotContain(decoy.Id, Search(conn, "budget"));
        }

        [Fact]
        public void MidWordInfix_PastPreview_NotHiddenByAnotherWholeTokenFtsHit()
        {
            var budget = Text(Long("budget ledger"));
            var udgeted = Text(Long("udgeted notes"));
            Store.Insert(budget);
            Store.Insert(udgeted);

            using var conn = OpenRead();
            Assert.Equal(new long[] { udgeted.Id, budget.Id }, Search(conn, "udget"));
            Assert.Equal(new long[] { udgeted.Id, budget.Id }, Reference(conn, "udget"));
        }

        [Fact]
        public void PreviewMatchedRow_SkippedAsCandidate_ResultsEqualFullScan()
        {
            var previewHit = Text("budget in preview " + new string('p', 1400));
            var tailHit = Text(Long("budget in tail"));
            var shortHit = Text("small budget");
            var miss = Text(Long("unrelated tail"));
            Store.Insert(previewHit);
            Store.Insert(tailHit);
            Store.Insert(shortHit);
            Store.Insert(miss);

            using var conn = OpenRead();
            var expected = new long[] { shortHit.Id, tailHit.Id, previewHit.Id };
            Assert.Equal(expected, Search(conn, "budget"));
            Assert.Equal(expected, Reference(conn, "budget"));

            var preview = new ClipSearchQuery(new[] { "budget" }, Array.Empty<string>(),
                Array.Empty<string>(), Array.Empty<string>());
            var need = new HashSet<long>();
            foreach (var row in ClipboardStore.ReadRecent(conn, 1000))
                if (row.IsTruncated && !ClipSearch.Matches(row, null, preview)) need.Add(row.Id);
            Assert.Equal(new HashSet<long> { tailHit.Id, miss.Id }, need);

            var ids = ClipboardStore.ReadFtsMatches(conn, new List<string> { "budget" }, 1000, null,
                new List<HashSet<long>> { need });
            Assert.Contains(tailHit.Id, ids[0]);
            Assert.DoesNotContain(miss.Id, ids[0]);
        }

        [Fact]
        public void MultipleTerms_AreAndedAcrossPreviewAndTail()
        {
            var bothTail = Text(Long("alpha beta"));
            var mixed = Text("alpha " + new string('m', 1400) + " beta");
            var alphaOnly = Text(Long("alpha only"));
            var bothPreview = Text("alpha and beta in preview " + new string('q', 1400));
            Store.Insert(bothTail);
            Store.Insert(mixed);
            Store.Insert(alphaOnly);
            Store.Insert(bothPreview);

            using var conn = OpenRead();
            var expected = new long[] { bothPreview.Id, mixed.Id, bothTail.Id };
            Assert.Equal(expected, Search(conn, "alpha beta"));
            Assert.Equal(expected, Reference(conn, "alpha beta"));
        }

        [Fact]
        public void NegatedTerm_ExcludesMatchesFoundOnlyInTail()
        {
            var budgetDraftTail = Text("budget " + new string('d', 1400) + " draft");
            var previewDraft = Text("budget draft");
            var tailBudgetFinal = Text(Long("budget final"));
            var shortBudgetFinal = Text("budget final");
            var draftOnly = Text(Long("draft only"));
            Store.Insert(budgetDraftTail);
            Store.Insert(previewDraft);
            Store.Insert(tailBudgetFinal);
            Store.Insert(shortBudgetFinal);
            Store.Insert(draftOnly);

            using var conn = OpenRead();
            var expected = new long[] { shortBudgetFinal.Id, tailBudgetFinal.Id };
            Assert.Equal(expected, Search(conn, "budget -draft"));
            Assert.Equal(expected, Reference(conn, "budget -draft"));
        }

        [Fact]
        public void PunctuationAndSymbolTerms_MatchExactSubstring_NotJustSharedTokens()
        {
            var mail = Text(Long("write to anna@gmail.com today"));
            var mailDecoy = Text(Long("gmail com address list without it"));
            var path = Text(Long(@"open C:\work\reports\budget.xlsx now"));
            var pathDecoy = Text(Long("work reports budget workbook"));
            var hyphen = Text(Long("foo-bar ledger"));
            var spaced = Text(Long("foo bar ledger"));
            Store.Insert(mail);
            Store.Insert(mailDecoy);
            Store.Insert(path);
            Store.Insert(pathDecoy);
            Store.Insert(hyphen);
            Store.Insert(spaced);

            using var conn = OpenRead();
            Assert.Equal(new long[] { mail.Id }, Search(conn, "anna@gmail.com"));
            Assert.Equal(new long[] { mail.Id }, Reference(conn, "anna@gmail.com"));
            Assert.Equal(new long[] { path.Id }, Search(conn, @"C:\work\reports\budget.xlsx"));
            Assert.Equal(new long[] { path.Id }, Reference(conn, @"C:\work\reports\budget.xlsx"));
            Assert.Equal(new long[] { hyphen.Id }, Search(conn, "\"foo-bar\""));
            Assert.Equal(new long[] { hyphen.Id }, Reference(conn, "\"foo-bar\""));
            Assert.Equal(new long[] { spaced.Id }, Search(conn, "\"foo bar\""));
            Assert.Equal(new long[] { spaced.Id }, Reference(conn, "\"foo bar\""));
        }

        [Fact]
        public void CaseInsensitive_AcrossPreviewTail_AndDiacritics()
        {
            var tail = Text(Long("MiXeD CaSe"));
            var preview = Text("mixed case " + new string('k', 1400));
            var accented = Text(Long("Café menu"));
            Store.Insert(tail);
            Store.Insert(preview);
            Store.Insert(accented);

            using var conn = OpenRead();
            Assert.Equal(new long[] { preview.Id, tail.Id }, Search(conn, "MIXED case"));
            Assert.Equal(new long[] { preview.Id, tail.Id }, Reference(conn, "MIXED case"));
            Assert.Equal(new long[] { accented.Id }, Search(conn, "CAFÉ"));
            Assert.Equal(new long[] { accented.Id }, Reference(conn, "CAFÉ"));
            Assert.Empty(Search(conn, "cafe"));
            Assert.Empty(Reference(conn, "cafe"));
        }

        [Fact]
        public void TabScoping_And_Ordering_Preserved()
        {
            var mainTail = Text(Long("alpha main"));
            var tabPreview = Text("alpha tab preview " + new string('t', 1400));
            var tabTail = Text(Long("alpha tab tail"));
            var tabMiss = Text(Long("beta tab"));
            Store.Insert(mainTail);
            Store.Insert(tabPreview);
            Store.Insert(tabTail);
            Store.Insert(tabMiss);
            long tab = Store.CreateTab("Work");
            Store.MoveItemToTab(tabPreview.Id, tab);
            Store.MoveItemToTab(tabTail.Id, tab);
            Store.MoveItemToTab(tabMiss.Id, tab);

            using var conn = OpenRead();
            Assert.Equal(new long[] { mainTail.Id }, Search(conn, "alpha"));
            Assert.Equal(new long[] { mainTail.Id }, Reference(conn, "alpha"));
            var tabExpected = new long[] { tabTail.Id, tabPreview.Id };
            Assert.Equal(tabExpected, Search(conn, "alpha", tabId: tab));
            Assert.Equal(tabExpected, Reference(conn, "alpha", tabId: tab));
        }

        [Fact]
        public void Ordering_Limit_Offset_And_MainHistoryCap_Preserved()
        {
            var r1 = Text(Long("alpha one"));
            var r2 = Text("alpha two");
            var r3 = Text(Long("alpha three"));
            var r4 = Text(Long("beta four"));
            var r5 = Text(Long("alpha five"));
            Store.Insert(r1);
            Store.Insert(r2);
            Store.Insert(r3);
            Store.Insert(r4);
            Store.Insert(r5);

            using var conn = OpenRead();
            Assert.Equal(new long[] { r5.Id, r3.Id, r2.Id, r1.Id }, Search(conn, "alpha"));
            Assert.Equal(new long[] { r5.Id, r3.Id, r2.Id, r1.Id }, Reference(conn, "alpha"));

            Assert.Equal(new long[] { r3.Id, r2.Id }, Search(conn, "alpha", offset: 1, limit: 2));
            Assert.Equal(new long[] { r3.Id, r2.Id }, Reference(conn, "alpha", offset: 1, limit: 2));

            // Main history is scoped to the newest MainHistoryLimit(maxItems) rows.
            Assert.Equal(new long[] { r5.Id }, Search(conn, "alpha", maxItems: 1));
            Assert.Equal(new long[] { r5.Id }, Reference(conn, "alpha", maxItems: 1));
            Assert.Equal(new long[] { r5.Id, r3.Id, r2.Id }, Search(conn, "alpha", maxItems: 2));
            Assert.Equal(new long[] { r5.Id, r3.Id, r2.Id }, Reference(conn, "alpha", maxItems: 2));
        }
    }
}
