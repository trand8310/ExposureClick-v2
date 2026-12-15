using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Serilog;

namespace MainClient.Common
{
    internal sealed class TaskMetricsSnapshot
    {
        public DateTimeOffset From, To;
        public double Seconds, ReadyAverageMs, ReadyMaxMs;
        public long Accepted, Completed, Failed, Interrupted, Rejected, ReadyCount;
        public long[] ReadyBuckets;
        public StartupPhaseAggregate[] Phases;
    }
    internal sealed class StartupPhaseAggregate
    {
        public long Count;
        public double Total, Maximum;
        public void Add(double value) { Count++; Total += value; Maximum = Math.Max(Maximum, value); }
        public string Describe()
        {
            return Count == 0 ? "0/不可用/不可用" : string.Format(CultureInfo.InvariantCulture, "{0}/{1:F1}/{2:F1}", Count, Total / Count, Maximum);
        }
    }
    // 聚合状态消息，不为每个任务写入单独的性能日志。
    internal sealed class TaskThroughputMetrics : IDisposable
    {
        private readonly object gate = new object();
        private readonly ILogger logger;
        private readonly int processId;
        private readonly Timer timer;
        private DateTimeOffset started = DateTimeOffset.UtcNow;
        private long startTicks = Stopwatch.GetTimestamp();
        private long accepted, completed, failed, interrupted, rejected, readyCount;
        private double readyTotalMs, readyMaxMs;
        private long[] readyBuckets = new long[6];
        private StartupPhaseAggregate[] phases = CreatePhases();
        private static StartupPhaseAggregate[] CreatePhases()
        {
            var values = new StartupPhaseAggregate[BrowserStartupPhaseSample.PhaseCount];
            for (int i = 0; i < values.Length; i++) values[i] = new StartupPhaseAggregate();
            return values;
        }
        private int stopped;
        public TaskThroughputMetrics(ILogger logger, TimeSpan interval)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            using (var current = Process.GetCurrentProcess()) processId = current.Id;
            if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
            timer = new Timer(FlushTimer, null, interval, interval);
        }
        public void Accepted() { lock (gate) if (stopped == 0) accepted++; }
        public void Completed() { lock (gate) if (stopped == 0) completed++; }
        public void Failed() { lock (gate) if (stopped == 0) failed++; }
        public void Interrupted(int count) { if (count > 0) lock (gate) if (stopped == 0) interrupted += count; }
        public void Rejected() { lock (gate) if (stopped == 0) rejected++; }
        public void Ready(double milliseconds, BrowserStartupPhaseSample sample = null)
        {
            if (milliseconds < 0) return;
            lock (gate)
            {
                if (stopped != 0) return;
                readyCount++; readyTotalMs += milliseconds; readyMaxMs = Math.Max(readyMaxMs, milliseconds);
                int bucket = milliseconds < 1000 ? 0 : milliseconds < 3000 ? 1 : milliseconds < 5000 ? 2 : milliseconds < 10000 ? 3 : milliseconds < 30000 ? 4 : 5;
                readyBuckets[bucket]++;
                if (sample != null) for (int i = 0; i < phases.Length; i++) if (sample.Milliseconds[i].HasValue) phases[i].Add(sample.Milliseconds[i].Value);
            }
        }
        internal TaskMetricsSnapshot TakeSnapshot()
        {
            lock (gate)
            {
                var now = DateTimeOffset.UtcNow;
                var ticks = Stopwatch.GetTimestamp();
                var result = new TaskMetricsSnapshot
                {
                    From = started, To = now, Seconds = (double)(ticks - startTicks) / Stopwatch.Frequency,
                    Accepted = accepted, Completed = completed, Failed = failed, Interrupted = interrupted, Rejected = rejected,
                    ReadyCount = readyCount, ReadyAverageMs = readyCount == 0 ? 0 : readyTotalMs / readyCount,
                    ReadyMaxMs = readyMaxMs, ReadyBuckets = readyBuckets, Phases = phases
                };
                started = now; startTicks = ticks;
                accepted = completed = failed = interrupted = rejected = readyCount = 0;
                readyTotalMs = readyMaxMs = 0; readyBuckets = new long[6]; phases = CreatePhases();
                return result;
            }
        }
        private void FlushTimer(object state)
        {
            if (Volatile.Read(ref stopped) != 0) return;
            try { LogSnapshot(TakeSnapshot(), false); }
            catch (Exception ex) { logger.Warning(ex, "任务吞吐统计失败"); }
        }
        private void LogSnapshot(TaskMetricsSnapshot data, bool partial)
        {
            var b = data.ReadyBuckets;
            logger.Information("任务吞吐统计 MainClient进程={ProcessId} 窗口开始={From:yyyy-MM-dd HH:mm:ss} 窗口结束={To:yyyy-MM-dd HH:mm:ss} 窗口秒数={Seconds:F1} 结束时部分窗口={Partial} 已接收={Accepted} 已完成={Completed} 页面失败={Failed} 进程退出或中止={Interrupted} 接收拒绝={Rejected} 初始化样本={ReadyCount} 初始化平均毫秒={ReadyAverageMs} 初始化最大毫秒={ReadyMaxMs} 初始化分布(<1秒,1-3秒,3-5秒,5-10秒,10-30秒,>=30秒)={Bucket0},{Bucket1},{Bucket2},{Bucket3},{Bucket4},{Bucket5}",
                processId, data.From.ToLocalTime(), data.To.ToLocalTime(), data.Seconds, partial, data.Accepted, data.Completed, data.Failed, data.Interrupted, data.Rejected, data.ReadyCount,
                data.ReadyCount == 0 ? (double?)null : Math.Round(data.ReadyAverageMs, 1), data.ReadyCount == 0 ? (double?)null : Math.Round(data.ReadyMaxMs, 1), b[0], b[1], b[2], b[3], b[4], b[5]);
            if (data.ReadyCount > 0)
            {
                var p = data.Phases;
                logger.Information("浏览器初始化阶段统计 MainClient进程={ProcessId} 窗口开始={From:yyyy-MM-dd HH:mm:ss} 窗口结束={To:yyyy-MM-dd HH:mm:ss} 格式=样本数/平均毫秒/最大毫秒 等待页面槽={PageSlot} 等待初始化槽={StartSlot} 主进程派发={ParentDispatch} 消息送达Cef={Delivery} CefUI排队={UiQueue} 创建宿主={HostCreate} 准备参数与创建浏览器控件={BrowserCreate} 控件挂载与显示={HostShow} 等待初始加载={InitialLoad} READY回传={ReadyReturn} 后台线程排队={WorkerQueue} 设置请求处理器={Handlers} 等待浏览器就绪={BrowserReady} 控件尺寸准备={SizePreparation} 挂载控件={Attach} 显示宿主={Show} 创建控件到CEF初始化={CefInitialized} CEF初始化到READY={AfterCefInitialized}",
                    processId, data.From.ToLocalTime(), data.To.ToLocalTime(), p[0].Describe(), p[1].Describe(), p[2].Describe(), p[3].Describe(), p[4].Describe(), p[5].Describe(), p[6].Describe(), p[7].Describe(), p[8].Describe(), p[9].Describe(), p[10].Describe(), p[11].Describe(), p[12].Describe(), p[17].Describe(), p[13].Describe(), p[14].Describe(), p[15].Describe(), p[16].Describe());
            }
        }
        public void Dispose()
        {
            lock (gate) { if (stopped != 0) return; stopped = 1; }
            timer.Dispose();
            var final = TakeSnapshot();
            if (final.Accepted + final.Completed + final.Failed + final.Interrupted + final.Rejected + final.ReadyCount > 0) LogSnapshot(final, true);
        }
    }
}
