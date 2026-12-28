using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Clip.Interop;

namespace Clip.Core
{
    /// <summary>
    /// Clipboard capture. A dedicated STA thread with its own message loop owns the debounce, one raw clipboard session,
    /// Excel's COM guard, PNG/thumbnail/hash work, the store write, OCR and the events: Captured/Skipped then Partial/CorruptionRecovered.
    /// </summary>
    internal sealed partial class CaptureService : IDisposable
    {
        readonly ClipboardStore _store;
        readonly Config _cfg;
        ClipboardListener _listener;
        readonly OcrService _ocr = new OcrService();
        readonly Thread _thread;
        Dispatcher _cap;
        DispatcherTimer _debounce;
        volatile uint _suppressed;
        /// <summary>When the latest clipboard change arrived; the stored line reports copy-to-saved time from it.</summary>
        long _changedAt;
        /// <summary>Bumped by every real clipboard change: a capture that sees it move has been superseded.</summary>
        int _generation;
        /// <summary>Last clipboard sequence number handled; repeated listener notifications for it are one copy.</summary>
        uint _lastSeq;
        /// <summary>Foreground window when the latest new clipboard sequence arrived; source monitor is resolved from it.</summary>
        IntPtr _sourceHwnd;
        /// <summary>Source-monitor snapshot taken on the capture thread at the start of Capture(), before any clipboard read.</summary>
        MonitorPlacement.Monitor _sourceMonitor;
        volatile bool _stopping;
        /// <summary>One capture deferred for a clipboard writer is re-checked every debounce tick until the write window ends.</summary>
        bool _deferredForWrite;

        /// <summary>A copy was stored. The bitmap (image copies only) is the toast preview, frozen and already at toast size.</summary>
        public event Action<ClipboardItem, BitmapSource> Captured;

        /// <summary>A copy was deliberately not stored; the text says why and always says it was NOT saved.</summary>
        public event Action<string> Skipped;

        /// <summary>A copy was saved, but some formats/text were not kept; raised after Captured/Skipped so the warning card is last.</summary>
        public event Action<string> Partial;

        /// <summary>A mid-session database recovery finished; always raised after Captured/Skipped and Partial for that save.</summary>
        public event Action CorruptionRecovered;

        const int DebounceMs = 100;
        const double BytesPerMb = 1048576.0;

        public CaptureService(ClipboardStore store, Config cfg)
        {
            _store = store;
            _cfg = cfg;
            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                _cap = Dispatcher.CurrentDispatcher;
                // Apps publish their formats in several SetClipboardData calls; reading inline can catch a half-populated clipboard.
                _debounce = new DispatcherTimer(DispatcherPriority.Normal, _cap) { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
                _debounce.Tick += (s, e) => { _debounce.Stop(); RunCapture(); };
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "Clip capture" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();
        }

        /// <summary>
        /// Starts listening for clipboard changes on the UI thread. Call only after every capture event is
        /// subscribed, so an early copy still reaches the page and toast; safe to call again or after Dispose.
        /// </summary>
        public void Start()
        {
            if (_listener != null || _stopping) return;
            // The listener window stays on the calling (UI) thread: it only counts the change and posts to the capture thread.
            _listener = new ClipboardListener();
            _listener.Changed += OnChanged;
        }

        /// <summary>Our own paste produced this sequence number; never capture it back.</summary>
        public void Suppress(uint seq) => _suppressed = seq;

        /// <summary>Clipboard change: count it and (re)start the debounce on the capture thread, so a burst collapses into one read.</summary>
        internal void OnChanged()
        {
            uint seq = NativeMethods.GetClipboardSequenceNumber();
            if (_suppressed != 0 && seq == _suppressed) return;
            // The listener can fire several times for one clipboard update (log: 16 lines for seq 4862 after a
            // freeze). Only a new sequence number is a new copy; repeats must not restart the debounce or supersede it.
            if (!CaptureSequence.IsNew(ref _lastSeq, seq)) return;
            _changedAt = Stopwatch.GetTimestamp();
            _sourceHwnd = NativeMethods.GetForegroundWindow();
            Interlocked.Increment(ref _generation);
            DiagLog.Write("capture", $"clipboard changed (seq {seq})");
            try { _cap.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); })); }
            catch (InvalidOperationException) { } // shutting down: nothing left to capture
        }

        bool Superseded(int generation) => _stopping || generation != Volatile.Read(ref _generation);

        /// <summary>Yields to a clipboard write and retries after the next debounce tick; force retries even when it already cleared.</summary>
        bool DeferForWrite(bool force = false)
        {
            if (!force && !ClipboardPriority.WriteWaiting) { _deferredForWrite = false; return false; }
            if (!_deferredForWrite)
            {
                _deferredForWrite = true;
                DiagLog.Write("capture", "deferred: a paste needs the clipboard");
            }
            _debounce.Start();
            return true;
        }

        bool OpenWithBackoff(int generation)
        {
            for (int attempt = 0; ; attempt++)
            {
                // A paste/copy is waiting to write the clipboard: let it go first instead of holding the clipboard open.
                if (DeferForWrite()) return false;
                if (ClipboardFormats.TryOpen()) return true;
                int delay = CaptureRetry.DelayMs(attempt);
                if (delay < 0)
                {
                    DiagLog.Write("capture", "clipboard stayed busy for the whole backoff window");
                    Skipped?.Invoke("This copy was not saved: another app kept the clipboard busy. Copy it again.");
                    return false;
                }
                Thread.Sleep(delay);
                if (Superseded(generation)) return false;
            }
        }

        public void Dispose()
        {
            _stopping = true;
            if (_listener != null)
            {
                _listener.Changed -= OnChanged;
                _listener.Dispose();
                _listener = null;
            }
            try { _cap.InvokeShutdown(); } catch (InvalidOperationException) { } // already stopped
            // The caller disposes the store after this returns: join so no write is in flight (a read in a sleep ends within 550 ms).
            _thread.Join(3000);
            _ocr.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        static extern int CountClipboardFormats();
    }
}
