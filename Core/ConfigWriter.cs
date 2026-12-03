using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Clip.Core
{
    /// <summary>
    /// The one writer of config.json. Callers hand in a private snapshot taken on their own thread at request
    /// time; writes run one at a time on a worker, and when several requests pile up only the newest is
    /// written, so an older snapshot can never land after a newer one. Every request's task completes when a
    /// write that covers it (its own or a newer snapshot) has finished, or faults with that write's error.
    /// </summary>
    internal sealed class ConfigWriter
    {
        readonly Action<Config> _write;
        readonly object _gate = new object();
        Config _latest;
        List<TaskCompletionSource> _waiters = new List<TaskCompletionSource>();
        bool _running;
        Task _idle = Task.CompletedTask;

        /// <summary>Completes when every write queued so far has run (success or failure).</summary>
        public Task Idle { get { lock (_gate) return _idle; } }

        public ConfigWriter(Action<Config> write) { _write = write; }

        public Task Enqueue(Config snapshot)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _latest = snapshot;
                _waiters.Add(done);
                if (!_running) { _running = true; _idle = Task.Run(Drain); }
            }
            return done.Task;
        }

        void Drain()
        {
            while (true)
            {
                Config next;
                List<TaskCompletionSource> batch;
                lock (_gate)
                {
                    if (_latest == null) { _running = false; return; }
                    next = _latest;
                    batch = _waiters;
                    _latest = null;
                    _waiters = new List<TaskCompletionSource>();
                }
                Exception error = null;
                try { _write(next); }
                catch (Exception ex) { error = ex; } // handed to every waiter of this batch, below
                foreach (var w in batch)
                {
                    if (error == null) w.SetResult(); else w.SetException(error);
                }
            }
        }
    }
}
