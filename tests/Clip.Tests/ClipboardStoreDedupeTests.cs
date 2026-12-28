using System;
using System.Collections.Generic;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// A locked clipboard saves the words and must not wipe the formats already stored for that text.
    /// </summary>
    public sealed class ClipboardStoreDedupeTests : IDisposable
    {
        readonly TempStore _temp = new();

        ClipboardStore _store => _temp.Store;

        public void Dispose() => _temp.Dispose();

        static ClipboardItem Text(string text, string html, params (string fmt, byte[] bytes)[] formats) => new ClipboardItem
        {
            Kind = "text",
            Text = text,
            Html = html,
            CapturedAt = "2026-11-30T10:00:00.000",
            Formats = new List<(string fmt, byte[] bytes)>(formats),
        };

        [Fact]
        public void LockedRecopy_KeepsTheEarlierFormats()
        {
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1, 2, 3 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", null);
            again.Formats = new List<(string fmt, byte[] bytes)>();
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.True(_store.TryDedupeMoveToTop(again, keepStoredBody: true));
            Assert.Equal(stored.Id, again.Id);

            var formats = _store.GetFormats(stored.Id);
            Assert.Single(formats);
            Assert.Equal("HTML Format", formats[0].fmt);
            Assert.Equal(new byte[] { 1, 2, 3 }, formats[0].bytes);
            Assert.Equal("<p>hello</p>", _store.GetRich(stored.Id).Html);
        }

        [Fact]
        public void FreshSnapshot_ReplacesTheEarlierFormats()
        {
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", "<p>hello again</p>", ("HTML Format", new byte[] { 9 }));
            Assert.True(_store.TryDedupeMoveToTop(again));

            var formats = _store.GetFormats(stored.Id);
            Assert.Single(formats);
            Assert.Equal(new byte[] { 9 }, formats[0].bytes);
        }

        [Fact]
        public void PlainOnlyRecopy_KeepsTheEarlierRichBody()
        {
            // Same words from Word, then from Notepad: the Notepad copy must not wipe the Word formatting (M2).
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1, 2, 3 }), ("UnicodeText", new byte[] { 4 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", null, ("UnicodeText", new byte[] { 5 }), ("Text", new byte[] { 6 }), ("Locale", new byte[] { 7 }));
            again.CapturedAt = "2026-11-30T11:00:00.000";
            Assert.True(_store.TryDedupeMoveToTop(again));
            Assert.Equal(stored.Id, again.Id);

            Assert.Equal("<p>hello</p>", _store.GetRich(stored.Id).Html);
            var formats = _store.GetFormats(stored.Id);
            Assert.Equal(2, formats.Count);
            Assert.Contains(formats, f => f.fmt == "HTML Format");
        }

        [Fact]
        public void RichRecopy_ReplacesAnEarlierPlainBody()
        {
            var stored = Text("hello", null, ("UnicodeText", new byte[] { 4 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1, 2, 3 }), ("UnicodeText", new byte[] { 4 }));
            Assert.True(_store.TryDedupeMoveToTop(again));

            Assert.Equal("<p>hello</p>", _store.GetRich(stored.Id).Html);
            Assert.Contains(_store.GetFormats(stored.Id), f => f.fmt == "HTML Format");
        }

        [Fact]
        public void PartialRecopy_RefreshesWholeClipSizeBytes_WhenBodyAndFormatsChange()
        {
            var stored = Text("hello", null, ("UnicodeText", new byte[] { 4, 0 }));
            stored.SizeBytes = stored.ComputeSizeBytes();
            _store.InsertWithFormats(stored);

            var again = Text("hello", "<p>new</p>", ("HTML Format", new byte[] { 1, 2, 3 }), ("UnicodeText", new byte[] { 5, 0 }));
            again.Rtf = "{\\rtf1 new}";
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.Equal(DedupeResult.Updated, _store.DedupeMoveToTop(again, keepStoredBody: true));
            long expected = again.ComputeSizeBytes();
            Assert.Equal(expected, again.SizeBytes);
            var row = _store.GetRecent(10).Find(c => c.Id == stored.Id);
            Assert.NotNull(row);
            Assert.Equal(expected, row.SizeBytes);
            Assert.NotEqual(stored.SizeBytes, row.SizeBytes);
        }

        [Fact]
        public void PartialRecopy_KeepsRichStoredBody_AndReportsKeptStoredBody()
        {
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1, 2, 3 }));
            stored.Rtf = "{\\rtf1 hello}";
            _store.InsertWithFormats(stored);

            var again = Text("hello", null);
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.Equal(DedupeResult.KeptStoredBody, _store.DedupeMoveToTop(again, keepStoredBody: true));
            Assert.Equal(stored.Id, again.Id);
            var rich = _store.GetRich(stored.Id);
            Assert.Equal("<p>hello</p>", rich.Html);
            Assert.Equal("{\\rtf1 hello}", rich.Rtf);
            Assert.Contains(_store.GetFormats(stored.Id), f => f.fmt == "HTML Format");
        }

        [Fact]
        public void PartialRecopy_RefreshesPlainStoredRow_AndReportsUpdated()
        {
            var stored = Text("hello", null);
            _store.InsertWithFormats(stored);

            var again = Text("hello", "<p>new</p>", ("HTML Format", new byte[] { 1, 2 }));
            again.Rtf = "{\\rtf1 new}";
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.Equal(DedupeResult.Updated, _store.DedupeMoveToTop(again, keepStoredBody: true));
            Assert.Equal(stored.Id, again.Id);
            var rich = _store.GetRich(stored.Id);
            Assert.Equal("<p>new</p>", rich.Html);
            Assert.Equal("{\\rtf1 new}", rich.Rtf);
            var formats = _store.GetFormats(stored.Id);
            Assert.Single(formats);
            Assert.Equal("HTML Format", formats[0].fmt);
            Assert.Equal(new byte[] { 1, 2 }, formats[0].bytes);
        }

        [Fact]
        public void PartialRecopy_RefreshesStoredPlainFormatsRow_AndReportsUpdated()
        {
            // Real plain captures (Notepad) store UnicodeText/Locale format blobs even though nothing is rich.
            var stored = Text("hello", null, ("UnicodeText", new byte[] { 4, 0 }), ("Locale", new byte[] { 9, 4 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", "<p>new</p>", ("HTML Format", new byte[] { 1, 2 }), ("UnicodeText", new byte[] { 5, 0 }));
            again.Rtf = "{\\rtf1 new}";
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.Equal(DedupeResult.Updated, _store.DedupeMoveToTop(again, keepStoredBody: true));
            Assert.Equal(stored.Id, again.Id);
            var rich = _store.GetRich(stored.Id);
            Assert.Equal("<p>new</p>", rich.Html);
            Assert.Equal("{\\rtf1 new}", rich.Rtf);
            var formats = _store.GetFormats(stored.Id);
            Assert.Equal(2, formats.Count);
            Assert.Contains(formats, f => f.fmt == "HTML Format");
            Assert.Contains(formats, f => f.fmt == "UnicodeText");
            Assert.DoesNotContain(formats, f => f.fmt == "Locale");
        }

        [Fact]
        public void PartialRecopy_RefreshesStoredPlainFormatsRow_IgnoringCaseAndPadding()
        {
            var stored = Text("hello", null, (" unicodeTEXT ", new byte[] { 4, 0 }), (" LOCALE ", new byte[] { 9, 4 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", null, ("Biff12", new byte[] { 7, 8 }));
            again.CapturedAt = "2026-11-30T11:00:00.000";

            Assert.Equal(DedupeResult.Updated, _store.DedupeMoveToTop(again, keepStoredBody: true));
            var formats = _store.GetFormats(stored.Id);
            Assert.Single(formats);
            Assert.Equal("Biff12", formats[0].fmt);
            Assert.Equal(new byte[] { 7, 8 }, formats[0].bytes);
        }

        [Fact]
        public void PlainOnlyRecopy_MatchesPlainFormatsCaseInsensitively()
        {
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1 }));
            _store.InsertWithFormats(stored);

            var again = Text("hello", null, (" unicodetext ", new byte[] { 5 }), ("LOCALE", new byte[] { 6 }));
            Assert.Equal(DedupeResult.KeptStoredBody, _store.DedupeMoveToTop(again));
            Assert.Equal("<p>hello</p>", _store.GetRich(stored.Id).Html);
            Assert.Contains(_store.GetFormats(stored.Id), f => f.fmt == "HTML Format");
        }

        [Fact]
        public void DedupeMiss_ReportsMiss()
        {
            Assert.Equal(DedupeResult.Miss, _store.DedupeMoveToTop(Text("missing", null)));
        }

        [Fact]
        public void TryDedupeMoveToTop_StillReturnsBoolOnHit()
        {
            var stored = Text("hello", "<p>hello</p>", ("HTML Format", new byte[] { 1 }));
            _store.InsertWithFormats(stored);

            Assert.True(_store.TryDedupeMoveToTop(Text("hello", null), keepStoredBody: true));
            Assert.False(_store.TryDedupeMoveToTop(Text("other", null)));
        }
    }
}
