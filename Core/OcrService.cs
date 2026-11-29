using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Clip.Core
{
    /// <summary>Outcome of one OCR attempt. A failure is data, never an exception.</summary>
    public enum OcrStatus
    {
        Ok,
        NoText,
        /// <summary>The requested language is not installed; nothing was recognised (never garbage).</summary>
        LanguageNotAvailable,
        Failed
    }

    public readonly struct OcrResult
    {
        public OcrResult(OcrStatus status, string text = null, int words = 0)
        {
            Status = status;
            Text = text;
            Words = words;
        }

        public OcrStatus Status { get; }

        /// <summary>Recognised text, lines joined by the engine's newline. Null unless <see cref="Status"/> is Ok.</summary>
        public string Text { get; }

        /// <summary>Word count as the engine reported it (bounding boxes exist per word).</summary>
        public int Words { get; }
    }

    /// <summary>
    /// Offline OCR through Windows' built-in engine (Windows.Media.Ocr): nothing to ship, ~40 ms for a
    /// full-HD screenshot. The measured facts this class is built around (docs\OCR research, 25/11/2026):
    /// RecognizeAsync refuses a concurrent call even from a different engine, the stored 96 px thumb returns
    /// zero characters, an image side over MaxImageDimension throws, and a missing language silently returns
    /// garbage rather than an error. Hence: one process-wide queue with one consumer, full-image input, a
    /// downscale guard and a typed "language not available" result.
    /// </summary>
    public sealed class OcrService : IDisposable
    {
        static readonly Dictionary<string, OcrEngine> EngineCache = new Dictionary<string, OcrEngine>(StringComparer.OrdinalIgnoreCase);

        // A 50 MP capture (Clip's limit) decodes to a 200 MB bitmap; the engine only limits a side to 10,000.
        const long MaxOcrPixels = 24_000_000;

        // One bounded queue for the whole process, so a second OcrService object can never become a second
        // consumer. That is what lets RecognizeAsync's "one call at a time" rule hold with no semaphore: the
        // queue's single reader is the only thing that ever calls it.
        static readonly OcrQueue<Job> Queue = new OcrQueue<Job>(OcrQueuePolicy.Capacity, Drop);

        /// <summary>
        /// The one instance to use for a direct request (the editor's "Re-read text"). Sharing it is not
        /// about state — every instance routes to the same process-wide queue — but about there being a
        /// single obvious entry point instead of a throwaway object per request.
        /// </summary>
        public static OcrService Shared { get; } = new OcrService();

        static OcrService()
        {
            // One consumer, started once. Task.Run rather than a dedicated thread: the old thread's
            // below-normal priority went with it, so this loop runs on the thread pool at default priority.
            // Accepted, because a capture now hands over one queued job instead of waiting on the engine,
            // and a private thread here would put a second consumer back on RecognizeAsync.
            _ = Task.Run(ConsumeAsync);
        }

        /// <summary>
        /// Constructing an instance is deliberately cheap: the queue and its consumer are process-wide, so
        /// this adds a handle and nothing else (in particular, never a second worker).
        /// </summary>
        public OcrService() { }

        /// <summary>
        /// The capture hook: queues one already-committed image for OCR on the single consumer.
        /// <paramref name="write"/> runs on the consumer after a successful read and must hop to its own
        /// writer thread (the store has one writer connection). Nothing here throws into the capture path,
        /// and a failed or empty pass is simply dropped.
        /// </summary>
        public void Enqueue(long itemId, byte[] png, Action<long, string> write)
        {
            if (png == null || png.Length == 0 || write == null) return;
            try
            {
                // TryEnqueue never blocks and never throws; a full queue reports true after dropping its
                // oldest job (the newest screenshot is the one the user just took), a closed one reports false.
                Queue.TryEnqueue(new Job(itemId, png, write, null, null));
            }
            catch (Exception)
            {
                // Closed for shutdown, or a drop callback misbehaved: the capture is committed and only the
                // enrichment is lost. Broad on purpose — nothing on the capture path may escape.
            }
        }

        /// <summary>
        /// Reads one PNG (the full stored image, never the thumbnail) in the requested language, or the
        /// default one. The work is queued on the single consumer, so callers await instead of blocking, and
        /// the engine still never sees two concurrent calls. Never throws: a failure comes back as a status.
        /// </summary>
        public Task<OcrResult> TryReadAsync(byte[] png, string language = null)
        {
            if (png == null || png.Length == 0) return Task.FromResult(new OcrResult(OcrStatus.Failed));

            // Run the caller's continuations off the awaited thread: a UI awaiting thread must not be
            // resumed inline from the consumer loop.
            var reply = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                if (!Queue.TryEnqueue(new Job(0, png, null, reply, language)))
                {
                    // Shut down: answer rather than leave the caller waiting for a consumer that has gone.
                    reply.TrySetResult(new OcrResult(OcrStatus.Failed));
                }
            }
            catch (Exception)
            {
                reply.TrySetResult(new OcrResult(OcrStatus.Failed));
            }
            return reply.Task;
        }

        /// <summary>
        /// The default language tag: English when installed, otherwise the first installed recognizer, or
        /// null when none is — which the reader turns into <see cref="OcrStatus.LanguageNotAvailable"/>.
        /// </summary>
        static string DefaultLanguageTag
        {
            get
            {
                // Ordering preserved from the old public Languages list, which Insert(0)-ed each English tag:
                // the LAST English recogniser wins, and the first non-English one is the fallback.
                string english = null;
                string other = null;
                try
                {
                    foreach (var language in OcrEngine.AvailableRecognizerLanguages)
                    {
                        string tag = language.LanguageTag;
                        if (string.IsNullOrEmpty(tag)) continue;
                        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) english = tag;
                        else if (other == null) other = tag;
                    }
                }
                catch (Exception) { } // OCR component missing: "no languages", never an exception at a caller
                return english ?? other;
            }
        }

        static OcrEngine EngineFor(string tag)
        {
            lock (EngineCache)
                if (EngineCache.TryGetValue(tag, out var cached)) return cached;

            OcrEngine engine = null;
            try
            {
                // No TryCreateFromUserProfileLanguages fallback: a missing language must stay "not available".
                // Measured, the English engine reads a Hindi screenshot as text-shaped garbage.
                var language = new Language(tag);
                if (OcrEngine.IsLanguageSupported(language)) engine = OcrEngine.TryCreateFromLanguage(language);
            }
            catch (Exception) { } // malformed tag counts as "not installed"

            if (engine != null) lock (EngineCache) EngineCache[tag] = engine;
            return engine;
        }

        static async Task<(string text, int words)> Recognize(byte[] png, OcrEngine engine)
        {
            using IRandomAccessStream stream = new MemoryStream(png, writable: false).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = ScaleFor(decoder.PixelWidth, decoder.PixelHeight);

            using var bitmap = transform == null
                ? await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                : await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

            var result = await engine.RecognizeAsync(bitmap);
            int words = 0;
            foreach (var line in result.Lines) words += line.Words.Count;
            return (result.Text, words);
        }

        /// <summary>
        /// Null when the image fits the engine as-is. Downscaling is a guard, not an optimisation: anything over
        /// MaxImageDimension (10,000) makes RecognizeAsync throw, and Clip accepts up to 16,384 per side.
        /// </summary>
        static BitmapTransform ScaleFor(uint width, uint height)
        {
            if (width == 0 || height == 0) return null;
            double scale = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(width, height));
            double pixels = (double)width * height * scale * scale;
            if (pixels > MaxOcrPixels) scale *= Math.Sqrt(MaxOcrPixels / pixels);
            if (scale >= 1.0) return null;
            return new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant
            };
        }

        /// <summary>
        /// The only caller of <see cref="Recognize"/> in the process: awaiting each job before taking the next
        /// is what enforces "one RecognizeAsync at a time".
        /// </summary>
        static async Task ConsumeAsync()
        {
            while (await Queue.WaitToReadAsync().ConfigureAwait(false))
            {
                while (Queue.TryDequeue(out var job))
                {
                    try { await RunAsync(job).ConfigureAwait(false); }
                    catch (Exception) { } // the only OCR consumer must survive any single image
                }
            }
        }

        static async Task RunAsync(Job job)
        {
            var result = await TryReadNowAsync(job.Png, job.Language).ConfigureAwait(false);

            if (job.Reply != null)
            {
                // A direct request reports its status to the awaiting caller, failures included.
                job.Reply.TrySetResult(result);
                return;
            }

            if (result.Status != OcrStatus.Ok) return;
            try { job.Write(job.ItemId, result.Text); }
            catch (Exception) { } // the image row is already stored; OCR text is optional
        }

        /// <summary>One read, on the consumer. Never throws: every outcome is a status.</summary>
        static async Task<OcrResult> TryReadNowAsync(byte[] png, string language)
        {
            if (png == null || png.Length == 0) return new OcrResult(OcrStatus.Failed);

            string tag = string.IsNullOrWhiteSpace(language) ? DefaultLanguageTag : language;
            if (tag == null) return new OcrResult(OcrStatus.LanguageNotAvailable);

            OcrEngine engine = EngineFor(tag);
            if (engine == null) return new OcrResult(OcrStatus.LanguageNotAvailable);

            try
            {
                var (text, words) = await Recognize(png, engine).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(text)
                    ? new OcrResult(OcrStatus.NoText) // unreadable image: the engine reports no text, no error
                    : new OcrResult(OcrStatus.Ok, text, words);
            }
            catch (Exception)
            {
                // Undecodable or oversized input must never take down capture; the picture is still the clip.
                return new OcrResult(OcrStatus.Failed);
            }
        }

        /// <summary>
        /// Reports an item the bounded queue dropped. A fire-and-forget capture needs nothing; a direct
        /// request must still be answered or the editor waits on it forever. Must not throw — the channel
        /// calls this from inside the producer's enqueue (measured), where an exception would escape.
        /// </summary>
        static void Drop(Job job) => job.Reply?.TrySetResult(new OcrResult(OcrStatus.Failed));

        /// <summary>One queued read: a capture to enrich, or a direct request waiting on <see cref="Reply"/>.</summary>
        readonly struct Job
        {
            public Job(long itemId, byte[] png, Action<long, string> write, TaskCompletionSource<OcrResult> reply, string language)
            {
                ItemId = itemId;
                Png = png;
                Write = write;
                Reply = reply;
                Language = language;
            }

            public long ItemId { get; }
            public byte[] Png { get; }
            public Action<long, string> Write { get; }
            public TaskCompletionSource<OcrResult> Reply { get; }
            public string Language { get; }
        }

        /// <summary>
        /// Stops the queue: no new image is accepted, and whatever was already queued is still read. A capture
        /// committed during shutdown therefore never throws — it is either enriched or quietly dropped.
        /// The queue is process-wide, so this ends OCR for the process; that is exactly the app's exit path
        /// (CaptureService.Dispose is only reached on real exit) and it is why a second call must be safe.
        /// </summary>
        public void Dispose() => Queue.Complete(); // idempotent: a second exit path must not throw
    }
}
