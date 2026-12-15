using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Serilog;

namespace MainClient.Common
{
    internal sealed class DiagnosticCounts
    {
        public int[] CefProcessIds;
        public int ActivePages, BrowserStartsActive, BrowserStartsWaiting, BrowserStartsLimit, CriticalQueue, LogQueue, UiQueue, DroppedLogs, DroppedUiLogs;
    }

    // 在后台低频采样；无法访问的计数器返回 null，不将不可用误报为 0。
    internal sealed class RuntimeDiagnostics : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, ProcessId;
            public UIntPtr DefaultHeapId;
            public uint ModuleId, Threads, ParentId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetGuiResources(IntPtr process, uint flags);
        [DllImport("kernel32.dll")] private static extern void SetLastError(uint error);
        private sealed class CpuSample { public long StartTicks; public TimeSpan Cpu; public long Timestamp; }
        private sealed class GpuSample { public PerformanceCounter Counter; public bool Ready; }
        private sealed class Metrics
        {
            public int Count, Sampled, CpuSamples, GuiSampled;
            public long Working, Private, Handles, Threads, Gdi, User;
            public double Cpu;
            public string Describe()
            {
                if (Count == 0) return "数量=0";
                if (Sampled == 0) return "数量=" + Count + ",指标不可用";
                var cpu = CpuSamples == 0 ? "不可用" : Cpu.ToString("F1") + "%";
                var gui = GuiSampled == 0 ? "不可用" : string.Format("GDI={0},USER={1},采样进程={2}", Gdi, User, GuiSampled);
                return string.Format("数量={0},已采样={1},已采样CPU总核占比={2},工作集={3:F1}MiB,私有内存={4:F1}MiB,句柄={5},线程={6},{7}", Count, Sampled, cpu, Working / 1048576d, Private / 1048576d, Handles, Threads, gui);
            }
        }
        private readonly Func<DiagnosticCounts> readCounts;
        private readonly Action<Action> postUi;
        private readonly ILogger logger;
        private readonly int maxGpuCounters, maxProcessSamples, maxSampleMs;
        private int skippedSamples, sampleCursor, priorityCycle;
        private long sampleStarted;
        private readonly Dictionary<int, CpuSample> cpuHistory = new Dictionary<int, CpuSample>();
        private readonly Dictionary<string, GpuSample> gpuCounters = new Dictionary<string, GpuSample>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer timer;
        private PerformanceCounter diskLatency, diskQueue;
        private bool diskReady;
        private int running, disposed, cleaned;
        private long uiPingStart, lastUiDelayTicks = -1;

