using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Clip.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clip.Tests
{
    /// <summary>Separate per-kind history caps, and the store's any-thread guarantee.</summary>
    public sealed class ClipboardStoreCapTests : IDisposable
    {
        readonly string _dbPath = Path.Combine(Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
        readonly ClipboardStore _store;

        public ClipboardStoreCapTests() => _store = new ClipboardStore(_dbPath);

        public void Dispose()
        {
            _store.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(_dbPath + suffix); } catch (IOException) { } // best-effort temp cleanup
            }
        }

        static ClipboardItem Text(int n) => new ClipboardItem
        {
            Kind = "text", Text = "clip " + n, CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 8,
        };

        static ClipboardItem Image(int n) => new ClipboardItem
        {
            Kind = "image", Image = BitConverter.GetBytes(n).Concat(new byte[32]).ToArray(), Thumb = new byte[] { 1 },
            CapturedAt = "2026-11-30T10:00:00.000", SizeBytes = 36,
            Formats = new() { ("PNG", new byte[] { 9 }) },
        };

        [Fact]
        public void ThousandTextsAndThousandImages_BothSurvive_TheCapIsPerKind()
        {
            for (int n = 0; n < 1000; n++) { _store.Insert(Text(n)); _store.Insert(Image(n)); }
            _store.EnforceCap(1000);
            Assert.Equal((1000, 1000), _store.Counts());
            Assert.Equal(ClipboardStore.MainHistoryLimit(1000), _store.GetRecent(ClipboardStore.MainHistoryLimit(1000)).Count);
        }

        [Fact]
        public void The1001stText_EvictsTheOldestTextOnly_PinnedNeverGoes()
        {
            var texts = Enumerable.Range(0, 1000).Select(n => { var t = Text(n); _store.Insert(t); return t; }).ToList();
            for (int n = 0; n < 1000; n++) _store.Insert(Image(n));
            _store.MoveItemToTab(texts[0].Id, _store.PinnedTabId); // the oldest text is pinned

            _store.Insert(Text(1000)); // inbox is 999 unpinned + 1 = exactly the cap: nothing may go yet
            _store.EnforceCap(1000);
            Assert.NotNull(_store.GetText(texts[1].Id));

            var newest = Text(1001); // the 1001st unpinned text
            _store.Insert(newest);
            _store.EnforceCap(1000);

            var (clips, images) = _store.Counts();
            Assert.Equal(1000, images);                                   // images untouched
            Assert.Equal(1000, clips);                                    // 1000 unpinned texts remain (one went to Pinned)
            Assert.Single(_store.GetTabItems(-1, _store.PinnedTabId));    // pinned survived
            Assert.Null(_store.GetText(texts[1].Id));                     // the oldest UNPINNED text was evicted
            Assert.NotNull(_store.GetText(texts[2].Id));
            Assert.NotNull(_store.GetText(newest.Id));
        }

        [Fact]
        public void ThousandAndFirstImage_EvictsTheOldestImageOnly_AndItsFormats()
        {
            var images = Enumerable.Range(0, 1000).Select(n => { var i = Image(n); _store.InsertWithFormats(i); return i; }).ToList();
            for (int n = 0; n < 5; n++) _store.Insert(Text(n));
            _store.InsertWithFormats(Image(1000));
            _store.EnforceCap(1000);

            Assert.Equal((5, 1000), _store.Counts());
            Assert.Empty(_store.GetFormats(images[0].Id)); // the trigger removed the evicted row's blobs
            Assert.Single(_store.GetFormats(images[1].Id));
        }

        [Fact]
        public async Task TwoThreads_CallingTheStoreAtOnce_NeverFail()
        {
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            void Work(int seed)
            {
                try
                {
                    for (int n = 0; n < 150; n++)
                    {
                        var it = Text(seed * 10_000 + n);
                        if (!_store.TryDedupeMoveToTop(it)) _store.InsertWithFormats(it);
                        _store.EnforceCap(100);
                        _store.Touch(it.Id);
                        _store.TogglePin(it.Id);
                        _store.Counts();
                        _store.ListTabs();
                        _store.GetRecent(20);
                    }
                }
                catch (Exception ex) { errors.Enqueue(ex); }
            }
            await Task.WhenAll(Task.Run(() => Work(1)), Task.Run(() => Work(2)));
            Assert.Empty(errors);
            Assert.True(_store.Counts().clips <= 100);
        }
    }
}
