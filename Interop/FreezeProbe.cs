using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Clip.Core;
using Microsoft.Win32.SafeHandles;

namespace Clip.Interop
{
    /// <summary>
    /// The freeze watchdog's eyes (diagnostics only): names the running UI dispatcher operation, reads process and
    /// system memory, says whether the WebView2 browser window still pumps messages, and writes the freeze minidump.
    /// Everything except the dispatcher hooks runs on the watchdog thread and never sends a message to any window.
    /// </summary>
    internal sealed class FreezeProbe : DiagLog.IFreezeProbe
    {
        const int MaxDepth = 8;
        // createdump's "heap" set: native + managed stacks and the GC heap, readable by dotnet-dump analyze and WinDbg.
        const uint DumpFlags = 0x1 /*DataSegs*/ | 0x4 /*HandleData*/ | 0x20 /*UnloadedModules*/ |
            0x40 /*IndirectlyReferencedMemory*/ | 0x200 /*PrivateReadWriteMemory*/ | 0x800 /*FullMemoryInfo*/ |
            0x1000 /*ThreadInfo*/ | 0x40000 /*TokenInformation*/;

        readonly Dispatcher _ui;
        // UI thread only (hook callbacks): running operations, innermost last. Nesting comes from PushFrame / modal pumps.
        readonly DispatcherOperation[] _ops = new DispatcherOperation[MaxDepth];
        readonly string[] _names = new string[MaxDepth];
        readonly Dictionary<(object, DispatcherPriority), string> _nameCache = new Dictionary<(object, DispatcherPriority), string>();
        int _depth;
        bool _tracking;
        static bool s_noFieldAccess;

        // Watchdog thread only: the previous heartbeat's fault count, for a per-second rate.
        long _lastFaults = -1, _lastFaultsAt;

        static IntPtr s_browserHost;
        static int s_browserPid;

        public FreezeProbe(Dispatcher ui) => _ui = ui;

        /// <summary>The shell reports its window and the WebView2 browser process; freeze lines then say whether that browser pumps.</summary>
        public static void WatchBrowser(IntPtr hostHwnd, int browserPid)
        {
            s_browserHost = hostHwnd;
            Volatile.Write(ref s_browserPid, browserPid);
        }

        public void Track(bool on)
        {
            // The operation stack is UI-thread state; a switch from another thread is applied there.
            if (!_ui.CheckAccess()) { _ui.BeginInvoke(new Action(() => Track(on))); return; }
            if (on == _tracking) return;
            _tracking = on;
            var hooks = _ui.Hooks;
            if (on)
            {
                hooks.OperationStarted += OnStarted;
                hooks.OperationCompleted += OnEnded;
                hooks.OperationAborted += OnEnded;
                return;
            }
            hooks.OperationStarted -= OnStarted;
            hooks.OperationCompleted -= OnEnded;
            hooks.OperationAborted -= OnEnded;
            Array.Clear(_ops);
            _depth = 0;
            DiagLog.UiOperation = null;
        }

        void OnStarted(object sender, DispatcherHookEventArgs e)
        {
            if (_depth >= MaxDepth) return; // nested deeper than we keep: not recorded, so its end is ignored too
            string name = Describe(e.Operation);
            _ops[_depth] = e.Operation;
            _names[_depth] = name;
            _depth++;
            DiagLog.UiOperation = name;
        }

        /// <summary>Completed or aborted: pops back to the operation's own level. One we never saw start (hooks installed mid-operation, an aborted one that never ran) is not found and changes nothing.</summary>
        void OnEnded(object sender, DispatcherHookEventArgs e)
        {
            for (int i = _depth - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(_ops[i], e.Operation)) continue;
                for (int k = i; k < MaxDepth; k++) _ops[k] = null;
                _depth = i;
                DiagLog.UiOperation = i > 0 ? _names[i - 1] : null;
                return;
            }
        }

        // The delegate a DispatcherOperation runs is not public; these read WPF's private fields with no reflection cost.
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_method")]
        static extern ref Delegate MethodOf(DispatcherOperation op);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_args")]
        static extern ref object ArgsOf(DispatcherOperation op);
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Tick")]
        static extern ref EventHandler TickOf(DispatcherTimer timer);