        public RuntimeDiagnostics(Func<DiagnosticCounts> readCounts, Action<Action> postUi, ILogger logger, TimeSpan interval, int maxGpuCounters, int maxProcessSamples = 96, int maxSampleMs = 2000)
        {
            this.readCounts = readCounts ?? throw new ArgumentNullException(nameof(readCounts));
            this.postUi = postUi ?? throw new ArgumentNullException(nameof(postUi));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.maxGpuCounters = Math.Max(0, maxGpuCounters);
            this.maxProcessSamples = Math.Max(1, maxProcessSamples);
            this.maxSampleMs = Math.Max(1, maxSampleMs);
            if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
            timer = new Timer(Sample, null, TimeSpan.FromSeconds(2), interval);
        }
        private void Sample(object ignored)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
            {
                int skipped = Interlocked.Increment(ref skippedSamples);
                if (skipped == 1 || skipped % 4 == 0)
                {
                    var started = Interlocked.Read(ref sampleStarted);
                    logger.Warning("运行诊断上次采样仍未结束，已跳过 {Skipped} 次，上次已运行毫秒={ElapsedMs}", skipped, started == 0 ? 0 : (long)(1000d * (Stopwatch.GetTimestamp() - started) / Stopwatch.Frequency));
                }
                return;
            }
            if (Volatile.Read(ref disposed) != 0) { Interlocked.Exchange(ref running, 0); Cleanup(); return; }
            var watch = Stopwatch.StartNew();
            Interlocked.Exchange(ref sampleStarted, Stopwatch.GetTimestamp());
            try
            {
                var lag = MeasureUiLag();
                var counts = readCounts();
                var roots = new HashSet<int>(counts.CefProcessIds ?? new int[0]);
                Dictionary<int, int> threadCounts;
                HashSet<int> dwmIds;
                var snapshotStart = watch.ElapsedMilliseconds;
                var descendants = FindDescendants(roots, out threadCounts, out dwmIds);
                var snapshotMs = watch.ElapsedMilliseconds - snapshotStart;
                var visited = new HashSet<int>();
                var now = Stopwatch.GetTimestamp();
                var main = new Metrics(); var cef = new Metrics(); var subprocess = new Metrics(); var dwm = new Metrics();
                int mainPid;
                using (var current = Process.GetCurrentProcess()) mainPid = current.Id;
                var rootIds = roots.OrderBy(id => id).ToArray();
                var childIds = descendants.OrderBy(id => id).ToArray();
                main.Count = 1; cef.Count = rootIds.Length; subprocess.Count = childIds.Length;
                dwm.Count = dwmIds.Count;
                // 每轮优先采集不同类别，即使快照已耗尽预算也给该类别一次机会。
                // 单次系统调用不能中断，因此预算是软上限；其余采样仍受预算限制。
                var priorityRound = priorityCycle++;
                var priority = (priorityRound & int.MaxValue) % 6;
                var priorityIndex = (priorityRound / 32) & int.MaxValue;
                int attempted = 0;
                double? gpuPeak = null; int gpuSampled = 0, gpuOmitted = 0;
                double? diskMs = null, queue = null;
                long gpuDurationMs = 0, diskDurationMs = 0;
                var gpuPids = new HashSet<int>(roots); gpuPids.UnionWith(descendants); gpuPids.Add(mainPid); gpuPids.UnionWith(dwmIds);
                if (priority == 0 && rootIds.Length > 0) { attempted++; SampleProcess(rootIds[priorityIndex % rootIds.Length], cef, visited, now, threadCounts); }
                else if (priority == 1 && childIds.Length > 0) { attempted++; SampleProcess(childIds[priorityIndex % childIds.Length], subprocess, visited, now, threadCounts); }
                else if (priority == 2 && maxGpuCounters > 0) { var start = watch.ElapsedMilliseconds; ReadGpu(gpuPids, dwmIds, out gpuPeak, out gpuSampled, out gpuOmitted); gpuDurationMs = watch.ElapsedMilliseconds - start; }
                else if (priority == 3) { var start = watch.ElapsedMilliseconds; ReadDisk(out diskMs, out queue); diskDurationMs = watch.ElapsedMilliseconds - start; }
                else if (priority == 4) SampleProcess(mainPid, main, visited, now, threadCounts);
                else if (priority == 5 && dwmIds.Count > 0) SampleProcess(dwmIds.OrderBy(id => id).First(), dwm, visited, now, threadCounts);
                var mainStart = watch.ElapsedMilliseconds;
                if (watch.ElapsedMilliseconds < maxSampleMs) SampleProcess(mainPid, main, visited, now, threadCounts);
                var mainMs = watch.ElapsedMilliseconds - mainStart;
                var dwmStart = watch.ElapsedMilliseconds;
                foreach (int pid in dwmIds) if (watch.ElapsedMilliseconds < maxSampleMs) SampleProcess(pid, dwm, visited, now, threadCounts);
                var dwmMs = watch.ElapsedMilliseconds - dwmStart;
                int reservedChildren = Math.Min(childIds.Length, maxProcessSamples / 2);
                int rootBudget = Math.Min(rootIds.Length, maxProcessSamples - reservedChildren);
                foreach (int pid in Rotated(rootIds, sampleCursor))
                {
                    if (attempted >= rootBudget || watch.ElapsedMilliseconds >= maxSampleMs) break;
                    if (visited.Contains(pid)) continue;
                    attempted++; SampleProcess(pid, cef, visited, now, threadCounts);
                }
                foreach (int pid in Rotated(childIds, sampleCursor))
                {
                    if (attempted >= maxProcessSamples || watch.ElapsedMilliseconds >= maxSampleMs) break;
                    if (visited.Contains(pid)) continue;
                    attempted++; SampleProcess(pid, subprocess, visited, now, threadCounts);
                }
                sampleCursor = (sampleCursor + Math.Max(1, maxProcessSamples / 2)) & int.MaxValue;
                var allLive = new HashSet<int>(roots); allLive.UnionWith(descendants); allLive.UnionWith(dwmIds); allLive.Add(mainPid);
                foreach (var old in cpuHistory.Keys.Where(id => !allLive.Contains(id)).ToArray()) cpuHistory.Remove(old);
                var gpuStart = watch.ElapsedMilliseconds;
                if (priority != 2 && watch.ElapsedMilliseconds < maxSampleMs) ReadGpu(gpuPids, dwmIds, out gpuPeak, out gpuSampled, out gpuOmitted);
                else if (priority != 2 && maxGpuCounters > 0) gpuOmitted = -1;
                if (priority != 2) gpuDurationMs = watch.ElapsedMilliseconds - gpuStart;
                var diskStart = watch.ElapsedMilliseconds;
                if (priority != 3 && watch.ElapsedMilliseconds < maxSampleMs) ReadDisk(out diskMs, out queue);
                if (priority != 3) diskDurationMs = watch.ElapsedMilliseconds - diskStart;
                var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                double? freeMb = GlobalMemoryStatusEx(ref memory) ? (double?)Math.Round(memory.AvailablePhysical / 1048576d, 1) : null;
                int availableWorkers, availableIo, maximumWorkers, maximumIo;
                ThreadPool.GetAvailableThreads(out availableWorkers, out availableIo); ThreadPool.GetMaxThreads(out maximumWorkers, out maximumIo);
                logger.Information("运行诊断 主进程[{Main}] CefClient[{Cef}] CefClient后代进程[{Browser}] 桌面合成[{Dwm}] 未结束页面任务={Pages} 浏览器初始化中={StartsActive} 等待初始化={StartsWaiting} 初始化上限={StartsLimit} 消息队列状态={CriticalQueue} 消息队列日志={LogQueue} 界面待显示日志={UiQueue} 丢弃消息日志={DroppedLogs} 丢弃界面日志={DroppedUiLogs} UI延迟毫秒={UiDelayMs} 可用物理内存MiB={FreeMemoryMb} 磁盘平均延迟毫秒={DiskMs} 磁盘队列={DiskQueue} GPU单引擎峰值百分比={GpuPeak} GPU已采样={GpuSampled} GPU未采样={GpuOmitted} 线程池可用={Workers}/{MaxWorkers} 采样耗时毫秒={SampleMs} 进程快照耗时毫秒={SnapshotMs} 主进程采样毫秒={MainMs} 桌面采样毫秒={DwmMs} GPU采样毫秒={GpuMs} 磁盘采样毫秒={DiskSampleMs} 尝试进程={Attempted} 进程采样上限={MaxProcesses} 预算耗尽={BudgetExhausted} 跳过采样={Skipped}",
                    main.Describe(), cef.Describe(), subprocess.Describe(), dwm.Describe(), counts.ActivePages, counts.BrowserStartsActive, counts.BrowserStartsWaiting, counts.BrowserStartsLimit, counts.CriticalQueue, counts.LogQueue, counts.UiQueue, counts.DroppedLogs, counts.DroppedUiLogs, lag, freeMb, diskMs, queue, gpuPeak, gpuSampled, gpuOmitted, availableWorkers, maximumWorkers, watch.ElapsedMilliseconds, snapshotMs, mainMs, dwmMs, gpuDurationMs, diskDurationMs, attempted, maxProcessSamples, watch.ElapsedMilliseconds >= maxSampleMs, Interlocked.Exchange(ref skippedSamples, 0));
                if (lag.HasValue && lag.Value >= 1000) logger.Warning("运行诊断：MainClient UI 消息响应延迟 {UiDelayMs} 毫秒", lag.Value);
            }
            catch (Exception ex) { logger.Warning(ex, "运行诊断采样失败"); }
            finally { Interlocked.Exchange(ref running, 0); if (Volatile.Read(ref disposed) != 0) Cleanup(); }
        }
        private double? MeasureUiLag()
        {
            var now = Stopwatch.GetTimestamp();
            var pending = Interlocked.Read(ref uiPingStart);
            if (pending == 0 && Interlocked.CompareExchange(ref uiPingStart, now, 0) == 0)
            {
                try { postUi(() => { var start = Interlocked.Exchange(ref uiPingStart, 0); if (start != 0) Interlocked.Exchange(ref lastUiDelayTicks, Stopwatch.GetTimestamp() - start); }); }
                catch { Interlocked.Exchange(ref uiPingStart, 0); }
                pending = 0;
            }
            var ticks = pending == 0 ? Interlocked.Read(ref lastUiDelayTicks) : now - pending;
            return ticks < 0 ? (double?)null : Math.Round(1000d * ticks / Stopwatch.Frequency, 1);
        }
        private static IEnumerable<int> Rotated(int[] ids, int cursor)
        {
            if (ids.Length == 0) yield break;
            var start = cursor % ids.Length;
            for (int i = 0; i < ids.Length; i++) yield return ids[(start + i) % ids.Length];
        }
        private static HashSet<int> FindDescendants(HashSet<int> roots, out Dictionary<int, int> threadCounts, out HashSet<int> dwmIds)
        {
            threadCounts = new Dictionary<int, int>();
            dwmIds = new HashSet<int>();
            var children = new Dictionary<int, List<int>>();
            using (var snapshot = CreateToolhelp32Snapshot(2, 0))
            {
                if (snapshot.IsInvalid) return new HashSet<int>();
                var item = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (Process32First(snapshot, ref item)) do
                {
                    threadCounts[(int)item.ProcessId] = (int)item.Threads;
                    if (string.Equals(item.ExeFile, "dwm.exe", StringComparison.OrdinalIgnoreCase)) dwmIds.Add((int)item.ProcessId);
                    List<int> list;
                    if (!children.TryGetValue((int)item.ParentId, out list)) children[(int)item.ParentId] = list = new List<int>();
                    list.Add((int)item.ProcessId);
                } while (Process32Next(snapshot, ref item));
            }
            var seen = new HashSet<int>(roots); var pending = new Queue<int>(roots); var result = new HashSet<int>();
            while (pending.Count > 0)
            {
                List<int> list;
                if (!children.TryGetValue(pending.Dequeue(), out list)) continue;
                foreach (var pid in list) if (seen.Add(pid)) { result.Add(pid); pending.Enqueue(pid); }
            }
            return result;
        }
        private void SampleProcess(int id, Metrics metrics, HashSet<int> visited, long now, Dictionary<int, int> threadCounts)
        {
            if (!visited.Add(id)) return;
            try
            {
                using (var p = Process.GetProcessById(id))
                {
                    long start = p.StartTime.ToUniversalTime().Ticks; var cpu = p.TotalProcessorTime;
                    CpuSample previous;
                    if (cpuHistory.TryGetValue(id, out previous) && previous.StartTicks == start && now > previous.Timestamp)
                    {
                        metrics.Cpu += Math.Max(0, (cpu - previous.Cpu).TotalSeconds * Stopwatch.Frequency / (now - previous.Timestamp) * 100 / Environment.ProcessorCount);
                        metrics.CpuSamples++;
                    }
                    cpuHistory[id] = new CpuSample { StartTicks = start, Cpu = cpu, Timestamp = now };
                    metrics.Working += p.WorkingSet64; metrics.Private += p.PrivateMemorySize64; metrics.Handles += p.HandleCount;
                    int threadCount; if (threadCounts.TryGetValue(id, out threadCount)) metrics.Threads += threadCount;
                    SetLastError(0); var gdi = GetGuiResources(p.Handle, 0); var gdiError = Marshal.GetLastWin32Error();
                    SetLastError(0); var user = GetGuiResources(p.Handle, 1); var userError = Marshal.GetLastWin32Error();
                    if ((gdi != 0 || gdiError == 0) && (user != 0 || userError == 0)) { metrics.Gdi += gdi; metrics.User += user; metrics.GuiSampled++; }
                    metrics.Sampled++;
                }
            }
            catch (Exception) { }
        }
        private void ReadDisk(out double? latency, out double? queue)
        {
            latency = queue = null;
            try
            {
                if (diskLatency == null) diskLatency = new PerformanceCounter("PhysicalDisk", "Avg. Disk sec/Transfer", "_Total", true);
                if (diskQueue == null) diskQueue = new PerformanceCounter("PhysicalDisk", "Current Disk Queue Length", "_Total", true);
                var value = diskLatency.NextValue(); var depth = diskQueue.NextValue();
                if (diskReady) { latency = Math.Round(value * 1000, 2); queue = Math.Round(depth, 1); }
                diskReady = true;
            }
            catch (Exception) { if (diskLatency != null) diskLatency.Dispose(); if (diskQueue != null) diskQueue.Dispose(); diskLatency = diskQueue = null; diskReady = false; }
        }
        private void ReadGpu(HashSet<int> pids, HashSet<int> dwmIds, out double? peak, out int sampled, out int omitted)
        {
            peak = null; sampled = omitted = 0;
            if (maxGpuCounters == 0) return;
            try
            {
                var names = new PerformanceCounterCategory("GPU Engine").GetInstanceNames().Where(name =>
                {
                    var match = Regex.Match(name, @"pid_(\d+)_", RegexOptions.IgnoreCase);
                    int id; return match.Success && int.TryParse(match.Groups[1].Value, out id) && pids.Contains(id);
                }).OrderBy(name =>
                {
                    var match = Regex.Match(name, @"pid_(\d+)_", RegexOptions.IgnoreCase);
                    int id; return match.Success && int.TryParse(match.Groups[1].Value, out id) && dwmIds.Contains(id) ? 0 : 1;
                }).ToArray();
                omitted = Math.Max(0, names.Length - maxGpuCounters);
                var selected = new HashSet<string>(names.Take(maxGpuCounters), StringComparer.OrdinalIgnoreCase);
                foreach (var stale in gpuCounters.Keys.Where(key => !selected.Contains(key)).ToArray()) { gpuCounters[stale].Counter.Dispose(); gpuCounters.Remove(stale); }
                foreach (var name in selected)
                {
                    GpuSample counter;
                    if (!gpuCounters.TryGetValue(name, out counter)) gpuCounters[name] = counter = new GpuSample { Counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true) };
                    float value = counter.Counter.NextValue();
                    if (counter.Ready) { peak = Math.Max(peak ?? 0, value); sampled++; }
                    counter.Ready = true;
                }
                if (peak.HasValue) peak = Math.Round(peak.Value, 1);
            }
            catch (Exception) { foreach (var item in gpuCounters.Values) item.Counter.Dispose(); gpuCounters.Clear(); peak = null; sampled = 0; }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            timer.Dispose();
            if (Volatile.Read(ref running) == 0) Cleanup();
        }
        private void Cleanup()
        {
            if (Interlocked.Exchange(ref cleaned, 1) != 0) return;
            if (diskLatency != null) diskLatency.Dispose(); if (diskQueue != null) diskQueue.Dispose();
            foreach (var item in gpuCounters.Values) item.Counter.Dispose(); gpuCounters.Clear();
        }
    }
}
