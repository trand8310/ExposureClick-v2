using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

internal static class VisibleExitTest
{
    public static void Run(string source, DirectoryInfo root, string exe, bool sharedCache)
    {
        var cef = root.CreateSubdirectory("CefClient");
        var origin = new DirectoryInfo(Path.Combine(source, "CefClient"));
        foreach (var file in origin.EnumerateFiles()) file.CopyTo(Path.Combine(cef.FullName, file.Name));
        var locales = cef.CreateSubdirectory("locales");
        foreach (var file in origin.GetDirectories("locales").Single().EnumerateFiles())
            file.CopyTo(Path.Combine(locales.FullName, file.Name));

        if (sharedCache)
        {
            StaticCacheTest.RunAsync(root.FullName, exe).GetAwaiter().GetResult();
            return;
        }
        var config = Path.ChangeExtension(exe, ".dll.config");
        var doc = XDocument.Load(config);
        // 先验证随程序发布的配置会等待第一条任务结束，再关闭等待验证连续投递。
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.Wait).GetAwaiter().GetResult();
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.UvInterval).GetAwaiter().GetResult();
        var wait = doc.Descendants("add").Single(x => (string)x.Attribute("key") == "WaitForTaskCompletion");
        wait.SetAttributeValue("value", "false");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.Dispatch).GetAwaiter().GetResult();
        // 全局阈值 1，任务完成等待关闭。三个 UV 可以重叠，但下一条任务等活动页面降至 0。
        var threshold = doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefMaxActivePages");
        var originalThreshold = threshold.Attribute("value").Value;
        threshold.SetAttributeValue("value", "1");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.PageThreshold).GetAwaiter().GetResult();
        threshold.SetAttributeValue("value", originalThreshold);
        var waitUv = doc.Descendants("add").Single(x => (string)x.Attribute("key") == "WaitForUvCompletion");
        waitUv.SetAttributeValue("value", "true");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.UvSerial).GetAwaiter().GetResult();
        waitUv.SetAttributeValue("value", "false");
        doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefMaxPagesPerProcess")
            .SetAttributeValue("value", "1");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, timing: Timing.OneSlot).GetAwaiter().GetResult();
        CheckAsync(exe, cef.FullName, waitingForSlot: false).GetAwaiter().GetResult();
        CheckAsync(exe, cef.FullName, waitingForSlot: true).GetAwaiter().GetResult();
        doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefQueueStallTimeoutSeconds")
            .SetAttributeValue("value", "1");
        doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefPageTimeoutSeconds")
            .SetAttributeValue("value", "6");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, hidden: true).GetAwaiter().GetResult();

        // 留足页面名额，确保是工作者等待终态，而非受页面限流阻塞。
        doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefMaxPagesPerProcess")
            .SetAttributeValue("value", "4");
        wait.Remove(); // 模拟没有该开关的旧版配置，成功和失败都应在任务结束后继续。
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: true, hidden: true, waitForCompletion: true).GetAwaiter().GetResult();
    }

    private enum Timing { Wait, Dispatch, OneSlot, UvInterval, UvSerial, PageThreshold }

    private static async Task CheckAsync(string exe, string cef, bool waitingForSlot, bool hidden = false,
        bool waitForCompletion = false, Timing? timing = null)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var origin = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port;
        var hits = new ConcurrentQueue<string>();
        int batches = 0, devices = 0;
        var clock = Stopwatch.StartNew();
        var uvTiming = timing is Timing.UvInterval or Timing.UvSerial or Timing.PageThreshold;
        var pollTimes = new ConcurrentQueue<long>();
        var deviceTimes = new ConcurrentQueue<long>();
        var pageTimes = new ConcurrentQueue<long>();
        object Job(int id) => new { id, title = "local-" + id, client = "7",
            uv = id == 1 && uvTiming ? 3 : id == 1 && !waitingForSlot ? 2 : 1,
            pv = 1, sleep = uvTiming ? "4-5" : timing != null ? "6-7" : waitForCompletion && id == 1 ? "3-4" : "100-101",
            url = origin + "/page" + id };
        string Serve(string path)
        {
            if (path == "/task")
            {
                pollTimes.Enqueue(clock.ElapsedMilliseconds);
                var n = Interlocked.Increment(ref batches);
                if (timing == Timing.PageThreshold && n > 1) return """{"task":[]}""";
                if (hidden)
                    return JsonSerializer.Serialize(new { task = n == 1 ?
                        new object[] { new { id = 0, client = "7", uv = 1 }, Job(1), Job(2), Job(3), Job(4) } : Array.Empty<object>() });
                return JsonSerializer.Serialize(new { task = n switch {
                    1 => new[] { Job(1), Job(2) }, 2 => new[] { Job(3) }, 3 => new[] { Job(4) },
                    _ => Array.Empty<object>() } });
            }
            if (path == "/device")
            {
                deviceTimes.Enqueue(clock.ElapsedMilliseconds);
                Interlocked.Increment(ref devices);
                return """{"data":[{"ua":"Mozilla/5.0 Windows","sw":640,"sh":480}]}""";
            }
            if (path.StartsWith("/page", StringComparison.Ordinal))
            {
                if (!uvTiming || path == "/page1") pageTimes.Enqueue(clock.ElapsedMilliseconds);
                hits.Enqueue(path);
            }
            return "<html><title>Local process test</title><script>localStorage.setItem('test','1')</script></html>";
        }

        using var stop = new CancellationTokenSource();
        var serving = ServeAsync(server, Serve, stop.Token);
        var root = Path.GetDirectoryName(exe);
        File.WriteAllText(Path.Combine(root, "appSetting.json"), JsonSerializer.Serialize(new {
            TaskApiUrl = origin + "/task", DevApiUrl = origin + "/device", UsingSystemDevs = true,
            IsHiddenMode = hidden, EnableCache = hidden, GetTaskInterval = timing == Timing.PageThreshold ? 200 : 60000, MaxParallel = 1,
            // 串行模式不应使用已禁用的间隔，包括最后一个 UV 与下一条任务之间。
            UVInterval = timing == Timing.UvSerial ? 30000 : timing != null ? 1000 : waitingForSlot ? 100 : 60000
        }));
        using var main = Process.Start(new ProcessStartInfo(exe, "restart")
        { UseShellExecute = false, WorkingDirectory = root, WindowStyle = ProcessWindowStyle.Minimized });
        async Task Until(Func<bool> check, string action, int seconds = 15)
        {
            var timer = Stopwatch.StartNew();
            while (!check())
            {
                if (main.HasExited || timer.Elapsed.TotalSeconds >= seconds)
                {
                    throw new Exception($"Timeout: {action}. Polls={batches}, devices={devices}, pages={string.Join(",", hits)}");
                }
                await Task.Delay(50);
            }
        }
        try
        {
            await Until(() => hits.Contains("/page1"), "first page", 30);
            if (timing != null)
            {
                using var worker = FindTestProcess(cef);
                // 不等待任务结束时，最后一个 UV 和下一条任务可并发加载，HTTP 请求可能交换顺序。
                await Until(() => hits.Contains("/page2") && (!uvTiming || hits.Count >= 4), "all submitted pages", 25);
                var pages = pageTimes.ToArray();
                var requests = deviceTimes.ToArray();
                if (uvTiming)
                {
                    // 3 个 UV，页面各停留 4 秒。检查 UV 顺序和下一条任务的领取时机。
                    var serial = timing == Timing.UvSerial;
                    Console.WriteLine($"{timing}: page order {string.Join(", ", hits)}");
                    if (worker.HasExited || requests.Length != 4 || pages.Length != 3 || hits.Count != 4 ||
                        !hits.Take(serial ? 2 : 3).All(path => path == "/page1"))
                        throw new Exception($"Lost or replayed UV: {timing}, devices={requests.Length}");
                    var gaps = Enumerable.Range(1, 3).Select(i => requests[i] - pages[i - 1]).ToArray();
                    Console.WriteLine($"{timing}: UV=3, next device after each page (ms): {string.Join(", ", gaps)}");
                    if (timing == Timing.PageThreshold && pollTimes.Any(t => t > pages[0] + 500 && t < pages[2] + 3800))
                        throw new Exception("Producer fetched another batch above the page threshold");
                    if ((gaps[0] >= 4000) != serial || (gaps[1] >= 4000) != serial || (gaps[2] >= 4000) == serial ||
                        (!serial && (requests[1] - requests[0] < 900 || requests[2] - requests[1] < 900)))
                        throw new Exception($"UV and task wait modes are not independent: {timing}");
                    return;
                }
                var deviceMs = requests[1] - pages[0];
                var pageMs = pages[1] - pages[0];
                Console.WriteLine($"{timing}: UV=1, PID={worker.Id}, second device {deviceMs} ms, second page {pageMs} ms after page 1.");
                if (worker.HasExited || devices != 2 || !hits.SequenceEqual(new[] { "/page1", "/page2" }) ||
                    (deviceMs >= 6000) != (timing == Timing.Wait) || (pageMs >= 6000) != (timing != Timing.Dispatch))
                    throw new Exception($"Unexpected dispatch or page admission: {timing}");
                return;
            }
            if (waitForCompletion)
            {
                using var worker = FindTestProcess(cef, hidden);
                await Task.Delay(1200);
                if (Volatile.Read(ref devices) != 1) throw new Exception("Next job started before success");
                await Until(() => hits.Contains("/page2"), "worker resumed after success");
                await Task.Delay(1200);
                if (Volatile.Read(ref devices) != 2) throw new Exception("Next job started before timeout");
                await Until(() => hits.Contains("/page3"), "worker resumed after failure");
                if (worker.HasExited || !hits.SequenceEqual(new[] { "/page1", "/page2", "/page3" }))
                    throw new Exception("Completion mode lost, replayed or overlapped a task");
                Console.WriteLine("Worker waited before requesting the next device, resumed on success and timeout.");
                return;
            }
            if (waitingForSlot) await Until(() => Volatile.Read(ref devices) >= 2, "second task waiting for slot");
            using var first = FindTestProcess(cef, hidden);
            await Task.Delay(hidden ? 2700 : 450);
            if (first.HasExited) throw new Exception("Queue pressure killed a healthy process");
            var timer = Stopwatch.StartNew();
            first.Kill();
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Until(() => hits.Contains("/page2"), "queued task after CefClient exit");
            using var second = FindTestProcess(cef, hidden);
            if (hidden)
            {
                await Until(() => hits.Contains("/page3"), "page timeout released slot", 20);
                if (second.HasExited || !hits.SequenceEqual(new[] { "/page1", "/page2", "/page3" }))
                    throw new Exception($"Hidden job lost or replayed: {string.Join(",", hits)}");
                Console.WriteLine("Malformed task skipped, cache isolation, backlog, hidden recovery and page deadline passed.");
                return;
            }
            if (first.Id == second.Id || batches != 1) throw new Exception("Wrong process or redundant poll");
            Console.WriteLine($"Visible CefClient {first.Id} killed, queued page opened by {second.Id} in {timer.ElapsedMilliseconds} ms. Slot wait={waitingForSlot}");
            await Task.Delay(350);
            timer.Restart();
            if (!second.CloseMainWindow()) throw new Exception("No visible browser to close");
            await Until(() => hits.Contains("/page3"), "next poll after user closed page");
            if (second.HasExited || batches != 2 || !hits.SequenceEqual(new[] { "/page1", "/page2", "/page3" }))
                throw new Exception($"Unexpected replay or restart: {string.Join(",", hits)}");
            Console.WriteLine($"Window closed, next page opened in {timer.ElapsedMilliseconds} ms without process replacement or replay.");

            await Task.Delay(450);
            timer.Restart();
            second.Kill();
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Until(() => hits.Contains("/page4"), "next poll after process exit with empty queue");
            using var third = FindTestProcess(cef);
            if (batches != 3 || !hits.SequenceEqual(new[] { "/page1", "/page2", "/page3", "/page4" }))
                throw new Exception($"Unexpected replay or poll: {batches} ({string.Join(",", hits)})");
            Console.WriteLine($"Empty queue, one poll and a new process in {timer.ElapsedMilliseconds} ms.");

            if (!main.CloseMainWindow() || !main.WaitForExit(15000) || main.ExitCode != 0 || !third.WaitForExit(5000))
                throw new Exception("MainClient did not shut down with its child");
            if (batches != 3 || hits.Count != 4) throw new Exception("Shutdown triggered another task");
            Console.WriteLine("MainClient exited cleanly, no extra poll or task.");
        }
        finally
        {
            if (!main.HasExited && (!main.CloseMainWindow() || !main.WaitForExit(12000)))
            {
                main.Kill(true);
                main.WaitForExit();
            }
            stop.Cancel();
            try { await serving; } catch (OperationCanceledException) { }
        }
    }

    private static Process FindTestProcess(string cef, bool hidden = false)
    {
        var path = Path.Combine(cef, "CefClient.exe");
        foreach (var process in Process.GetProcessesByName("CefClient"))
        {
            try
            {
                if ((hidden || process.MainWindowHandle != IntPtr.Zero) &&
                    string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return process;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        throw new Exception("Visible CefClient not found in the isolated test directory");
    }

    internal static async Task ServeAsync(TcpListener server, Func<string, string> serve, CancellationToken token,
        Func<string, string, string, byte[]> customReply = null)
    {
        // Chromium 可能预建空闲连接，不能让它阻塞主程序的下一次请求。
        var requests = new System.Collections.Generic.List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
                requests.Add(RespondAsync(await server.AcceptTcpClientAsync(token)));
        }
        finally { await Task.WhenAll(requests); }

        async Task RespondAsync(TcpClient connection)
        {
            using var client = connection;
            try { await WriteReplyAsync(connection); }
            catch (IOException) { /* 结束 CefClient 时，预建连接可能被重置。 */ }
        }

        async Task WriteReplyAsync(TcpClient connection)
        {
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream);
            var request = await reader.ReadLineAsync(token);
            if (request == null) return;
            string header, cookie = null;
            while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync(token)))
                if (header.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                    cookie = header["Cookie:".Length..].Trim();
            var target = request.Split(' ')[1];
            var path = target.Split('?')[0];
            var body = serve(path);
            if (customReply != null)
            {
                await stream.WriteAsync(customReply(target, cookie, body), token);
                return;
            }
            var type = path == "/task" || path == "/device" ? "application/json" : "text/html";
            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), token);
        }
    }
}
