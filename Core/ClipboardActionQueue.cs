using System;
using System.Threading;
using System.Threading.Tasks;

namespace Clip.Core
{
    /// <summary>
    /// Runs async clipboard actions one at a time, in the order they were requested. A copy must finish before a
    /// later paste writes its own clip, or the paste can inject the wrong clipboard; a failure never stalls the queue.
    /// Enqueue from the UI thread so each action resumes there for replies and show/hide (no locking needed).
    /// </summary>
    internal sealed class ClipboardActionQueue
    {
        Task _tail = Task.CompletedTask;
        int _pending;

        /// <summary>True while any action is queued or running (the global plain-paste hotkey uses this to refuse repeats).</summary>
        public bool Busy => Volatile.Read(ref _pending) > 0;

        public void Enqueue(Func<Task> action)
        {
            Interlocked.Increment(ref _pending);
            _tail = RunAfterAsync(_tail, action);
        }

        /// <summary>Completes when every action requested so far has finished; test seam only.</summary>
        internal Task Idle => _tail;

        async Task RunAfterAsync(Task previous, Func<Task> action)
        {
            try
            {
                // A prior task is caught inside RunAfterAsync; guard the await too so one unexpected fault
                // can never wedge every later clipboard action on the queue.
                try { await previous; }
                catch (Exception ex) { DiagLog.Write("clipboard", $"previous action FAILED: {ex.GetType().Name}: {ex.Message}"); }
                try { await action(); }
                catch (Exception ex)
                {
                    DiagLog.Write("clipboard", $"action FAILED: {ex.GetType().Name}: {ex.Message}");
                }
            }
            finally { Interlocked.Decrement(ref _pending); }
        }
    }
}
