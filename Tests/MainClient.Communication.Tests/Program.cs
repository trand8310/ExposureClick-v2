using MainClient.Models;
using MainClient.Common;
using System.Collections.Concurrent;
using SharedCommunication;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "child") { Application.Run(new Receiver()); return 0; }
        if (args.Length == 1 && args[0] == "--cache-buffer")
        {
            CacheBufferTest.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        if (args.Length == 2 && args[0] == "--shared-cache")
        {
            MainWindowTest.Run(args[1], sharedCache: true);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--visible-exit")
        {
            MainWindowTest.Run(args[1], visibleExit: true);
            return 0;
        }
        if (args.Length == 1) MainWindowTest.Run(args[0]);
        TestSlots();
        TestLimitsAsync().GetAwaiter().GetResult();
        TestDispatchCancellation();
        TestWorkerCompletionAsync().GetAwaiter().GetResult();
        var proxyGroup = new ProxyTaskGroup("test", null, null, null);
        var proxyItem = new ProcessItem();
        proxyItem.Pending.TryAdd("uv1", new TaskCompletionSource<bool>());
        Assert(proxyItem.RegisterProxyTask("uv1", proxyGroup), "proxy group registration failed");
        proxyGroup.EndDispatch();
        proxyItem.ProxyFailed("uv1");
        Assert(proxyGroup.IsStopped && proxyGroup.Token.IsCancellationRequested, "proxy failure did not stop group");
        Assert(!proxyItem.RegisterProxyTask("uv2", proxyGroup), "stopped proxy group accepted another task");
        proxyItem.Complete("uv1", false, true);
        Assert(proxyGroup.Completion.Wait(1000), "proxy group did not drain after completion");
        var pvItem = new ProcessItem();
        pvItem.Pending.TryAdd("pv", new TaskCompletionSource<bool>());
        Assert(pvItem.RecordPageViews("pv", 1) == 1 && pvItem.RecordPageViews("pv", 1) == 0 && pvItem.RecordPageViews("pv", 3) == 2 && pvItem.RecordPageViews("pv", 2) == 0, "PV cumulative deduplication failed");
        pvItem.Complete("pv", true, true);
        Assert(pvItem.RecordPageViews("pv", 4) == 0, "PV accepted after task completion");
        TestMessageQueue();
        TestStartupPhases();
        TestAcknowledgement().GetAwaiter().GetResult();
        TestBrowserStartupGate().GetAwaiter().GetResult();
        var hostPath = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        var process = Process.Start(new ProcessStartInfo(hostPath, "child") { UseShellExecute = false });
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (process.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < deadline) { Thread.Sleep(50); process.Refresh(); }
            Assert(process.MainWindowHandle != IntPtr.Zero, "child window did not start");
            Assert(CopyDataMessage.Send(process.MainWindowHandle, "中文与 emoji 🚗"), "UTF-8 round trip failed");
            Assert(CopyDataMessage.Send(process.MainWindowHandle, "日志标记", messageType: CopyDataMessage.LogMessage), "log message type failed");
            var sends = new Task[100];
            for (int i = 0; i < sends.Length; i++) sends[i] = Task.Run(() => Assert(CopyDataMessage.Send(process.MainWindowHandle, "中文与 emoji 🚗"), "concurrent send failed"));
            Task.WaitAll(sends);
            Assert(CopyDataMessage.SendDetailed(process.MainWindowHandle, "reject").Status == CopyDataSendStatus.Rejected, "explicit message rejection was not identified");
            var watch = Stopwatch.StartNew();
            var timedOut = CopyDataMessage.SendDetailed(process.MainWindowHandle, "slow", 100);
            Assert(timedOut.Status == CopyDataSendStatus.Failed, "hung receiver did not return a transport failure");
            Assert(watch.ElapsedMilliseconds < 1500, "timeout took too long");
            Console.WriteLine("Cross-process UTF-8, concurrent messages, timeout, task acknowledgements and page-slot races passed.");
            return 0;
        }
        finally { if (!process.HasExited) process.Kill(); process.Dispose(); }
    }
    private static async Task TestLimitsAsync()
    {
        var global = new PageActivity(1);
        var a = new ProcessItem { PageSlots = new SemaphoreSlim(1, 1), GlobalPages = global };
        var b = new ProcessItem { PageSlots = new SemaphoreSlim(1, 1), GlobalPages = global };
        await a.AcquirePageAsync(default);
        a.Pending.TryAdd("a", new TaskCompletionSource<bool>());
        a.TrackDispatchPage("a");
        Assert(a.HasOverduePage(TimeSpan.Zero), "missing page timer");
        Assert(a.TryReserveCache("a", 1, out var clean) && clean, "first cache use");
        Assert(global.PauseIntake && global.Active == 1, "new tasks should pause at threshold");
        await b.AcquirePageAsync(default).WaitAsync(TimeSpan.FromSeconds(1));
        b.Pending.TryAdd("other", new TaskCompletionSource<bool>());
        Assert(global.Active == 2 && global.PauseIntake, "in-flight tasks must be able to exceed threshold");
        using var cancel = new CancellationTokenSource();
        var waiting = b.AcquirePageAsync(cancel.Token);
        Assert(!waiting.IsCompleted, "per-process limit not enforced");
        cancel.Cancel();
        try { await waiting; throw new Exception("canceled wait acquired a page"); }
        catch (OperationCanceledException) { }
        Assert(b.PageSlots.CurrentCount == 0 && global.Active == 2, "canceled wait changed active count");
        b.FailAll();
        b.Complete("other", false, true);
        Assert(b.PageSlots.CurrentCount == 1 && global.Active == 1 && global.PauseIntake, "early resume or duplicate release");
        a.Complete("a", true, true);
        Assert(!a.HasOverduePage(TimeSpan.Zero) && global.Active == 0 && !global.PauseIntake, "intake did not resume");
        await a.AcquirePageAsync(default);
        a.Pending.TryAdd("b", new TaskCompletionSource<bool>());
        Assert(a.TryReserveCache("b", 1, out clean) && !clean, "live cache files must not be deleted");
        a.FailAll();
        Assert(global.Active == 0 && a.PageSlots.CurrentCount == 1, "exit leaked page permits");
        var concurrent = new ProcessItem();
        foreach (var id in new[] { "first", "second" }) concurrent.Pending.TryAdd(id, new TaskCompletionSource<bool>());
        Assert(concurrent.TryReserveCache("first", 1, out _) && !concurrent.TryReserveCache("second", 1, out _), "shared cache path");
        concurrent.Complete("first", false, true);
        Assert(!concurrent.TryReserveCache("second", 1, out _), "dirty cache reused");
        concurrent.FailAll();
    }

    private static void TestSlots()
    {
        var item = new ProcessItem { PageSlots = new SemaphoreSlim(1, 1) };
        item.PageSlots.Wait();
        var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        item.Pending.TryAdd("one", ack);
        item.Complete("one", true, false);
        Assert(ack.Task.Result && item.PageSlots.CurrentCount == 0, "acceptance must not release slot");
        Parallel.For(0, 100, i => { if (i % 2 == 0) item.Complete("one", true, true); else item.FailAll(); });
        Assert(item.Pending.Count == 0 && item.PageSlots.CurrentCount == 1, "completion and exit must release exactly once");
        item.PageSlots.Wait();
        var failed = new TaskCompletionSource<bool>();
        item.Pending.TryAdd("two", failed);
        item.FailAll();
        Assert(!failed.Task.Result && item.PageSlots.CurrentCount == 1, "exit must fail pending acknowledgement");
    }
    private static async Task TestWorkerCompletionAsync()
    {
        using var run = new CancellationTokenSource();
        var worker = new ProcessItem();
        void Track(string id)
        {
            worker.Pending.TryAdd(id, new TaskCompletionSource<bool>());
            worker.TrackDispatchPage(id);
        }

        worker.BeginDispatch(run.Token);
        Track("previous");
        worker.EndDispatch();
        worker.BeginDispatch(run.Token);
        Track("one");
        Track("two");
        var done = worker.WaitForDispatchCompletionAsync(run.Token);
        worker.Complete("one", true, false);
        worker.Complete("two", true, false);
        worker.FinishStartup("two", true);
        Assert(!done.IsCompleted, "ACCEPTED or READY ended the job");
        worker.InterruptDispatch("one");
        worker.Complete("one", false, true);
        worker.Complete("one", false, true);
        Assert(!done.IsCompleted, "one window failure released a multi-page worker");
        worker.Complete("two", true, true);
        await done.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(worker.Pending.ContainsKey("previous"), "a previous job must not block this worker");
        worker.EndDispatch();

        worker.BeginDispatch(run.Token);
        // 在同一轮投递中连续等待，覆盖失败、重复回报和最后一个 UV 的任务级等待。
        Track("uv1");
        var firstUv = worker.WaitForDispatchCompletionAsync(run.Token);
        worker.Complete("uv1", true, false);
        Assert(!firstUv.IsCompleted, "ACCEPTED released UV 1");
        worker.Complete("uv1", false, true);
        await firstUv.WaitAsync(TimeSpan.FromSeconds(2));
        Track("uv2");
        var secondUv = worker.WaitForDispatchCompletionAsync(run.Token);
        worker.Complete("uv1", false, true);
        Assert(!secondUv.IsCompleted, "UV 1 released UV 2");
        worker.Complete("uv2", true, true);
        await secondUv.WaitAsync(TimeSpan.FromSeconds(2));
        Track("uv3");
        var lastUv = worker.WaitForDispatchCompletionAsync(run.Token);
        Assert(!lastUv.IsCompleted, "UV 2 released the next job");
        worker.Complete("uv3", true, true);
        await lastUv.WaitAsync(TimeSpan.FromSeconds(2));
        Track("early");
        worker.Complete("early", false, true);
        Assert(worker.WaitForDispatchCompletionAsync(run.Token).IsCompletedSuccessfully, "missed early failure");
        Track("exited");
        var exitWait = worker.WaitForDispatchCompletionAsync(run.Token);
        worker.FailAll();
        await exitWait.WaitAsync(TimeSpan.FromSeconds(2));
        worker.EndDispatch();

        worker.BeginDispatch(run.Token);
        Track("stopped");
        var stopWait = worker.WaitForDispatchCompletionAsync(run.Token);
        run.Cancel();
        try { await stopWait.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("manual stop ignored"); }
        catch (OperationCanceledException) { }
        worker.EndDispatch();
        worker.FailAll();
        Console.WriteLine("Per-worker completion waits for all current pages, including failure, exit and stop.");
    }

    private static void TestDispatchCancellation()
    {
        using var run = new CancellationTokenSource();
        var item = new ProcessItem();
        item.BeginDispatch(run.Token);
        item.Pending.TryAdd("old", new TaskCompletionSource<bool>());
        item.TrackDispatchPage("old");
        item.EndDispatch();
        var current = item.BeginDispatch(run.Token);
        item.Pending.TryAdd("current", new TaskCompletionSource<bool>());
        item.TrackDispatchPage("current");
        Assert(!item.InterruptDispatch("old") && !current.IsCancellationRequested, "old window cancelled a new job");
        item.Complete("old", false, true);
        Assert(!item.InterruptDispatch("current") && current.IsCancellationRequested && !run.IsCancellationRequested,
            "window close should only cancel its own dispatch");
        item.Complete("current", false, true);
        item.EndDispatch();
        Assert(!item.InterruptDispatch("current"), "duplicate close triggered another poll");

        var next = item.BeginDispatch(run.Token);
        Assert(!next.IsCancellationRequested, "new job inherited a previous cancellation");
        item.InterruptDispatch();
        Assert(next.IsCancellationRequested && !run.IsCancellationRequested, "child exit cancelled the consumer");
        item.EndDispatch();
        var stopped = item.BeginDispatch(run.Token);
        run.Cancel();
        Assert(stopped.IsCancellationRequested, "manual stop did not cancel the job");
        item.EndDispatch();
        Console.WriteLine("Visible jobs isolate process exit, late and duplicate window events, and manual stop.");
    }
    private static void TestStartupPhases()
    {
        var frequency = Stopwatch.Frequency;
        var origin = Stopwatch.GetTimestamp();
        Func<int, long> at = ms => origin + frequency * ms / 1000;
        var parent = new StartupMeasurement { StartedTicks = at(0), TotalMilliseconds = 100, PageSlotWaitMilliseconds = 2, StartupGateWaitMilliseconds = 3 };
        var timing = new BrowserStartupTiming { ClockFrequency = frequency, ParentSentTicks = at(10), CefReceivedTicks = at(20), CefUiStartTicks = at(30), HostCreatedTicks = at(40), BrowserCreatedTicks = at(50), AttachStartedTicks = at(52), AttachFinishedTicks = at(54), ShowStartedTicks = at(55), BrowserInitializedTicks = at(58), HostShownTicks = at(60), WorkerStartedTicks = at(65), HandlersReadyTicks = at(70), BrowserReadyTicks = at(90) };
        var sample = BrowserStartupPhaseSample.Create(parent, timing, at(100));
        var expected = new double[] { 2, 3, 10, 10, 10, 10, 10, 10, 30, 10, 5, 5, 20, 2, 5, 8, 32, 2 };
        for (int i = 0; i < expected.Length; i++) Assert(sample.Milliseconds[i].HasValue && Math.Abs(sample.Milliseconds[i].Value - expected[i]) < 0.1, "startup phase boundary incorrect: " + i);
        timing.BrowserInitializedTicks = 0;
        Assert(!BrowserStartupPhaseSample.Create(parent, timing, at(100)).Milliseconds[15].HasValue, "missing browser initialization timestamp accepted");
        timing.BrowserInitializedTicks = at(58);
        timing.WorkerStartedTicks = 0;
        Assert(!BrowserStartupPhaseSample.Create(parent, timing, at(100)).Milliseconds[10].HasValue, "missing worker timestamp accepted");
        timing.WorkerStartedTicks = at(65);
        timing.ClockFrequency = frequency + 1;
        var differentClock = BrowserStartupPhaseSample.Create(parent, timing, at(100));
        Assert(differentClock.Milliseconds[0].HasValue && differentClock.Milliseconds[1].HasValue && !differentClock.Milliseconds[2].HasValue && !differentClock.Milliseconds[9].HasValue, "mismatched clocks were not rejected");
        var legacy = BrowserStartupPhaseSample.Create(parent, null, at(100));
        Assert(legacy.Milliseconds[1].HasValue && !legacy.Milliseconds[4].HasValue, "legacy message compatibility failed");
        timing.ClockFrequency = frequency;
        timing.CefUiStartTicks = at(5);
        Assert(!BrowserStartupPhaseSample.Create(parent, timing, at(100)).Milliseconds[4].HasValue, "out-of-order timestamp accepted");
        Console.WriteLine("Startup phase boundaries, missing data and clock validation passed.");
    }
    private static async Task TestBrowserStartupGate()
    {
        var gate = new BrowserStartupGate(2);
        int max = 0;
        var tasks = new Task[40];
        for (int i = 0; i < tasks.Length; i++) tasks[i] = Task.Run(async () =>
        {
            using (var lease = await gate.AcquireAsync(CancellationToken.None))
            {
                var active = gate.Active;
                int seen;
                do { seen = Volatile.Read(ref max); if (seen >= active) break; } while (Interlocked.CompareExchange(ref max, active, seen) != seen);
                await Task.Delay(5);
            }
        });
        await Task.WhenAll(tasks);
        Assert(max <= 2 && max > 1 && gate.Active == 0 && gate.Waiting == 0, "startup concurrency was not bounded");
        var process = new ProcessItem { PageSlots = new SemaphoreSlim(1, 1) };
        process.MarkStartup("ready-task");
        Assert(process.FinishStartup("ready-task", true).HasValue && !process.FinishStartup("ready-task", true).HasValue, "READY timing was not recorded exactly once");
        process.MarkExitReason("超时");
        process.MarkExitReason("消费者取消");
        Assert(process.ExitReason == "超时", "original exit reason was overwritten");
        var lease2 = await gate.AcquireAsync(CancellationToken.None);
        process.PageSlots.Wait();
        process.Pending.TryAdd("task", new TaskCompletionSource<bool>());
        Assert(process.TrackStartup("task", lease2), "startup registration failed");
        Parallel.For(0, 100, i => { if (i % 2 == 0) process.FinishStartup("task"); else process.FailAll(); });
        Assert(gate.Active == 0 && process.PageSlots.CurrentCount == 1, "startup or page slot leaked or released twice");
        var expired = await gate.AcquireAsync(CancellationToken.None);
        Assert(expired.TryExpire() && !expired.TryExpire(), "startup timeout ownership incorrect");
        expired.Dispose(); expired.Dispose();
        Assert(gate.Active == 0, "expired startup permit leaked");
        var first = await gate.AcquireAsync(CancellationToken.None);
        var second = await gate.AcquireAsync(CancellationToken.None);
        using (var cancel = new CancellationTokenSource())
        {
            var waiting = gate.AcquireAsync(cancel.Token);
            cancel.Cancel();
            try { await waiting; throw new Exception("startup cancellation ignored"); } catch (OperationCanceledException) { }
        }
        first.Dispose(); second.Dispose();
        Assert(gate.Active == 0 && gate.Waiting == 0, "cancelled waiter leaked a permit");
        var readyLease = await gate.AcquireAsync(CancellationToken.None);
        readyLease.Finish(true);
        Assert(await readyLease.Completion && gate.Active == 0, "READY did not report successful startup");
        var failedLease = await gate.AcquireAsync(CancellationToken.None);
        failedLease.Dispose();
        Assert(!await failedLease.Completion && gate.Active == 0, "failed startup reported READY");
        var unlimited = new BrowserStartupGate(0);
        using var firstUnlimited = await unlimited.AcquireAsync(CancellationToken.None);
        using var secondUnlimited = await unlimited.AcquireAsync(CancellationToken.None);
        Assert(unlimited.Active == 2 && firstUnlimited.TryExpire(), "unlimited starts still need timeout tracking");
        firstUnlimited.Dispose();
        secondUnlimited.Finish(true);
        Assert(unlimited.Active == 0 && await secondUnlimited.Completion, "unlimited READY tracking");
        Console.WriteLine("Global browser startup limit, process exit, ready races, timeout and cancellation passed.");
    }
    private static async Task TestAcknowledgement()
    {
        Assert(CefTaskAcknowledgement.BackoffMilliseconds(1, 30000) == 1000 && CefTaskAcknowledgement.BackoffMilliseconds(2, 30000) == 2000 && CefTaskAcknowledgement.BackoffMilliseconds(10, 30000) == 30000, "process restart backoff invalid");
        var delivered = new CopyDataSendResult { Status = CopyDataSendStatus.Delivered };
        var rejected = new CopyDataSendResult { Status = CopyDataSendStatus.Rejected };
        var failed = new CopyDataSendResult { Status = CopyDataSendStatus.Failed, Win32Error = 1460 };
        var pending = new TaskCompletionSource<bool>();
        Assert(await CefTaskAcknowledgement.WaitAsync(rejected, pending.Task, 20, 20, CancellationToken.None, null) == CefAcknowledgementOutcome.Rejected, "explicit rejection not identified");
        Assert(await CefTaskAcknowledgement.WaitAsync(delivered, Task.FromResult(false), 20, 20, CancellationToken.None, null) == CefAcknowledgementOutcome.PageFailed, "explicit failure not identified");
        int timeout = 0;
        var late = new TaskCompletionSource<bool>();
        var waiting = CefTaskAcknowledgement.WaitAsync(failed, late.Task, 50, 1000, CancellationToken.None, () => Interlocked.Increment(ref timeout));
        await Task.Delay(120);
        Assert(!waiting.IsCompleted && timeout == 1, "recovery grace did not preserve pending task");
        late.SetResult(true);
        Assert(await waiting == CefAcknowledgementOutcome.Accepted, "late acknowledgement after uncertain send was not accepted");
        var unknown = new TaskCompletionSource<bool>();
        Assert(await CefTaskAcknowledgement.WaitAsync(failed, unknown.Task, 20, 20, CancellationToken.None, null) == CefAcknowledgementOutcome.Unknown, "uncertain task did not time out after grace");
        using (var cancellation = new CancellationTokenSource())
        {
            var cancelWait = CefTaskAcknowledgement.WaitAsync(delivered, unknown.Task, 1000, 1000, cancellation.Token, null);
            cancellation.Cancel();
            try { await cancelWait; throw new Exception("cancellation ignored"); } catch (OperationCanceledException) { }
        }
        Console.WriteLine("Acknowledgement rejection, failure, delayed success, uncertain timeout and cancellation passed.");
    }
    private static void TestMessageQueue()
    {
        var started = new ManualResetEventSlim();
        var resume = new ManualResetEventSlim();
        var received = new ConcurrentQueue<string>();
        using (var queue = new CefMessageQueue(message =>
        {
            if (message == "block") { started.Set(); resume.Wait(); }
            received.Enqueue(message);
        }, ex => { throw new Exception("queue consumer failed", ex); }, 2, 2, 1024))
        {
            Assert(queue.TryEnqueue("block", false), "initial queue item rejected");
            Assert(started.Wait(5000), "queue did not start");
            Assert(queue.TryEnqueue("log1", true) && queue.TryEnqueue("log2", true), "log queue rejected valid items");
            Assert(!queue.TryEnqueue("log3", true), "log capacity not enforced");
            Assert(queue.TryEnqueue("status1", false) && queue.TryEnqueue("status2", false), "log saturation blocked status");
            Assert(!queue.TryEnqueue("status3", false), "critical capacity not enforced");
            resume.Set();
            Assert(SpinWait.SpinUntil(() => received.Count == 5, 5000), "queue did not drain");
            var items = received.ToArray();
            Assert(items[0] == "block" && items[1] == "status1" && items[2] == "status2" && items[3] == "log1" && items[4] == "log2", "critical priority or FIFO failed");
            Assert(!queue.TryEnqueue(new string('x', 513), true), "byte limit not enforced");
        }
        int processed = 0;
        using (var queue = new CefMessageQueue(_ => Interlocked.Increment(ref processed), ex => { throw ex; }, 10000, 10000, 1024 * 1024))
        {
            Parallel.For(0, 8000, i => Assert(queue.TryEnqueue("并发" + i, i % 2 == 0), "concurrent enqueue rejected"));
            Assert(SpinWait.SpinUntil(() => Volatile.Read(ref processed) == 8000, 10000), "concurrent messages lost");
        }
        Console.WriteLine("Bounded priority queues, overflow, memory limit and 8000 concurrent messages passed.");
    }
    private sealed class Receiver : Form
    {
        protected override void DefWndProc(ref Message message)
        {
            if (message.Msg == 0x4a)
            {
                string text;
                int type;
                if (CopyDataMessage.TryRead(message.LParam, out text, out type))
                {
                    if (text == "reject") return;
                    if (text == "日志标记") { if (type != CopyDataMessage.LogMessage) return; }
                    else if (text == "slow") Thread.Sleep(2000);
                    else if (text != "中文与 emoji 🚗") return;
                    message.Result = (IntPtr)1;
                }
                return;
            }
            base.DefWndProc(ref message);
        }
    }
}
