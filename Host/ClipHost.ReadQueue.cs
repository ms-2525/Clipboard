using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Clip.Core;

namespace Clip.Host
{
    /// <summary>
    /// Which waiting read runs next. A tab switch must never sit behind thumbnails or a stale search, so the
    /// reader takes the lowest lane that has work; inside a lane the order is first come, first served.
    /// </summary>
    internal enum ReadLane
    {
        /// <summary>init, getItems, and the small post-copy reads: the user is looking at an empty or stale list.</summary>
        List = 0,
        /// <summary>getItem / getItemPreview: a body for a row, an editor or a paste.</summary>
        Body = 1,
        /// <summary>A typed or tag search: seconds at worst, and replaced by the next keystroke.</summary>
        Search = 2,
        /// <summary>getThumb / getImage / getImagePreview: pixels that fill in whenever the reader is free.</summary>
        Blob = 3
    }

    /// <summary>
    /// One thread per queue, so a queue holds at most one bridge read connection at a time and a burst of
    /// searches cannot pile connections up. Jobs wait in <see cref="ReadLane"/> order. A job must never touch
    /// ClipboardStore, the UI-thread <see cref="MetaReader"/> or any WPF object.
    /// </summary>
    internal sealed class ReadQueue : IDisposable
    {
        sealed class Job
        {
            public string Name;
            public string Key;
            public long Queued;
            public Action Run;
            public Action Replaced;
        }

        readonly LinkedList<Job>[] _lanes =
        {
            new LinkedList<Job>(), new LinkedList<Job>(), new LinkedList<Job>(), new LinkedList<Job>()
        };
        readonly object _gate = new object();
        readonly Thread _thread;
        bool _closed;

        public ReadQueue(string threadName = "Clip bridge reads")
        {
            _thread = new Thread(Run) { IsBackground = true, Name = threadName };
            _thread.Start();
        }

        public void Post(Action job) => Post("read", ReadLane.List, job);

        /// <summary>
        /// Queues a named read; one log line when it waited or ran long enough to be felt. A job with a
        /// <paramref name="key"/> replaces a still-waiting job of the same lane and key: the older one is never
        /// run, <paramref name="replaced"/> answers it instead (its caller already has a newer request out).
        /// </summary>
        public void Post(string name, ReadLane lane, Action job, string key = null, Action replaced = null)
        {
            var entry = new Job { Name = name, Key = key, Queued = Stopwatch.GetTimestamp(), Run = job, Replaced = replaced };
            Job dropped = null;
            lock (_gate)
            {
                if (_closed) return; // shutting down: the browser has no reader left
                var waiting = _lanes[(int)lane];
                if (key != null)
                {
                    for (var node = waiting.First; node != null; node = node.Next)
                    {
                        if (node.Value.Key != key) continue;
                        dropped = node.Value;
                        waiting.Remove(node);
                        break;
                    }
                }
                waiting.AddLast(entry);
                Monitor.Pulse(_gate);
            }
            if (dropped != null)
            {
                DiagLog.Write("reads", $"{dropped.Name}: replaced by a newer request after {DiagLog.Ms(dropped.Queued)} ms");
                try { dropped.Replaced?.Invoke(); }
                catch (Exception) { } // the reply path is best effort; the newer request still runs
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _closed = true;
                Monitor.PulseAll(_gate);
            }
        }

        Job Next()
        {
            lock (_gate)
            {
                while (true)
                {
                    foreach (var lane in _lanes)
                    {
                        if (lane.Count == 0) continue;
                        var job = lane.First.Value;
                        lane.RemoveFirst();
                        return job;
                    }
                    if (_closed) return null;
                    Monitor.Wait(_gate);
                }
            }
        }

        void Run()
        {
            Job job;
            while ((job = Next()) != null)
            {
                try
                {
                    long waited = DiagLog.Ms(job.Queued);
                    long start = Stopwatch.GetTimestamp();
                    job.Run();
                    long ran = DiagLog.Ms(start);
                    if (waited + ran >= 50) DiagLog.Write("reads", $"{job.Name}: waited {waited} ms in queue, ran {ran} ms");
                }
                catch (Exception) { } // each job reports its own failure; the only reader thread must survive
            }
        }
    }
}
