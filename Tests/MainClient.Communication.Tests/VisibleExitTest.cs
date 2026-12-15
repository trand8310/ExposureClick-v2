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
    public static void Run(string source, DirectoryInfo root, string exe)
    {
        var cef = root.CreateSubdirectory("CefClient");
        var origin = new DirectoryInfo(Path.Combine(source, "CefClient"));
        foreach (var file in origin.EnumerateFiles()) file.CopyTo(Path.Combine(cef.FullName, file.Name));
        var locales = cef.CreateSubdirectory("locales");
        foreach (var file in origin.GetDirectories("locales").Single().EnumerateFiles())
            file.CopyTo(Path.Combine(locales.FullName, file.Name));

        var config = Path.ChangeExtension(exe, ".dll.config");
        var doc = XDocument.Load(config);
        doc.Descendants("add").Single(x => (string)x.Attribute("key") == "CefMaxPagesPerProcess")
            .SetAttributeValue("value", "1");
        doc.Save(config);
        CheckAsync(exe, cef.FullName, waitingForSlot: false).GetAwaiter().GetResult();
        CheckAsync(exe, cef.FullName, waitingForSlot: true).GetAwaiter().GetResult();
    }

    private static async Task CheckAsync(string exe, string cef, bool waitingForSlot)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var origin = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port;
        var hits = new ConcurrentQueue<string>();
        int batches = 0, devices = 0;
        object Job(int id) => new { id, title = "local-" + id, client = "7", uv = id == 1 && !waitingForSlot ? 2 : 1,
            pv = 1, sleep = "100-101", url = origin + "/page" + id };
        string Serve(string path)
        {
            if (path == "/task")
            {
                var n = Interlocked.Increment(ref batches);
                return JsonSerializer.Serialize(new { task = n switch {
                    1 => new[] { Job(1), Job(2) }, 2 => new[] { Job(3) }, 3 => new[] { Job(4) },
                    _ => Array.Empty<object>() } });
            }
            if (path == "/device")
            {
                Interlocked.Increment(ref devices);
                return """{"data":[{"ua":"Mozilla/5.0 Windows","sw":640,"sh":480}]}""";
            }
            if (path.StartsWith("/page", StringComparison.Ordinal)) hits.Enqueue(path);
            return "<html><title>Local process test</title></html>";
        }

        using var stop = new CancellationTokenSource();
        var serving = ServeAsync(server, Serve, stop.Token);
        var root = Path.GetDirectoryName(exe);
        File.WriteAllText(Path.Combine(root, "appSetting.json"), JsonSerializer.Serialize(new {
            TaskApiUrl = origin + "/task", DevApiUrl = origin + "/device", UsingSystemDevs = true,
            IsHiddenMode = false, GetTaskInterval = 60000, UVInterval = waitingForSlot ? 100 : 60000, MaxParallel = 1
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
            if (waitingForSlot) await Until(() => Volatile.Read(ref devices) >= 2, "second task waiting for slot");
            await Task.Delay(450);
            using var first = FindTestProcess(cef);
            var timer = Stopwatch.StartNew();
            first.Kill();
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Until(() => hits.Contains("/page2"), "queued task after CefClient exit");
            using var second = FindTestProcess(cef);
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

    private static Process FindTestProcess(string cef)
    {
        var path = Path.Combine(cef, "CefClient.exe");
        foreach (var process in Process.GetProcessesByName("CefClient"))
        {
            try
            {
                if (process.MainWindowHandle != IntPtr.Zero &&
                    string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return process;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        throw new Exception("Visible CefClient not found in the isolated test directory");
    }

    private static async Task ServeAsync(TcpListener server, Func<string, string> serve, CancellationToken token)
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
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(token))) { }
            var path = request.Split(' ')[1].Split('?')[0];
            var body = serve(path);
            var type = path == "/task" || path == "/device" ? "application/json" : "text/html";
            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), token);
        }
    }
}