        /// <summary>"ShellWindow.&lt;ArmLowMemory&gt;b__12_0 @Background"; computed once per method and priority, then cached.</summary>
        internal string Describe(DispatcherOperation op)
        {
            Delegate work = null;
            object args = null;
            bool timer = false;
            if (!s_noFieldAccess)
            {
                try
                {
                    work = MethodOf(op);
                    args = ArgsOf(op);
                    // A DispatcherTimer queues a shared lambda with itself as the argument: name the Tick handler instead.
                    if ((args as DispatcherTimer ?? work?.Target as DispatcherTimer) is DispatcherTimer t && TickOf(t) is EventHandler tick) { work = tick; timer = true; }
                    else if (args is Delegate inner) work = inner; // SynchronizationContext.Post carries the real work as the argument
                }
                catch (MissingFieldException) { s_noFieldAccess = true; } // a WPF update renamed a field: priority-only names from now on
                catch (Exception) { work = null; args = null; } // a diagnostic read never throws into the dispatcher hook
            }
            // An await continuation posts a shared lambda with the state machine box (or a continuation holding it) as the argument.
            Type box = timer ? null : StateMachineBox(args) ?? StateMachineBox(work?.Target);
            Type other = box == null && !timer && args != null && !(args is Delegate) && args.GetType().Name.EndsWith("Continuation", StringComparison.Ordinal) ? args.GetType() : null;
            object key = box ?? other ?? (object)work?.Method ?? "";
            if (_nameCache.TryGetValue((key, op.Priority), out string name)) return name;
            if (box != null)
            {
                var generic = box.GetGenericArguments();
                Type machine = generic[^1]; // the state machine is the last argument; the first can be the task's TResult
                name = machine.DeclaringType?.Name + "." + machine.Name;
            }
            else if (other != null) name = other.Name;
            else name = work == null ? "operation" : work.Method.DeclaringType?.Name + "." + work.Method.Name;
            name = (timer ? "timer " : "") + name + " @" + op.Priority;
            _nameCache[(key, op.Priority)] = name;
            return name;
        }

        static readonly Dictionary<Type, FieldInfo> s_actionField = new Dictionary<Type, FieldInfo>(); // UI thread only

        static bool IsBox(Type t) => t.IsGenericType && t.Name.StartsWith("AsyncStateMachineBox", StringComparison.Ordinal);

