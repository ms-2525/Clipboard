using System;
using System.Threading;
using System.Threading.Tasks;

namespace Clip.Core
{
    /// <summary>
    /// The one owner of the Startup-shortcut state. Windows shell COM costs 0.5 s+ per read and seconds per write
    /// on a slow laptop, so every read and write runs on ONE serialized background queue (the tray click and a
    /// Settings save can never interleave) and each result updates <see cref="Known"/>, which the UI can show
    /// instantly. The IO is injected so the ordering and the Known rules are testable without the shell.
    /// </summary>
    public sealed class AutostartLane
    {
        const long SlowStepMs = 50;

        readonly Func<bool> _read;
        readonly Func<bool, bool> _write;
        readonly object _gate = new object();
        Task _tail = Task.CompletedTask;
        int _known = -1; // -1 unknown, 0 off, 1 on

        public AutostartLane(Func<bool> read, Func<bool, bool> write)
        {
            _read = read;
            _write = write;
        }

        /// <summary>The last value any read or successful write saw; null until the first one. Never blocks.</summary>
        public bool? Known
        {
            get { int k = Volatile.Read(ref _known); return k < 0 ? (bool?)null : k == 1; }
        }

        /// <summary>Reads the shortcut on the calling thread (call from the lane) and records it as Known.</summary>
        public bool Read()
        {
            using (DiagLog.Step("autostart", "read", SlowStepMs))
            {
                bool on = _read();
                Volatile.Write(ref _known, on ? 1 : 0);
                return on;
            }
        }

        /// <summary>Writes the shortcut on the calling thread (call from the lane); Known changes only when it worked.</summary>
        public bool Write(bool enable)
        {
            using (DiagLog.Step("autostart", "write", SlowStepMs))
            {
                bool ok = _write(enable);
                if (ok) Volatile.Write(ref _known, enable ? 1 : 0);
                return ok;
            }
        }

        /// <summary>Queues <paramref name="work"/> after every earlier lane job; a throwing job does not stop the next.</summary>
        public Task<T> Run<T>(Func<T> work)
        {
            lock (_gate)
            {
                var job = _tail.ContinueWith(_ => work(), TaskScheduler.Default);
                _tail = job;
                return job;
            }
        }

        public Task<bool> ReadAsync() => Run(Read);

        public Task<bool> WriteAsync(bool enable) => Run(() => Write(enable));

        /// <summary>
        /// One atomic lane job for a settings save: read the disk fresh, write only when the request differs
        /// (<see cref="Autostart.NeedsWrite"/>). <c>On</c> is what is true afterwards; a failed write leaves it at the disk value.
        /// </summary>
        public Task<(bool OnDisk, bool On, bool Attempted)> SyncAsync(bool? requested) => Run(() =>
        {
            // A patch that does not touch the switch needs no shell COM read: the lane's own Known answers it.
            if (!requested.HasValue && Known is bool known) return (known, known, false);
            bool onDisk = Read();
            if (!Autostart.NeedsWrite(requested, onDisk)) return (onDisk, onDisk, false);
            return (onDisk, Write(requested.Value) ? requested.Value : onDisk, true);
        });
    }
}
