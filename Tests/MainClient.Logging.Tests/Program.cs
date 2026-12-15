using MainClient.Common;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

internal static class Program
{
    private static void TestThroughputMetrics(Serilog.ILogger logger)
    {
        using (var metrics = new TaskThroughputMetrics(logger, TimeSpan.FromHours(1)))
        {
            Parallel.For(0, 10000, i => { metrics.Accepted(); if (i % 2 == 0) metrics.Completed(); else metrics.Failed(); });
            metrics.Interrupted(3); metrics.Rejected();
            foreach (var elapsed in new double[] { 999, 1000, 3000, 5000, 10000, 30000 }) metrics.Ready(elapsed);
            var snapshot = metrics.TakeSnapshot();
            if (snapshot.Accepted != 10000 || snapshot.Completed != 5000 || snapshot.Failed != 5000 || snapshot.Interrupted != 3 || snapshot.Rejected != 1) throw new Exception("Concurrent throughput counters are incorrect");
            if (snapshot.ReadyCount != 6 || snapshot.ReadyBuckets.Any(x => x != 1) || snapshot.ReadyMaxMs != 30000 || Math.Abs(snapshot.ReadyAverageMs - 8333.1666667) > 0.01) throw new Exception("Ready histogram boundaries are incorrect");
            var empty = metrics.TakeSnapshot();
            if (empty.Accepted != 0 || empty.Completed != 0 || empty.ReadyCount != 0) throw new Exception("Metrics window did not reset");
            metrics.Completed();
            var phase = new BrowserStartupPhaseSample();
            phase.Milliseconds[0] = 10;
            phase.Milliseconds[4] = 20;
            metrics.Ready(100, phase);
        }
        using (var metrics = new TaskThroughputMetrics(logger, TimeSpan.FromMilliseconds(200)))
        {
            metrics.Completed();
            Thread.Sleep(650);
        }
    }
    private static string ReadShared(string path)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(file)) return reader.ReadToEnd();
    }
    private static int Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "mainclient-logging-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var logger = LoggingSetup.CreateLogger(directory);
            try
            {
                Parallel.For(0, 100, i => logger.Information("测试日志 {Index}", i));
                logger.Error(new InvalidOperationException("测试异常"), "测试错误 {Id}", 42);
                TestThroughputMetrics(logger);
                using (var diagnostics = new RuntimeDiagnostics(
                    () => { Thread.Sleep(600); return new DiagnosticCounts { CefProcessIds = new int[0], ActivePages = 7, BrowserStartsActive = 2, BrowserStartsWaiting = 9, BrowserStartsLimit = 4, CriticalQueue = 2, LogQueue = 3, UiQueue = 4, DroppedLogs = 0, DroppedUiLogs = 0 }; },
                    action => { }, logger, TimeSpan.FromMilliseconds(250), 0, 2, 100))
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    bool gotWarning = false;
                    while (watch.Elapsed < TimeSpan.FromSeconds(12))
                    {
                        var candidates = Directory.GetFiles(Path.Combine(directory, "Logs"), "log-*.log");
                        if (candidates.Any(path => ReadShared(path).Contains("UI 消息响应延迟"))) { gotWarning = true; break; }
                        Thread.Sleep(200);
                    }
                    if (!gotWarning) throw new Exception("No UI latency warning emitted");
                }
                Thread.Sleep(500);
            }
            finally { ((IDisposable)logger).Dispose(); }
            var files = Directory.GetFiles(Path.Combine(directory, "Logs"), "log-*.log");
            if (files.Length != 1) throw new Exception("Missing daily log file");
            var text = File.ReadAllText(files[0]);
            if (Enumerable.Range(0, 100).Any(i => !text.Contains("测试日志 " + i + Environment.NewLine))) throw new Exception("Concurrent log entries missing");
            if (!text.Contains("浏览器初始化阶段统计 MainClient进程=") || !text.Contains("等待页面槽=1/10.0/10.0") || !text.Contains("CefUI排队=1/20.0/20.0")) throw new Exception("Missing startup phase log");
            if (!text.Contains("任务吞吐统计 MainClient进程=") || !text.Contains("已完成=1") || !text.Contains("结束时部分窗口=true") || !text.Contains("结束时部分窗口=false")) throw new Exception("Missing throughput log");
            if (!text.Contains("运行诊断 主进程[") || !text.Contains("采样耗时毫秒=") || !text.Contains("进程快照耗时毫秒=") || !text.Contains("跳过采样=") || !text.Contains("预算耗尽=true") || !text.Contains("上次采样仍未结束") || !text.Contains("未结束页面任务=7") || !text.Contains("浏览器初始化中=2") || !text.Contains("等待初始化=9") || !text.Contains("初始化上限=4") || !text.Contains("消息队列状态=2") || !text.Contains("UI 消息响应延迟")) throw new Exception("Missing runtime diagnostics");
            if (!text.Contains("线程ID:[") || !text.Contains("测试错误 42") || !text.Contains("测试异常") || !text.Contains("InvalidOperationException")) throw new Exception("Log details missing");
            Console.WriteLine("Serilog daily file, throughput buckets, concurrent counters, runtime metrics and UI stall detection passed.");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine("TEST ERROR: " + ex.GetType().FullName + " " + ex.Message); Console.WriteLine(ex.StackTrace); return 1; }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
