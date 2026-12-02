using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Clip.Core
{
    /// <summary>
    /// Always-on diagnostic log (logs\diag.log in the data folder). A call only formats one line and enqueues it;
    /// one background thread writes to disk every half second, so logging never makes the UI wait on the disk.
    /// A watchdog thread pings the UI thread and records every freeze with what the UI thread was doing.
    /// Switched off (tray menu or Settings), both threads exit and every call returns at once.
    /// </summary>
    public static class DiagLog
    {
        const long MaxFileBytes = 15L * 1024 * 1024; // per file
        const int MaxFiles = 3;                      // diag.log, diag.1.log, diag.2.log: never more than 45 MB on disk
        const int MaxQueued = 20_000;        // a runaway caller drops lines instead of growing memory
        const int FreezeLogMs = 100;          // UI answer slower than this is a visible hitch

        static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();
        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static string _path;
        /// <summary>Queues an action on the UI thread at top priority; the watchdog times how long it waits.</summary>
        static Action<Action> _pingUi;
        static volatile bool _running;
        /// <summary>Bumped on every on/off switch: a thread from an older generation exits instead of doubling up.</summary>
        static volatile int _generation;
        static int _uiThreadId = -1;
        static int _dropped;

        /// <summary>What the UI thread is doing right now; a freeze line names it.</summary>
        static volatile string _uiActivity = "idle";

        /// <summary>The logs folder (data folder\logs); the tray's "Open logs folder" opens it.</summary>
        public static string Folder { get; private set; }

        /// <summary>Called once at startup; <paramref name="enabled"/> is the saved on/off choice.</summary>
        public static void Start(string dataDir, int uiThreadId, Action<Action> pingUi, bool enabled)
        {
            Folder = Path.Combine(dataDir, "logs");
            _path = Path.Combine(Folder, "diag.log");
            _pingUi = pingUi;
            _uiThreadId = uiThreadId;
            SetEnabled(enabled);
        }

        /// <summary>Turns logging on or off at once; off stops the writer and the watchdog threads.</summary>
        public static void SetEnabled(bool on)
        {
            if (_path == null || on == _running) return;
            if (!on)
            {
                Write("diag", "logging turned off");
                _running = false;
                _generation++;
                Wake.Set(); // the writer flushes that last line, then exits
                return;
            }
            try { Directory.CreateDirectory(Folder); }
            catch (Exception) { return; } // no writable folder: the app runs without diagnostics
            int generation = ++_generation;
            _running = true;
            new Thread(() => WriteLoop(generation)) { IsBackground = true, Name = "Clip diag log", Priority = ThreadPriority.BelowNormal }.Start();
            new Thread(() => WatchLoop(generation)) { IsBackground = true, Name = "Clip UI watchdog" }.Start();
            Write("diag", "logging turned on");
        }

        /// <summary>Enqueue one line. Cost: one string format, no I/O, no lock.</summary>
        public static void Write(string area, string message)
        {
            if (!_running) return;
            if (Queue.Count > MaxQueued) { Interlocked.Increment(ref _dropped); return; }
            Queue.Enqueue($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} t{Environment.CurrentManagedThreadId,-3} [{area}] {message}");
        }

        /// <summary>Milliseconds since a <see cref="Stopwatch.GetTimestamp"/> value, rounded for the log.</summary>
        public static long Ms(long startTimestamp) => (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

        /// <summary>
        /// Times a block: <c>using var _ = DiagLog.Step("toast", "show", 0);</c>. On the UI thread it also names the
        /// activity the freeze watchdog reports. Logs when the block took at least <paramref name="logOverMs"/>.
        /// </summary>
        public static StepScope Step(string area, string what, long logOverMs = 0) => new StepScope(area, what, logOverMs);

        public readonly struct StepScope : IDisposable
        {
            readonly string _area, _what, _previous;
            readonly long _start, _logOverMs;
            readonly bool _onUi;

            internal StepScope(string area, string what, long logOverMs)
            {
                _area = area; _what = what; _logOverMs = logOverMs;
                _start = Stopwatch.GetTimestamp();
                _onUi = Environment.CurrentManagedThreadId == _uiThreadId;
                _previous = _onUi ? _uiActivity : null;
                if (_onUi) _uiActivity = area + ":" + what;
            }

            public void Dispose()
            {
                if (_area == null) return;
                if (_onUi) _uiActivity = _previous;
                long ms = Ms(_start);
                if (ms >= _logOverMs) Write(_area, $"{_what} took {ms} ms");
            }
        }

        /// <summary>
        /// Pings the UI dispatcher 4x a second at the highest priority from a background thread. An answer later than
        /// <see cref="FreezeLogMs"/> is logged as a freeze with the UI activity seen when it began; a freeze still running
        /// is re-logged every 2 s so a hard hang ("Not Responding") is visible even if the app is killed.
        /// </summary>
        static void WatchLoop(int generation)
        {
            // A fresh event per ping: a late Set from an earlier ping must never answer a newer one.
            while (_running && generation == _generation)
            {
                Thread.Sleep(250);
                var answered = new ManualResetEventSlim(false);
                long start = Stopwatch.GetTimestamp();
                try { _pingUi(answered.Set); }
                catch (Exception) { return; } // dispatcher shut down: nothing left to watch
                if (answered.Wait(FreezeLogMs)) continue;
                string during = _uiActivity;
                long nextReport = 2000;
                while (!answered.Wait(100))
                {
                    if (generation != _generation) return;
                    if (Ms(start) < nextReport) continue;
                    Write("FREEZE", $"UI thread still frozen after {Ms(start)} ms (during {during}, now {_uiActivity})");
                    nextReport += 2000;
                }
                Write("FREEZE", $"UI thread blocked {Ms(start)} ms (during {during})");
            }
        }

        /// <summary>Writes what is queued now; called on exit so the last lines before a shutdown are kept.</summary>
        public static void Flush()
        {
            if (!_running) return;
            Wake.Set();
            Thread.Sleep(50);
        }

        /// <summary>Oldest file deleted, each older one shifted up, then a fresh diag.log starts.</summary>
        internal static void Rotate(string folder)
        {
            string Numbered(int n) => Path.Combine(folder, $"diag.{n}.log");
            File.Delete(Numbered(MaxFiles - 1));
            for (int i = MaxFiles - 2; i >= 1; i--)
                if (File.Exists(Numbered(i))) File.Move(Numbered(i), Numbered(i + 1));
            File.Move(Path.Combine(folder, "diag.log"), Numbered(1));
        }

        static void WriteLoop(int generation)
        {
            var sb = new StringBuilder();
            while (true)
            {
                Wake.WaitOne(500);
                // Switched off (or replaced): flush what is queued, then this thread ends.
                bool last = generation != _generation;
                int dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0) sb.Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [diag] {dropped} lines dropped (queue full)").AppendLine();
                while (Queue.TryDequeue(out var line)) sb.AppendLine(line);
                if (sb.Length == 0) { if (last) return; continue; }
                try
                {
                    var info = new FileInfo(_path);
                    if (info.Exists && info.Length > MaxFileBytes) Rotate(Folder);
                    File.AppendAllText(_path, sb.ToString());
                }
                catch (IOException) { } // log file locked by a viewer: these lines are lost, the app is not
                catch (UnauthorizedAccessException) { } // same: diagnostics must never take the app down
                sb.Clear();
                if (last) return;
            }
        }
    }
}
