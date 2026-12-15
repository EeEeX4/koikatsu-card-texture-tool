using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace KoiCardTexTool
{
    // One dispatcher for CLI and GUI. Only it owns reservations. Never park a worker
    // waiting for another card's nested texture / PNG loop to release memory.
    internal static class BatchScheduler
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalCommit, AvailableCommit,
                         TotalVirtual, AvailableVirtual, ExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        internal static long Available()
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status))
                return (long)Math.Min(status.AvailablePhysical, status.AvailableCommit);
            return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        }

        static int Size(string path)
        {
            try { return (int)Math.Min(new FileInfo(path).Length, int.MaxValue); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException) { return int.MaxValue; } // Let the existing per-card handler report it.
        }

        internal static void Run(int count, WorkerBudget budget, Func<int, string> path, Action<int> process,
                                 Func<long> available = null)
        {
            if (count <= 1 || budget.Cards == 1)
            {
                for (int i = 0; i < count; i++) process(i);
                return;
            }

            available ??= Available;
            var running = new List<Task>(budget.Cards);
            var costs = new Dictionary<Task, long>();
            long reserved = 0;
            int next = 0;
            try
            {
                while (next < count)
                {
                    int bytes = Size(path(next));
                    long cost = budget.Estimate(bytes);
                    // Always admit a single oversized card to make progress. An earlier
                    // reservation remains charged until that card has completely finished.
                    while (running.Count > 0 && (running.Count >= budget.Cards ||
                           reserved + cost > budget.Limit(available())))
                    {
                        int index = Task.WaitAny(running.ToArray());
                        Task finished = running[index];
                        running.RemoveAt(index);
                        reserved -= costs[finished];
                        costs.Remove(finished);
                        finished.GetAwaiter().GetResult();
                    }
                    int card = next++;
                    var task = Task.Run(() => process(card));
                    running.Add(task);
                    costs.Add(task, cost);
                    reserved += cost;
                }
            }
            finally { Task.WaitAll(running.ToArray()); }
        }
    }
}