        /// <summary>The async state-machine box type behind an await continuation operand: the box itself, or the one the continuation's m_action targets. Null otherwise; never throws.</summary>
        static Type StateMachineBox(object o)
        {
            try
            {
                if (o == null || o is Delegate) return null;
                Type t = o.GetType();
                if (IsBox(t)) return t;
                if (!t.Name.EndsWith("Continuation", StringComparison.Ordinal)) return null;
                if (!s_actionField.TryGetValue(t, out FieldInfo f))
                {
                    for (Type b = t; b != null && f == null; b = b.BaseType)
                        f = b.GetField("m_action", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    s_actionField[t] = f;
                }
                Type target = (f?.GetValue(o) as Delegate)?.Target?.GetType();
                return target != null && IsBox(target) ? target : null;
            }
            catch (Exception) { return null; } // runtime-private layout changed: fall back to the continuation's type name
        }

        public long PageFaults() => Counters().PageFaultCount;

        public string SystemState()
        {
            var s = Status();
            return $"system available {s.ullAvailPhys >> 20} of {s.ullTotalPhys >> 20} MB, commit {CommitPercent(s)}%";
        }

        public string Memory()
        {
            var c = Counters();
            var s = Status();
            long now = Stopwatch.GetTimestamp();
            string rate = "n/a";
            if (_lastFaults >= 0)
            {
                double seconds = Math.Max(0.001, (now - _lastFaultsAt) / (double)Stopwatch.Frequency);
                rate = $"{(c.PageFaultCount - _lastFaults) / seconds:0}/s";
            }
            _lastFaults = c.PageFaultCount;
            _lastFaultsAt = now;
            return $"working set {(long)c.WorkingSetSize >> 20} MB, private {(long)c.PrivateUsage >> 20} MB, managed heap {GC.GetTotalMemory(false) >> 20} MB, " +
                $"gen2 GCs {GC.CollectionCount(2)} | system available {s.ullAvailPhys >> 20} of {s.ullTotalPhys >> 20} MB ({s.dwMemoryLoad}% load), " +
                $"commit {CommitPercent(s)}% | page faults (soft+hard) {rate}";
        }

        /// <summary>
        /// IsHungAppWindow only reads a flag Windows keeps (no message is sent), so it cannot hang the watchdog. "HUNG"
        /// means the browser's window thread has not pumped for 5 s+ — the cross-process parent/child input stall.
        /// </summary>
        public string Browser()
        {
            IntPtr host = s_browserHost;
            int pid = Volatile.Read(ref s_browserPid);
            if (host == IntPtr.Zero || pid == 0) return "";
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(host, (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint owner);
                if (owner != (uint)pid) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return $"browser {pid} window not found";
            return IsHungAppWindow(found) ? $"browser {pid} window HUNG (not pumping 5 s+)" : $"browser {pid} window responding";
        }

        /// <summary>
        /// Dumps a copy-on-write clone of this process (PssCaptureSnapshot), not the live one: dumping the live process
        /// from inside failed intermittently with ERROR_PARTIAL_COPY (memory changing under the walk). Falls back to the
        /// live process only if the snapshot cannot be taken.
        /// </summary>
        public string WriteDump(string path, out bool ok)
        {
            long start = Stopwatch.GetTimestamp();
            ok = false;
            int pss = -1;
            IntPtr snapshot = IntPtr.Zero;
            try
            {
                using (var self = Process.GetCurrentProcess())
                using (var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    pss = PssCaptureSnapshot(self.Handle, PssFlags, ContextAll, out snapshot);
                    var callback = new MINIDUMP_CALLBACK_INFORMATION { CallbackRoutine = SnapshotCallbackPtr, CallbackParam = (IntPtr)(pss == 0 ? 1 : 0) };
                    ok = MiniDumpWriteDump(pss == 0 ? snapshot : self.Handle, (uint)self.Id, file.SafeFileHandle, DumpFlags,
                        IntPtr.Zero, IntPtr.Zero, ref callback);
                    int error = Marshal.GetLastPInvokeError();
                    if (!ok) return Discard(path, file, $"MiniDumpWriteDump failed, HRESULT 0x{error:X8} (snapshot error {pss})");
                }
                return $"{new FileInfo(path).Length >> 20} MB, took {DiagLog.Ms(start)} ms";
            }
            catch (Exception ex) // runs on a plain thread: any failure (IO, Win32, missing DLL/entry point) is reported, never thrown
            {
                ok = false;
                return Discard(path, null, $"{ex.GetType().Name}: {ex.Message}");
            }
            finally { if (pss == 0) PssFreeSnapshot(GetCurrentProcess(), snapshot); }
        }

        /// <summary>A half dump is useless and large: closes it and removes it, keeping the reason.</summary>
        static string Discard(string path, FileStream file, string reason)
        {
            try { file?.Close(); File.Delete(path); }
            catch (Exception) { } // the reason is what matters; a stuck partial file is overwritten by the next dump
            return reason;
        }

        static int CommitPercent(MEMORYSTATUSEX s) =>
            s.ullTotalPageFile == 0 ? 0 : (int)((s.ullTotalPageFile - s.ullAvailPageFile) * 100 / s.ullTotalPageFile);

        static PROCESS_MEMORY_COUNTERS_EX Counters()
        {
            var c = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
            K32GetProcessMemoryInfo(GetCurrentProcess(), ref c, c.cb);
            return c;
        }

        static MEMORYSTATUSEX Status()
        {
            var s = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            GlobalMemoryStatusEx(ref s);
            return s;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_MEMORY_COUNTERS_EX
        {
            public uint cb, PageFaultCount;
            public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        delegate bool MiniDumpCallback(IntPtr param, IntPtr input, IntPtr output);

        // VA clone + handles + threads with full register context (procdump's set, minus breakaway, which a self-snapshot rejects).
        const uint PssFlags = 0x1 | 0x4 | 0x10 | 0x20 | 0x80 | 0x100 | 0x200;
        const uint ContextAll = 0x10001F; // CONTEXT_ALL (x64)
        const int IsProcessSnapshotCallback = 16;
        // Kept in a static so the GC never collects the delegate native code still points at.
        static readonly MiniDumpCallback SnapshotCallback = (param, input, output) =>
        {
            // param is 1 only when dumping a snapshot. MINIDUMP_CALLBACK_INPUT is pack(4): ULONG ProcessId, HANDLE ProcessHandle, ULONG CallbackType.
            if (param != IntPtr.Zero && Marshal.ReadInt32(input, 4 + IntPtr.Size) == IsProcessSnapshotCallback)
                Marshal.WriteInt32(output, 0, 1); // Status = S_FALSE: "the handle is a snapshot"
            return true;
        };
        static readonly IntPtr SnapshotCallbackPtr = Marshal.GetFunctionPointerForDelegate(SnapshotCallback);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct MINIDUMP_CALLBACK_INFORMATION
        {
            public IntPtr CallbackRoutine, CallbackParam;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool K32GetProcessMemoryInfo(IntPtr process, ref PROCESS_MEMORY_COUNTERS_EX counters, uint size);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("dbghelp.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool MiniDumpWriteDump(IntPtr process, uint processId, SafeFileHandle file, uint type,
            IntPtr exceptionParam, IntPtr userStreamParam, ref MINIDUMP_CALLBACK_INFORMATION callbackParam);
        [DllImport("kernel32.dll")]
        static extern int PssCaptureSnapshot(IntPtr process, uint captureFlags, uint threadContextFlags, out IntPtr snapshot);
        [DllImport("kernel32.dll")]
        static extern int PssFreeSnapshot(IntPtr process, IntPtr snapshot);
    }
}
