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
        const int SnapshotAfterMs = 5000;     // a freeze this long gets one process dump per run
        internal const int SnapshotTooLongMs = 60_000; // a dump this slow spanned sleep or a stuck writer, not the freeze
        const int MemEveryMs = 60_000;        // [mem] heartbeat interval
        const int PausedGapMs = 1500;         // this thread waits 100 ms at a time: a longer gap means the whole app was paused
        const string DumpName = "freeze.dmp"; // overwritten, never accumulates

        /// <summary>A dump this slow spanned sleep or a stuck writer, not the freeze; the file is discarded.</summary>
        internal static bool SnapshotTooSlow(long dumpMs) => dumpMs >= SnapshotTooLongMs;

        /// <summary>Keep the dump file only when the write succeeded and finished in time.</summary>
        internal static bool KeepSnapshot(bool ok, long dumpMs) => ok && !SnapshotTooSlow(dumpMs);

        /// <summary>One dump attempt per run: a failed or slow attempt must never repeat and freeze the app again.</summary>
        internal static bool ShouldSnapshot(bool attempted, bool hasProbe, long blockedMs) =>
            !attempted && hasProbe && blockedMs >= SnapshotAfterMs;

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

        /// <summary>The explicit <see cref="Step"/> label on the UI thread, if any; a freeze line names it first.</summary>
        static volatile string _uiActivity;
        static IFreezeProbe _probe;
        static bool _snapshotAttempted; // one dump attempt per app run, across on/off switches

        /// <summary>The dispatcher operation running on the UI thread (set by the probe's dispatcher hooks); null between operations.</summary>
        public static volatile string UiOperation;

        /// <summary>
        /// Windows/WPF readings the watchdog adds to freeze lines. Implemented in Interop (FreezeProbe) so this file stays
        /// plain BCL. Every member is called from the watchdog thread and must never wait on the UI thread.
        /// </summary>
        public interface IFreezeProbe
        {
            /// <summary>Hooks (or unhooks) the UI dispatcher so <see cref="UiOperation"/> names the running operation.</summary>
            void Track(bool on);
            /// <summary>This process's page-fault count (soft + hard), cumulative.</summary>
            long PageFaults();
            /// <summary>Short system memory state for a freeze line.</summary>
            string SystemState();
            /// <summary>Whether the WebView2 browser window is pumping messages; empty when unknown.</summary>
            string Browser();
            /// <summary>The [mem] heartbeat line body.</summary>
            string Memory();
            /// <summary>Writes a minidump of this process to <paramref name="path"/>; returns "N MB, took M ms" or the failure reason.</summary>
            string WriteDump(string path, out bool ok);
        }

        /// <summary>What the UI thread is doing: a Step label, else the dispatcher operation, else it is outside any operation.</summary>
        static string UiActivity() => _uiActivity ?? UiOperation ?? "outside dispatcher (native message loop)";

        /// <summary>Cheap "is diagnostics on" check, so callers can skip building a message nobody will log.</summary>
        public static bool Enabled => _running;

        /// <summary>The logs folder (data folder\logs); the tray's "Open logs folder" opens it.</summary>
        public static string Folder { get; private set; }

        /// <summary>Called once at startup; <paramref name="enabled"/> is the saved on/off choice.</summary>
        public static void Start(string dataDir, int uiThreadId, Action<Action> pingUi, bool enabled, IFreezeProbe probe = null)
        {
            Folder = Path.Combine(dataDir, "logs");
            _path = Path.Combine(Folder, "diag.log");
            _pingUi = pingUi;
            _uiThreadId = uiThreadId;
            _probe = probe;
            SetEnabled(enabled);
        }

        /// <summary>Turns logging on or off at once; off stops the writer and the watchdog threads.</summary>
        public static void SetEnabled(bool on)
        {
            if (_path == null || on == _running) return;
            if (!on)
            {
                Write("diag", "logging turned off");
                _probe?.Track(false);
                _running = false;
                _generation++;
                Wake.Set(); // the writer flushes that last line, then exits
                DeleteDumps(Folder, _ => true); // a dump holds private memory (copied clips): off means gone
                return;
            }
            try { Directory.CreateDirectory(Folder); }
            catch (Exception) { return; } // no writable folder: the app runs without diagnostics
            DeleteOldDumps(Folder, DateTime.UtcNow);
            int generation = ++_generation;
            _running = true;
            _probe?.Track(true);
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

        /// <summary>Blocked time from a ping posted at <paramref name="postedAt"/> to the UI answer; never negative.</summary>
        internal static long BlockedMs(long postedAt, long answeredAt) =>
            answeredAt <= postedAt ? 0 : (long)Stopwatch.GetElapsedTime(postedAt, answeredAt).TotalMilliseconds;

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
            long nextMem = 0;
            // A fresh event per ping: a late Set from an earlier ping must never answer a newer one.
            while (_running && generation == _generation)
            {
                Thread.Sleep(250);
                try { if (!WatchOnce(generation, ref nextMem)) return; }
                catch (Exception ex) { ProbeFailed(ex); } // a diagnostics failure must never end this thread's loop or the process
            }
        }

        /// <summary>One ping round; false when the dispatcher is gone or this generation was replaced.</summary>
        static bool WatchOnce(int generation, ref long nextMem)
        {
            if (_probe != null && Stopwatch.GetTimestamp() >= nextMem)
            {
                nextMem = Stopwatch.GetTimestamp() + Stopwatch.Frequency * MemEveryMs / 1000; // first: a failing probe is not retried every tick
                try { Write("mem", _probe.Memory()); }
                catch (Exception ex) { ProbeFailed(ex); } // reading memory counters is optional detail
            }
            var answered = new ManualResetEventSlim(false);
            long faults = 0;
            try { faults = _probe?.PageFaults() ?? 0; }
            catch (Exception ex) { ProbeFailed(ex); } // freeze detection still works without the fault count
            long start = Stopwatch.GetTimestamp(), answeredAt = 0;
            // The UI thread stamps its own answer: the blocked time stays exact even while this thread was busy writing a dump.
            try { _pingUi(() => { answeredAt = Stopwatch.GetTimestamp(); answered.Set(); }); }
            catch (Exception) { return false; } // dispatcher shut down: nothing left to watch
            // Measure from when the ping was posted: a watchdog preempted before BeginInvoke is not a UI freeze.
            start = Stopwatch.GetTimestamp();
            if (answeredAt != 0 && answeredAt <= start) return true; // answered while the ping was being posted
            if (answered.Wait(FreezeLogMs)) return true;
            string during = UiActivity();
            long nextReport = 2000, lastLook = start;
            bool dumped = false; // one attempt per freeze: a fast failure must not spin dumps, a later freeze may try again
            while (true)
            {
                bool done = answered.Wait(100);
                // Sleep/standby suspends every thread, this one too: that pause is not a UI freeze and must not take the
                // dump. Checked even when answered: on wake the UI thread answers in the same instant this one resumes.
                if (Ms(lastLook) >= PausedGapMs)
                {
                    Write("FREEZE", $"not counted: the whole app was paused {Ms(lastLook) / 1000} s (computer asleep or in standby)");
                    return true;
                }
                lastLook = Stopwatch.GetTimestamp();
                if (done) break;
                if (generation != _generation) return false;
                if (!dumped && ShouldSnapshot(_snapshotAttempted, _probe != null, Ms(start)))
                {
                    dumped = true;
                    _snapshotAttempted = true; // mark before the slow call: one attempt per run, even if it hangs or fails
                    string dump = Path.Combine(Folder, DumpName), now = UiActivity();
                    bool ok = false;
                    string result;
                    long dumpStart = Stopwatch.GetTimestamp();
                    try { result = _probe.WriteDump(dump, out ok); }
                    catch (Exception ex) { result = $"{ex.GetType().Name}: {ex.Message}"; } // a dump failure must not stop the watchdog
                    long dumpMs = Ms(dumpStart);
                    if (SnapshotTooSlow(dumpMs))
                    {
                        try { File.Delete(dump); }
                        catch (IOException) { } // the dump file can still be locked by the writer
                        catch (UnauthorizedAccessException) { } // same: a locked dump must not stop the watchdog
                        Write("FREEZE", $"snapshot discarded because it took too long: {dumpMs} ms");
                    }
                    else
                    {
                        Write("FREEZE", KeepSnapshot(ok, dumpMs) ? $"snapshot written: {dump}, {result} (during {now})" : $"snapshot failed: {result}");
                    }
                    if (generation != _generation) DeleteDumps(Folder, _ => true); // switched off while it was being written
                    lastLook = Stopwatch.GetTimestamp(); // the dump's own seconds are not a pause
                    continue; // the dump took seconds: re-check the answer before reporting the freeze as still running
                }
                if (Ms(start) < nextReport) continue;
                Write("FREEZE", $"UI thread still frozen after {Ms(start)} ms (during {during}, now {UiActivity()}){Context(faults)}");
                nextReport += 2000;
            }
            long blocked = BlockedMs(start, answeredAt);
            Write("FREEZE", $"UI thread blocked {blocked} ms (during {during}){Context(faults)}");
            return true;
        }

        static int _probeFailures;

        /// <summary>A probe that throws is logged once per run; the watchdog carries on without that detail.</summary>
        static void ProbeFailed(Exception ex)
        {
            if (Interlocked.Increment(ref _probeFailures) == 1) Write("diag", $"probe failed (reported once): {ex.GetType().Name}: {ex.Message}");
        }

        /// <summary>System memory, this process's page faults since the freeze began and the browser's state: paging stall vs blocking call.</summary>
        static string Context(long faultsAtStart)
        {
            if (_probe == null) return "";
            try
            {
                string browser = _probe.Browser();
                return $" | {_probe.SystemState()}, page faults +{_probe.PageFaults() - faultsAtStart}{(browser.Length > 0 ? ", " + browser : "")}";
            }
            catch (Exception ex) { ProbeFailed(ex); return ""; } // the freeze line is still written, just without the extras
        }

        /// <summary>Freeze dumps hold private memory, so ones older than 2 days are removed when logging starts; the current one is overwritten anyway.</summary>
        internal static void DeleteOldDumps(string folder, DateTime nowUtc) =>
            DeleteDumps(folder, file => nowUtc - file.LastWriteTimeUtc > TimeSpan.FromDays(2));

        static void DeleteDumps(string folder, Func<FileInfo, bool> when)
        {
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.dmp"))
                    if (when(file)) file.Delete();
            }
            catch (IOException) { } // a dump open in a debugger stays until next start; harmless
            catch (UnauthorizedAccessException) { } // same: cleanup must never stop logging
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
