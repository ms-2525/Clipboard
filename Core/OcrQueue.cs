using System;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Clip.Core
{
    /// <summary>
    /// The OCR queue budget. It lives here rather than as a private constant inside OcrService so the
    /// number itself is covered by the test project: OcrService cannot be linked (Windows.Media.Ocr).
    /// </summary>
    public static class OcrQueuePolicy
    {
        /// <summary>
        /// Four queued captures. A full-HD read is ~40 ms, so four is already ~160 ms of backlog: anything
        /// deeper cannot drain before the user has moved on. A burst therefore drops the OLDEST queued
        /// image, because the newest screenshot is the one the user just took. This is the ceiling the old
        /// unbounded BlockingCollection lacked (measured 344-350 MB RSS against a 250 MB ceiling).
        /// </summary>
        public const int Capacity = 4;
    }

    /// <summary>
    /// The OCR queue <em>policy</em> and nothing else: a bounded hand-off that keeps the newest
    /// <see cref="Capacity"/> items, drops the oldest on overflow, and has exactly one consumer.
    /// No WinRT type and no thread of its own — which is the point: OcrService cannot be linked into the
    /// test project, so the policy lives here and is asserted directly (capacity, drop-oldest, FIFO,
    /// a shutdown that never throws at the producer) instead of being changed blind.
    /// </summary>
    public sealed class OcrQueue<T>
    {
        readonly Channel<T> _channel;

        /// <summary>Creates a queue that holds at most <paramref name="capacity"/> items.</summary>
        public OcrQueue(int capacity) : this(capacity, null) { }

        /// <summary>
        /// Creates a queue that holds at most <paramref name="capacity"/> items and reports every item it
        /// drops to <paramref name="onDropped"/>. That callback must not throw: a throwing drop callback
        /// escapes the producer's enqueue (measured), which on the capture path would be a crash.
        /// </summary>
        public OcrQueue(int capacity, Action<T> onDropped)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            ChannelOptions = new BoundedChannelOptions(capacity)
            {
                // Newest wins: on overflow the oldest queued item is the one dropped.
                FullMode = BoundedChannelFullMode.DropOldest,
                // Exactly one consumer. This is what makes "one RecognizeAsync at a time" hold with no gate.
                SingleReader = true,
                // Captures arrive on the UI dispatcher, so the producer side is not single.
                SingleWriter = false
            };
            _channel = onDropped == null
                ? Channel.CreateBounded<T>(ChannelOptions)
                : Channel.CreateBounded<T>(ChannelOptions, onDropped);
        }

        /// <summary>Most items held at once.</summary>
        public int Capacity { get; }

        /// <summary>
        /// The options this queue was built from. The channel copies them at construction, so mutating this
        /// afterwards changes nothing; it exists so the policy (drop-oldest, one consumer) is inspectable
        /// from the tests rather than only implied by behaviour.
        /// </summary>
        public BoundedChannelOptions ChannelOptions { get; }

        /// <summary>Items waiting right now; never above <see cref="Capacity"/>.</summary>
        public int Count => _channel.Reader.Count;

        /// <summary>
        /// Queues one item without blocking or throwing. True when accepted, false when the queue is
        /// completed (shutdown); a full queue still returns true, having dropped its oldest item.
        /// </summary>
        public bool TryEnqueue(T item) => _channel.Writer.TryWrite(item);

        /// <summary>Removes the next item in FIFO order; false when empty, or completed and drained.</summary>
        public bool TryDequeue(out T item) => _channel.Reader.TryRead(out item);

        /// <summary>True while items wait or more may arrive; false once completed and drained.</summary>
        public ValueTask<bool> WaitToReadAsync() => _channel.Reader.WaitToReadAsync();

        /// <summary>
        /// Stops accepting new items, then lets the consumer finish what is already queued. Idempotent:
        /// shutdown is an ordinary app exit, so a second call must not throw (the raw channel does).
        /// </summary>
        public void Complete()
        {
            try { _channel.Writer.Complete(); }
            catch (ChannelClosedException) { } // already completed: shutdown stays idempotent
        }
    }
}
