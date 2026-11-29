using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The OCR queue policy (spec slice B2-3). The engine itself is untestable here — OcrService uses
    /// Windows.Media.Ocr and cannot be linked into a net10.0 project — so these tests cover the part that
    /// actually decides behaviour under a burst: the ceiling, which item survives an overflow, the order
    /// survivors come out in, and that shutdown never throws at the capture path or hangs a caller.
    /// No worker thread and no timer is involved: every assertion drives the queue synchronously.
    /// </summary>
    public class OcrQueueTests
    {
        static OcrQueue<int> Queue(int capacity = 4) => new OcrQueue<int>(capacity);

        static List<int> Drain(OcrQueue<int> queue)
        {
            var drained = new List<int>();
            while (queue.TryDequeue(out int item)) drained.Add(item);
            return drained;
        }

        [Fact]
        public void CapacityConstant_IsFour()
        {
            // The documented budget. Four full-HD reads is ~160 ms of backlog; deeper cannot drain before
            // the user has moved on. Changing this number is a deliberate decision, not a tweak.
            Assert.Equal(4, OcrQueuePolicy.Capacity);
        }

        [Fact]
        public void Enqueue_RespectsCapacity()
        {
            var queue = Queue(4);

            // Capacity + 3 = 7 items into a 4-deep queue.
            for (int i = 1; i <= 7; i++) queue.TryEnqueue(i);

            Assert.Equal(4, queue.Count);
            Assert.True(queue.Count <= 4);
        }

        [Fact]
        public void Overflow_DropsTheOldest_NotTheNewest()
        {
            var queue = Queue(4);

            // Capacity 4, so 1 and 2 must be dropped and 3,4,5,6 must survive.
            for (int i = 1; i <= 6; i++) queue.TryEnqueue(i);

            Assert.Equal(new[] { 3, 4, 5, 6 }, Drain(queue));
        }

        [Fact]
        public void Overflow_KeepsFifoOrderOfWhatRemains()
        {
            var queue = Queue(4);
            for (int i = 1; i <= 6; i++) queue.TryEnqueue(i);

            // Consumed oldest-first among the survivors: 3 before 4 before 5 before 6.
            Assert.True(queue.TryDequeue(out int first));
            Assert.Equal(3, first);
            Assert.True(queue.TryDequeue(out int second));
            Assert.Equal(4, second);
            Assert.True(queue.TryDequeue(out int third));
            Assert.Equal(5, third);
            Assert.True(queue.TryDequeue(out int fourth));
            Assert.Equal(6, fourth);
            Assert.False(queue.TryDequeue(out _)); // nothing left
        }

        [Fact]
        public void EnqueueAfterDrain_IsStillDelivered()
        {
            var queue = Queue(4);
            queue.TryEnqueue(1);
            queue.TryEnqueue(2);
            Assert.Equal(new[] { 1, 2 }, Drain(queue));

            // A drained queue is empty, not closed: the next capture must still be read.
            Assert.True(queue.TryEnqueue(3));
            Assert.Equal(new[] { 3 }, Drain(queue));
        }

        [Fact]
        public void Complete_ThenEnqueue_DoesNotThrow_AndExistingItemsStillDrain()
        {
            var queue = Queue(4);
            queue.TryEnqueue(1);
            queue.TryEnqueue(2);

            queue.Complete();

            // A capture committed during shutdown must never throw into the capture path.
            bool accepted = queue.TryEnqueue(3);
            Assert.False(accepted);

            // What was queued before completion is still delivered, oldest first.
            Assert.Equal(new[] { 1, 2 }, Drain(queue));
        }

        [Fact]
        public void Complete_IsIdempotent()
        {
            var queue = Queue(4);

            queue.Complete();
            // Two exit paths (tray quit and window close) both dispose the service.
            queue.Complete();
        }

        [Fact]
        public async Task WaitToReadAsync_ReportsFalseOnceCompletedAndDrained()
        {
            var queue = Queue(4);
            queue.TryEnqueue(1);
            queue.Complete();

            // Items are waiting, so a consumer is told to keep reading.
            Assert.True(await queue.WaitToReadAsync());

            Drain(queue);

            // Drained and closed: the consumer loop ends instead of spinning.
            Assert.False(await queue.WaitToReadAsync());
        }

        [Fact]
        public void DroppedItem_IsReportedToTheCallback()
        {
            var dropped = new List<int>();
            var queue = new OcrQueue<int>(4, dropped.Add);

            for (int i = 1; i <= 6; i++) queue.TryEnqueue(i);

            // The two evicted items, in eviction order — this is what lets a caller that is *waiting*
            // on an item be answered instead of left hanging.
            Assert.Equal(new[] { 1, 2 }, dropped);
            Assert.Equal(new[] { 3, 4, 5, 6 }, Drain(queue));
        }

        [Fact]
        public void Policy_IsDropOldestWithOneConsumer()
        {
            // The behavioural tests above would still pass with DropWrite; these two flags are the policy
            // itself, and SingleReader is what removes the need for the old process-wide semaphore.
            var queue = Queue(4);

            Assert.Equal(4, queue.Capacity);
            Assert.Equal(System.Threading.Channels.BoundedChannelFullMode.DropOldest, queue.ChannelOptions.FullMode);
            Assert.True(queue.ChannelOptions.SingleReader);
            Assert.False(queue.ChannelOptions.SingleWriter);
        }

        [Fact]
        public void Capacity_BelowOne_IsRejected()
        {
            // A zero-deep queue would silently discard every capture; fail loudly at construction instead.
            Assert.Throws<ArgumentOutOfRangeException>(() => Queue(0));
        }

        [Fact]
        public void TryEnqueue_NeverBlocksOnAFullQueue()
        {
            var queue = Queue(1);
            queue.TryEnqueue(1);

            // A full queue accepts and evicts rather than making the capture path wait on the engine.
            Assert.True(queue.TryEnqueue(2));
            Assert.Equal(new[] { 2 }, Drain(queue));
        }
    }
}
