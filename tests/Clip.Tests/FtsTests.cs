using System;
using System.Collections.Generic;
using System.IO;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>FTS word index: tail words found via the index, writes kept in step, exact-scan fallback.</summary>
    public sealed class FtsTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
        readonly ClipboardStore _store;

        public FtsTests() => _store = new ClipboardStore(_dbPath);

        public void Dispose()
        {
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        static ClipboardItem Text(string body) => new ClipboardItem
        {
            Kind = "text", Text = body, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = body.Length,
        };

        SqliteConnection OpenRead()
        {
            var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            return conn;
        }

        static HashSet<long> Fts(SqliteConnection conn, params string[] terms) =>
            ClipboardStore.ReadFtsMatches(conn, new List<string>(terms), -1, null)[0];

        [Fact]
        public void TailWord_Found_ShortRow_NotMatched()
        {
            var shortRow = Text("alpha beta");
            _store.Insert(shortRow);
            var longRow = Text(new string('x', 2000) + " tailword");
            _store.Insert(longRow);

            using var conn = OpenRead();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM items_fts";
                Assert.Equal(2, Convert.ToInt64(cmd.ExecuteScalar())); // the index itself answers, not the fallback scan
            }
            Assert.Equal(new HashSet<long> { longRow.Id }, Fts(conn, "tailword"));
            Assert.Equal(new HashSet<long> { shortRow.Id }, Fts(conn, "alpha"));
            Assert.Empty(Fts(conn, "missingword"));
        }

        [Fact]
        public void Prefix_Case_Phrase_AllMatch()
        {
            var row = Text(new string('y', 2000) + " Budget ledger quick brown fox");
            _store.Insert(row);

            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "budg")); // prefix
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "BUDGET")); // case-insensitive
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "quick brown")); // phrase
        }

        [Fact]
        public void SymbolTerm_FallsBackToExactScan()
        {
            var row = Text(new string('z', 2000) + " drive C: path");
            _store.Insert(row);

            using var conn = OpenRead();
            Assert.Null(ClipSearch.ToFtsTerm("C:")); // no word for the index
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "C:"));
        }

        [Fact]
        public void SymbolTerm_PrefilteredScan_StaysExact()
        {
            var mail = Text(new string('z', 2000) + " write to anna@gmail.com today");
            var other = Text(new string('z', 2000) + " gmail com but no address");
            _store.Insert(mail);
            _store.Insert(other);

            Assert.Equal("\"gmail\" AND \"com\"*", ClipSearch.ToFtsPrefilter("anna@gmail.com")); // leading word may be mid-token
            Assert.Equal("\"com\"*", ClipSearch.ToFtsPrefilter("ail.com"));
            Assert.Null(ClipSearch.ToFtsPrefilter("C:"));
            Assert.Equal("\"x²y\"*", ClipSearch.ToFtsPrefilter("@x²y")); // ² stays inside the token, as unicode61 keeps it
            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { mail.Id }, Fts(conn, "anna@gmail.com"));
            Assert.Equal(new HashSet<long> { mail.Id }, Fts(conn, "ail.com")); // mid-token start still found
            Assert.Equal(new HashSet<long> { mail.Id }, Fts(conn, "@gmail.co"));
        }

        [Fact]
        public void Diacritics_AreSignificant_LikeContains()
        {
            var row = Text(new string('q', 2000) + " café");
            _store.Insert(row);
            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "café"));
            Assert.Empty(Fts(conn, "cafe"));
        }

        [Fact]
        public void QuotedPhrase_RejectsPunctuationAcrossWords()
        {
            var hyphen = Text(new string('z', 2000) + " foo-bar ledger");
            var spaced = Text(new string('z', 2000) + " foo bar ledger");
            _store.Insert(hyphen);
            _store.Insert(spaced);

            using var conn = OpenRead();
            // FTS tokenises on '-', so "foo bar" would otherwise match foo-bar and wrongly hide the
            // other clip when negated (SearchService uses an exact case-insensitive substring).
            Assert.Equal(new HashSet<long> { spaced.Id }, Fts(conn, "foo bar"));
            // The bridge strips the '-' before the store sees the term, so negation is the parser's rule.
            var negated = ClipSearch.Parse("-\"foo bar\"");
            Assert.Equal(new[] { "-foo bar" }, negated.Terms);
            Assert.True(ClipSearch.Matches(hyphen, null, negated));
            Assert.False(ClipSearch.Matches(spaced, null, negated));
        }

        [Fact]
        public void SymbolAndMidWordTermsInOneQuery_RegisterExactMatchOnceAndBothScan()
        {
            var mail = Text(new string('z', 2000) + " write to anna@gmail.com today; budgeted");
            var other = Text(new string('z', 2000) + " write to bob@gmail.com today; budget");
            _store.Insert(mail);
            _store.Insert(other);

            using var conn = OpenRead();
            // A symbol term and a mid-word fragment on the same connection must register clip_search_match once
            // (CreateFunction would throw if registered twice).
            var sets = ClipboardStore.ReadFtsMatches(conn, new List<string> { "anna@gmail.com", "udget" }, -1, null);
            Assert.Equal(new HashSet<long> { mail.Id }, sets[0]);
            Assert.Equal(new HashSet<long> { mail.Id, other.Id }, sets[1]);
        }

        [Fact]
        public void MidWordFragment_MatchesLongBody_EvenWithAWholeTokenHitElsewhere()
        {
            var midToken = Text(new string('z', 2000) + " budget ledger");
            var wholeToken = Text(new string('z', 2000) + " udgeted notes");
            _store.Insert(midToken);
            _store.Insert(wholeToken);

            using var conn = OpenRead();
            // A whole-token FTS hit on "udgeted" must not hide "udget" inside "budget":
            // the bridge uses this same id set to apply -udget and exclude both rows.
            Assert.Equal(new HashSet<long> { midToken.Id, wholeToken.Id }, Fts(conn, "udget"));
            Assert.Equal(new[] { "-udget" }, ClipSearch.Parse("-udget").Terms);
            Assert.Empty(Fts(conn, "zzznotpresent"));
        }

        [Fact]
        public void Insert_Update_Delete_Restore_KeepIndexInStep()
        {
            var row = Text("original word here");
            _store.Insert(row);
            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "original"));

            row.Text = "edited entirely";
            Assert.True(_store.Update(row));
            Assert.Empty(Fts(conn, "original"));
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "edited"));

            _store.Delete(row.Id);
            Assert.Empty(Fts(conn, "edited"));

            _store.Restore(row);
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "edited"));
        }

        [Fact]
        public void OcrText_IsIndexed()
        {
            var image = new ClipboardItem
            {
                Kind = "image", Image = new byte[] { 1, 2, 3 }, Thumb = new byte[] { 4 },
                CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 4,
            };
            _store.Insert(image);
            Assert.True(_store.SetOcrText(image.Id, "scanned invoice words"));

            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { image.Id }, Fts(conn, "invoice"));
            Assert.True(_store.OverwriteOcrText(image.Id, "different terms"));
            Assert.Empty(Fts(conn, "invoice"));
            Assert.Equal(new HashSet<long> { image.Id }, Fts(conn, "different"));
        }

        [Fact]
        public void EmptyHtmlRtf_NormaliseToNull()
        {
            var row = Text("body");
            row.Html = "";
            row.Rtf = "";
            _store.Insert(row);
            var rich = _store.GetRich(row.Id);
            Assert.Null(rich.Html);
            Assert.Null(rich.Rtf);

            row.Html = "";
            row.Rtf = "";
            Assert.True(_store.Update(row));
            rich = _store.GetRich(row.Id);
            Assert.Null(rich.Html);
            Assert.Null(rich.Rtf);
        }

        [Fact]
        public void MissingTable_FallsBackToExactScan()
        {
            var row = Text(new string('w', 2000) + " fallbackword");
            _store.Insert(row);
            using (var conn = OpenRead())
            using (var cmd = conn.CreateCommand())
            {
                // An old database from before the index: triggers gone, table gone.
                cmd.CommandText = "DROP TRIGGER IF EXISTS items_fts_ai; DROP TRIGGER IF EXISTS items_fts_ad; " +
                                  "DROP TRIGGER IF EXISTS items_fts_au; DROP TABLE items_fts;";
                cmd.ExecuteNonQuery();
            }

            using var read = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(read, "fallbackword"));
        }

        [Fact]
        public void MissingTable_MultiWordAndSymbolFallbackDoNotUseMissingIndex()
        {
            var row = Text(new string('w', 2000) + " foo bar anna@gmail.com");
            _store.Insert(row);
            using (var conn = OpenRead())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DROP TRIGGER IF EXISTS items_fts_ai; DROP TRIGGER IF EXISTS items_fts_ad; " +
                                  "DROP TRIGGER IF EXISTS items_fts_au; DROP TABLE items_fts;";
                cmd.ExecuteNonQuery();
            }

            using var read = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(read, "foo bar"));
            Assert.Equal(new HashSet<long> { row.Id }, Fts(read, "anna@gmail.com"));
        }

        [Fact]
        public void LegacyDatabaseWithoutFts_RebuildsIndexOnOpen()
        {
            string path = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
            long id;
            try
            {
                using (var old = new ClipboardStore(path))
                {
                    var row = Text(new string('q', 2000) + " anna@gmail.com");
                    old.Insert(row);
                    id = row.Id;
                }
                using (var conn = new SqliteConnection($"Data Source={path}"))
                {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "DROP TRIGGER IF EXISTS items_fts_ai; DROP TRIGGER IF EXISTS items_fts_ad; " +
                                      "DROP TRIGGER IF EXISTS items_fts_au; DROP TABLE items_fts;";
                    cmd.ExecuteNonQuery();
                }

                using var upgraded = new ClipboardStore(path);
                using var read = new SqliteConnection($"Data Source={path}");
                read.Open();
                Assert.Equal(new HashSet<long> { id }, Fts(read, "anna@gmail.com"));
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    try { File.Delete(path + suffix); } catch (IOException) { } // best-effort temp cleanup
                }
            }
        }

        [Fact]
        public void DamagedFtsIndex_SymbolTermFallsBackToExactScan()
        {
            var row = Text(new string('z', 2000) + " write to anna@gmail.com today");
            _store.Insert(row);
            using (var conn = OpenRead())
            using (var cmd = conn.CreateCommand())
            {
                // The table still exists, so a sqlite_master probe passes, but MATCH now throws.
                cmd.CommandText = "DROP TABLE items_fts_data;";
                cmd.ExecuteNonQuery();
            }

            using var read = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(read, "anna@gmail.com"));
        }

        [Fact]
        public void Reopen_KeepsIndex_MigrateIsIdempotent()
        {
            var row = Text(new string('v', 2000) + " reopenword");
            _store.Insert(row);
            _store.Dispose();

            using var reopened = new ClipboardStore(_dbPath);
            using var conn = OpenRead();
            Assert.Equal(new HashSet<long> { row.Id }, Fts(conn, "reopenword"));
        }
    }
}
