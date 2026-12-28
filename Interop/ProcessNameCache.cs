using System.Collections.Generic;

namespace Clip.Interop
{
    /// <summary>
    /// Pid to process name. A tray session sees many short-lived processes; past the cap the oldest
    /// name is dropped and read again the next time that process is in front.
    /// </summary>
    internal static class ProcessNameCache
    {
        internal const int Cap = 128;

        // Capture, ExcelGuard and the UI thread all read and write the cache.
        static readonly object Gate = new object();
        static readonly Dictionary<uint, string> Names = new Dictionary<uint, string>();
        static readonly Queue<uint> Order = new Queue<uint>();

        internal static int Count
        {
            get { lock (Gate) return Names.Count; }
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Names.Clear();
                Order.Clear();
            }
        }

        internal static bool TryGet(uint pid, out string name)
        {
            lock (Gate) return Names.TryGetValue(pid, out name);
        }

        internal static void Remember(uint pid, string name)
        {
            lock (Gate)
            {
                if (Names.ContainsKey(pid))
                {
                    Names[pid] = name;
                    return;
                }
                while (Names.Count >= Cap && Order.Count > 0) Names.Remove(Order.Dequeue());
                Order.Enqueue(pid);
                Names[pid] = name;
            }
        }
    }
}
