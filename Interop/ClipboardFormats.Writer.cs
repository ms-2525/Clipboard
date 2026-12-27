using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Clip.Core;

namespace Clip.Interop
{
    /// <summary>The dedicated writer STA, its abandonment timeout and cancellation flag.</summary>
    internal static partial class ClipboardFormats
    {
        /// <summary>Set on the writer STA while a call runs: true once the caller abandoned that STA.</summary>
        [ThreadStatic] static Func<bool> _writeCancelled;

        static bool Cancelled() => _writeCancelled?.Invoke() == true;

        // ---- background clipboard writes --------------------------------------------

        /// <summary>
        /// Dedicated STA thread with its own message loop for clipboard WRITES. Raw Win32 clipboard calls and the
        /// old WPF SetDataObject path can block while another app holds the clipboard, so no write may run on the UI
        /// thread (Ctrl+C froze the popup for up to 500 ms). Callers read the DB on a worker, await
        /// <see cref="OnWriterAsync{T}"/> for the write, and marshal the reply back with OnUi.
        /// </summary>
        sealed class WriterHost
        {
            internal readonly Dispatcher Dispatcher;
            internal int Abandoned;

            internal WriterHost(Dispatcher dispatcher) { Dispatcher = dispatcher; }
        }

        static WriterHost _writer;

        static readonly object WriterGate = new object();

        static WriterHost Writer
        {
            get
            {
                var ready = Volatile.Read(ref _writer);
                if (ready != null) return ready;
                lock (WriterGate)
                {
                    if (_writer != null) return _writer;
                    using var started = new ManualResetEventSlim(false);
                    Dispatcher disp = null;
                    var thread = new Thread(() =>
                    {
                        disp = Dispatcher.CurrentDispatcher;
                        started.Set();
                        Dispatcher.Run();
                    })
                    { IsBackground = true, Name = "Clip clipboard writes" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    started.Wait(); // the worker never takes WriterGate, so this cannot deadlock
                    return _writer = new WriterHost(disp);
                }
            }
        }

        /// <summary>Cap for one call on the writer STA: a hostile clipboard owner must not wedge the app forever.</summary>
        internal const int WriterCallTimeoutMs = 8000;

        /// <summary>
        /// Runs a clipboard write on the writer STA and returns its result; never touches the UI thread. A call
        /// that exceeds <paramref name="timeoutMs"/> is reported as a timeout and its STA is abandoned so later
        /// writes start on a fresh thread instead of queueing behind a hung Win32 clipboard call forever. Any call
        /// still queued on that abandoned STA is failed without running its work, so it cannot land a stale write.
        /// </summary>
        internal static async Task<T> OnWriterAsync<T>(Func<T> work, int timeoutMs = WriterCallTimeoutMs)
        {
            var host = Writer;
            var disp = host.Dispatcher;
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new object();
            bool finished = false, abandoned = false;
            try
            {
                _ = disp.BeginInvoke(new Action(() =>
                {
                    if (Volatile.Read(ref host.Abandoned) != 0)
                    {
                        lock (gate) { finished = true; }
                        done.TrySetException(new TimeoutException("The clipboard writer was abandoned."));
                        disp.BeginInvokeShutdown(DispatcherPriority.Background);
                        return;
                    }
                    T result = default;
                    Exception error = null;
                    var previousCancel = _writeCancelled;
                    _writeCancelled = () => Volatile.Read(ref host.Abandoned) != 0;
                    try { result = work(); }
                    catch (Exception ex) { error = ex; }
                    finally { _writeCancelled = previousCancel; }
                    bool shutDown;
                    lock (gate)
                    {
                        finished = true;
                        shutDown = abandoned;
                    }
                    if (error != null) done.TrySetException(error);
                    else done.TrySetResult(result);
                    if (shutDown)
                    {
                        DiagLog.Write("clipboard", "abandoned clipboard writer returned; its STA is shutting down");
                        disp.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }));
            }
            catch (Exception ex) { done.TrySetException(ex); return await done.Task.ConfigureAwait(false); } // shutting down: the caller reports the failure
            var first = await Task.WhenAny(done.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (first == done.Task) return await done.Task.ConfigureAwait(false);
            bool takeOver;
            lock (gate)
            {
                takeOver = !finished;
                if (takeOver)
                {
                    abandoned = true;
                    // Publish under the same gate as finished: a writer returning now sees it before deciding it ran normally.
                    Volatile.Write(ref host.Abandoned, 1);
                }
            }
            if (!takeOver) return await done.Task.ConfigureAwait(false); // work finished just as the timeout fired
            // shortcut: a stuck Win32 call cannot be cancelled; only this STA is abandoned (rare hung clipboard owner).
            lock (WriterGate) { if (ReferenceEquals(_writer, host)) _writer = null; }
            DiagLog.Write("clipboard", $"writer call timed out after {timeoutMs} ms: starting a fresh clipboard writer");
            throw new TimeoutException("The clipboard did not answer in time.");
        }
    }
}
