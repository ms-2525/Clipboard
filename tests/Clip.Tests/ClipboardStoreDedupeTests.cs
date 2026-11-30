using System;
using System.Collections.Generic;
using System.IO;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// A locked clipboard saves the words and must not wipe the formats already stored for that text.
    /// </summary>
    public sealed class ClipboardStoreDedupeTests : IDisposable
    {
        readonly string _dbPath;
        readonly ClipboardStore _store;

        public ClipboardStoreDedupeTests()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
            _store = new ClipboardStore(_dbPath);
        }

        public void Dispose()
        {
            _store.Dispose();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { }
            }
        }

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
    }
}
