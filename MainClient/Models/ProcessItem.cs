using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using MainClient.Common;

namespace MainClient.Models
{
    public sealed class StartupMeasurement
    {
        public long StartedTicks;
        public double TotalMilliseconds, PageSlotWaitMilliseconds, StartupGateWaitMilliseconds;
    }
    internal sealed class StartupMark
    {
        public long Ticks;
        public double PageWaitMs, GateWaitMs;
    }
    public class ProcessItem
    {
        public string ProcessPath { get; set; }
        public int ProcessId { get; set; }
        private IntPtr clientWindowHandle;
        public IntPtr ClientWindowHandle { get { return Interlocked.CompareExchange(ref clientWindowHandle, IntPtr.Zero, IntPtr.Zero); } set { Interlocked.Exchange(ref clientWindowHandle, value); } }
        public SemaphoreSlim PageSlots { get; set; }
        private string exitReason;
        public string ExitReason { get { return Volatile.Read(ref exitReason); } }
        public void MarkExitReason(string reason) { Interlocked.CompareExchange(ref exitReason, reason, null); }
        private readonly object terminationGate = new object();
        private bool scheduledRestart;
        private bool terminationRequested;
        public bool TerminationRequested { get { lock (terminationGate) return terminationRequested; } }
        public bool BeginScheduledRestart()
        {
            lock (terminationGate) { if (scheduledRestart || terminationRequested) return false; scheduledRestart = true; return true; }
        }
        public void EndScheduledRestart() { lock (terminationGate) scheduledRestart = false; }
        public bool Terminate(Process process, string reason, bool scheduled = false)
        {
            lock (terminationGate)
            {
                if (terminationRequested || (!scheduled && scheduledRestart)) return false;
                if (process.Id != ProcessId || process.HasExited) return false;
                MarkExitReason(reason);
                try { process.Kill(); terminationRequested = true; }
                catch (InvalidOperationException) { if (!process.HasExited) throw; }
                catch (System.ComponentModel.Win32Exception) { if (!process.HasExited) throw; }
                return true;
            }
        }
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, BrowserStartupLease> Starting = new System.Collections.Concurrent.ConcurrentDictionary<string, BrowserStartupLease>();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, StartupMark> startupTimestamps = new System.Collections.Concurrent.ConcurrentDictionary<string, StartupMark>();
        public void MarkStartup(string id, double pageWaitMs = 0, double gateWaitMs = 0)
        {
            startupTimestamps.TryAdd(id, new StartupMark { Ticks = Stopwatch.GetTimestamp(), PageWaitMs = pageWaitMs, GateWaitMs = gateWaitMs });
        }
        public bool TrackStartup(string id, BrowserStartupLease lease) { return Starting.TryAdd(id, lease); }
        public double? FinishStartup(string id, bool ready = false)
        {
            var value = FinishStartupDetailed(id, ready);
            return value == null ? (double?)null : value.TotalMilliseconds;
        }
        public StartupMeasurement FinishStartupDetailed(string id, bool ready)
        {
            BrowserStartupLease lease;
            if (Starting.TryRemove(id, out lease)) lease.Finish(ready);
            StartupMark started;
            if (startupTimestamps.TryRemove(id, out started) && ready)
                return new StartupMeasurement { StartedTicks = started.Ticks, TotalMilliseconds = (Stopwatch.GetTimestamp() - started.Ticks) * 1000d / Stopwatch.Frequency, PageSlotWaitMilliseconds = started.PageWaitMs, StartupGateWaitMilliseconds = started.GateWaitMs };
            return null;
        }
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<bool>> Pending = new System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<bool>>();

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProxyTaskGroup> proxyTasks = new System.Collections.Concurrent.ConcurrentDictionary<string, ProxyTaskGroup>();
        internal bool RegisterProxyTask(string id, ProxyTaskGroup group)
        {
            if (group == null) return true;
            if (!group.Add(id)) return false;
            if (proxyTasks.TryAdd(id, group)) return true;
            group.Remove(id); return false;
        }
        internal void ProxyFailed(string id)
        {
            ProxyTaskGroup group;
            if (proxyTasks.TryGetValue(id, out group)) group.Stop();
        }

        private readonly object pageViewGate = new object();
        private readonly Dictionary<string, int> pageViewCounts = new Dictionary<string, int>();
        // 一个进程可以同时保留前几条任务的页面，但同一时刻只投递一条任务。
        private CancellationTokenSource visibleJob;
        private readonly HashSet<string> visibleJobPages = new();

        internal CancellationToken BeginVisibleJob(CancellationToken runToken)
        {
            lock (pageViewGate)
            {
                visibleJob = CancellationTokenSource.CreateLinkedTokenSource(runToken);
                return visibleJob.Token;
            }
        }

        internal void TrackVisiblePage(string id)
        {
            lock (pageViewGate) visibleJobPages.Add(id);
        }

        internal void EndVisibleJob()
        {
            lock (pageViewGate)
            {
                visibleJobPages.Clear();
                visibleJob.Dispose();
                visibleJob = null;
            }
        }

        // 有投递中的任务时，由消费者判断是否已发送。空闲时由退出回调直接唤醒取任务。
        internal bool InterruptVisibleJob(string closedPage = null)
        {
            lock (pageViewGate)
            {
                if (closedPage != null && !Pending.ContainsKey(closedPage)) return false;
                if (visibleJob == null) return !Pending.IsEmpty;
                if (closedPage == null || visibleJobPages.Contains(closedPage)) visibleJob.Cancel();
                return false;
            }
        }

        // 使用单调累计值去除状态回传重试造成的重复计数。
        public int RecordPageViews(string id, int count)
        {
            lock (pageViewGate)
            {
                if (count <= 0 || !Pending.ContainsKey(id)) return 0;
                int previous;
                pageViewCounts.TryGetValue(id, out previous);
                if (count <= previous) return 0;
                pageViewCounts[id] = count;
                return count - previous;
            }
        }

        public bool Complete(string id, bool accepted, bool finished)
        {
            if (finished) FinishStartup(id);
            TaskCompletionSource<bool> pending;
            bool found;
            if (finished)
            {
                lock (pageViewGate)
                {
                    found = Pending.TryRemove(id, out pending);
                    pageViewCounts.Remove(id);
                    visibleJobPages.Remove(id);
                }
            }
            else found = Pending.TryGetValue(id, out pending);
            if (found)
            {
                pending.TrySetResult(accepted);
                if (finished) { ProxyTaskGroup group; if (proxyTasks.TryRemove(id, out group)) group.Remove(id); }
                if (finished && PageSlots != null) PageSlots.Release();
                return finished;
            }
            return false;
        }

        public int FailAll()
        {
            int removed = 0;
            foreach (var id in Pending.Keys) if (Complete(id, false, true)) removed++;
            foreach (var id in Starting.Keys) FinishStartup(id);
            foreach (var id in startupTimestamps.Keys) { StartupMark ignored; startupTimestamps.TryRemove(id, out ignored); }
            return removed;
        }
        public DateTime time { get; set; }

        public int Count;
        public int IncrementCount()
        {
            return Interlocked.Increment(ref Count);
        }
    }
}
