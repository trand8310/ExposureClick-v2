using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

internal static class StaticCacheTest
{
    public static async Task RunAsync(string root, string exe)
    {
        using var site = new TcpListener(IPAddress.Loopback, 0);
        site.Start();
        var origin = "http://127.0.0.1:" + ((IPEndPoint)site.LocalEndpoint).Port;
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var config = Path.ChangeExtension(exe, ".dll.config");
        var doc = XDocument.Load(config);
        var setting = doc.Descendants("add").Single(x => (string)x.Attribute("key") == "SharedCachePort");
        if ((string)setting.Attribute("value") != "0") throw new Exception("Expected automatic port by default");
        void SetTypes(string types, bool enabled = true, bool sameCookie = false, bool? jsFallback = null, int? minutes = null) => File.WriteAllText(Path.Combine(root, "appSetting.json"), JsonSerializer.Serialize(new
        {
            TaskApiUrl = origin + "/task", DevApiUrl = origin + "/device", UsingSystemDevs = true,
            AllowSameCookieCache = sameCookie, UseDefaultJsCacheDuration = jsFallback, DefaultJsCacheMinutes = minutes,
            EnableSharedCache = enabled, SharedCacheTypes = types, IsHiddenMode = true, EnableCache = false, GetTaskInterval = 250, UVInterval = 100, MaxParallel = 2
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));

        SetTypes("All", false);
        // 工作者 1 的页面保持打开，迫使第二条任务由另一个 CefClient 执行。
        var hits = new ConcurrentDictionary<string, int>();
        int jobs = 0;
        long firstDone = 0;
        string Serve(string path)
        {
            hits.AddOrUpdate(path, 1, (_, n) => n + 1);
            if (path == "/task")
            {
                if (jobs >= 2 || (jobs == 1 && (firstDone == 0 || Environment.TickCount64 - firstDone < 1200)))
                    return """{"task":[]}""";
                return JsonSerializer.Serialize(new { task = new[] { new { id = ++jobs, title = "local", client = "7",
                    uv = 1, pv = 1, sleep = "50-51", url = origin + "/index" } } });
            }
            if (path == "/device") return """{"data":[{"ua":"Mozilla/5.0 Windows","sw":640,"sh":480}]}""";
            if (path == "/index") return """
                <html><head><script src="/private.js"></script>
                <script src="/aged.js"></script><script src="/zero.js"></script><script src="/expired.js"></script>
                <script src="/dynamic"></script><script src="/wrong.js"></script>
                <script src="/nostore.js"></script><script src="/vary.js"></script>
                <script src="/short.js"></script><script src="/stale.js"></script><script src="/nocache.js"></script>
                <link rel="stylesheet" href="/style.css"><script src="/app.js"></script>
                <script src="/fallback.js?v=1"></script><script src="/same/fallback.js"></script>
                <script src="/session/auth.js"></script><script src="/user/profile.js"></script>
                <script src="/same/shared.js"></script><script src="/same/vary.js"></script>
                <script src="/same/query.js?v=LABEL"></script><script src="/same/private.js"></script>
                <script src="/same/set.js"></script><script src="/mixed/state.js"></script>
                <script src="/set.js"></script><script src="/version.js?v=LABEL"></script>
                </head><body><img src="/image.svg"><img src="/pixel.PNG?v=1">
                <img src="/shared-zero.svg"><img src="/shared-stale.svg"><img src="/shared-private.svg">
                <img src="/cdn.svg"><img src="/expired.svg"><img src="/private.svg"><img src="/unsigned.svg">
                <script>onload=()=>fetch(window.ok && window.fallback && getComputedStyle(document.body).color==='rgb(1, 2, 3)'
                && window.shared && window.varied && window.query==='LABEL' && window.mixed==='LABEL'
                && window.auth==='LABEL' && window.profile==='LABEL' && window.version==='LABEL'
                && document.images[0].naturalWidth===20 && document.images[1].naturalWidth===1 ? '/passed' : '/failed')</script></body></html>
                """;
            if (path == "/passed") Interlocked.CompareExchange(ref firstDone, Environment.TickCount64, 0);
            if (path == "/style.css") return "body {color:rgb(1,2,3)}";
            if (path == "/fallback.js") return "window.fallback=true;/*js-fallback-marker*/";
            if (path == "/app.js") return "window.ok=true;/*" + new string('x', 80000) + "*/";
            if (path.EndsWith(".svg")) return """<svg width="20" height="20" xmlns="http://www.w3.org/2000/svg"/>""";
            return "/*local*/";
        }

        using var cancel = new CancellationTokenSource();
        var serving = VisibleExitTest.ServeAsync(site, Serve, cancel.Token,
            (target, cookie, body) => Reply(target, cookie, body, jobs == 1 ? "A" : "B"));
        try
        {
            await CheckAsync("default-off", 2);
            if (Directory.Exists(Path.Combine(root, "CacheService", "Data")))
                throw new Exception("Cache service started while disabled");
            SetTypes("All");
            await CheckAsync("automatic-cold", 1);
            await CheckAsync("automatic-restart", 0);
            SetTypes("All", jsFallback: false);
            await CheckAsync("js-disabled", 0);
            SetTypes("All", sameCookie: true);
            await CheckAsync("same-cookie", 0, cookieRequests: 1);
            SetTypes("Images, Png, Style", sameCookie: true);
            await CheckAsync("png-css-only", 0);
            SetTypes("All", minutes: 2);
            setting.SetAttributeValue("value", port);
            doc.Save(config);
            await CheckAsync("fixed", 1);
            using (var occupied = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true })
            {
                occupied.Start();
                await CheckAsync("occupied", 2);
            }
            SetTypes("All", false);
            await CheckAsync("disabled-fixed", 2);
        }
        finally
        {
            cancel.Cancel();
            try { await serving; } catch (OperationCanceledException) { }
        }

        async Task CheckAsync(string stage, int publicRequests, int cookieRequests = 2)
        {
            jobs = 0;
            firstDone = 0;
            hits.Clear();
            using var main = Process.Start(new ProcessStartInfo(exe, "restart")
            { UseShellExecute = false, WorkingDirectory = root, WindowStyle = ProcessWindowStyle.Minimized });
            try
            {
                var timer = Stopwatch.StartNew();
                while (!main.HasExited && timer.Elapsed.TotalSeconds < 22 && !hits.ContainsKey("/failed") &&
                    (!hits.TryGetValue("/passed", out var n) || n < 2)) await Task.Delay(80);
                Console.WriteLine(stage + ": " + string.Join(", ", hits.Select(pair => $"{pair.Key}={pair.Value}")));
                foreach (var path in new[] { "/passed", "/index", "/private.js", "/nostore.js", "/vary.js", "/short.js",
                    "/aged.js", "/zero.js", "/expired.js", "/dynamic", "/wrong.js",
                    "/same/query.js", "/same/private.js", "/same/set.js", "/shared-zero.svg", "/shared-stale.svg", "/shared-private.svg",
                    "/session/auth.js", "/user/profile.js", "/set.js", "/nocache.js", "/stale.js", "/expired.svg", "/private.svg", "/unsigned.svg" })
                    if (!hits.TryGetValue(path, out var count) || count != 2) throw new Exception("Wrong bypass count: " + path);
                foreach (var path in new[] { "/same/shared.js", "/same/vary.js", "/same/fallback.js" })
                    if (!hits.TryGetValue(path, out var count) || count != cookieRequests)
                        throw new Exception("Wrong Cookie cache count: " + path);
                hits.TryGetValue("/fallback.js", out var fallbackCount);
                if (fallbackCount != (stage is "png-css-only" or "js-disabled" ? 2 : publicRequests))
                    throw new Exception("Wrong fallback JS request count");
                if (stage is "automatic-cold" or "fixed")
                {
                    var seconds = stage == "fixed" ? 120 : 300;
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (!Directory.EnumerateFiles(Path.Combine(root, "CacheService"), "*.cache", SearchOption.AllDirectories)
                        .Select(File.ReadAllBytes).Any(data => Encoding.UTF8.GetString(data).Contains("js-fallback-marker") &&
                            Math.Abs(BitConverter.ToInt64(data, 0) - now - seconds) < 25))
                        throw new Exception("Wrong stored JS lifetime");
                }
                if (stage == "same-cookie")
                {
                    foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "CacheService"), "*.cache", SearchOption.AllDirectories))
                        if (Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("cookie-response-marker"))
                            throw new Exception("Cookie response was persisted on disk");
                }
                foreach (var path in new[] { "/app.js", "/style.css", "/image.svg", "/cdn.svg", "/pixel.PNG" })
                {
                    hits.TryGetValue(path, out var count);
                    int expected = stage == "png-css-only" && path is ("/app.js" or "/image.svg" or "/cdn.svg") ? 2 : publicRequests;
                    if (count != expected) throw new Exception("Wrong shared cache count: " + path);
                }
            }
            finally
            {
                if (!main.HasExited) main.CloseMainWindow();
                if (!main.WaitForExit(12000)) throw new Exception("MainClient shutdown timeout");
            }
        }
    }

    private static byte[] Reply(string target, string cookie, string body, string label)
    {
        var path = target.Split('?')[0];
        // 前两个路径故意不返回 Vary，检查不同 Cookie 的隔离。/same/ 下的 HttpOnly Cookie 完全一致。
        body = path switch
        {
            "/index" => body.Replace("LABEL", label),
            "/session/auth.js" => $"window.auth='{(cookie == "sid=" + label ? label : "missing")}';",
            "/user/profile.js" => $"window.profile='{(cookie == "uid=" + label ? label : "missing")}';",
            "/same/fallback.js" => "/*cookie-response-marker*/",
            "/same/shared.js" => cookie == "shared=test-session" ? "window.shared=true;/*cookie-response-marker*/" : "",
            "/same/vary.js" => cookie == "shared=test-session" ? "window.varied=true;/*cookie-response-marker*/" : "",
            "/same/query.js" => $"window.query='{target.Last()}';/*cookie-response-marker*/",
            "/mixed/state.js" => cookie == "user=B" ? "window.mixed='B';" : "window.mixed='A';",
            "/version.js" => $"window.version='{target.Last()}';",
            _ => body
        };
        var type = path switch { "/style.css" => "text/css", _ when path.EndsWith(".svg") => "image/svg+xml", "/pixel.PNG" => "image/png",
            "/index" => "text/html", "/wrong.js" => "text/plain", "/task" or "/device" => "application/json", _ => "application/javascript" };
        var imageHeaders = $"Last-Modified: {DateTimeOffset.UtcNow.AddDays(-1):R}\r\nAccess-Control-Allow-Origin: *\r\nETag: \"test-image\"";
        var policy = path switch
        {
            "/index" => $"Cache-Control: no-store\r\nSet-Cookie: sid={label}; Path=/session/; HttpOnly\r\nSet-Cookie: uid={label}; Path=/user/" +
                "\r\nSet-Cookie: shared=test-session; Path=/same/; HttpOnly" +
                (label == "B" ? "\r\nSet-Cookie: user=B; Path=/mixed/" : ""),
            "/same/shared.js" or "/same/query.js" => "Cache-Control: s-maxage=300, max-age=0",
            "/same/vary.js" => "Cache-Control: public, max-age=300\r\nVary: Cookie",
            "/same/private.js" => "Cache-Control: private, max-age=300",
            "/same/set.js" => "Cache-Control: public, max-age=300\r\nSet-Cookie: ignored=1; Path=/unused/",
            "/mixed/state.js" => "Cache-Control: max-age=300",
            "/session/auth.js" or "/user/profile.js" or "/version.js" => "Cache-Control: max-age=300",
            "/set.js" => "Cache-Control: max-age=300\r\nSet-Cookie: sample=1; Path=/set/",
            "/private.js" => "Cache-Control: private, max-age=300",
            "/vary.js" => "Cache-Control: public, max-age=300\r\nVary: Cookie",
            "/fallback.js" or "/same/fallback.js" or "/dynamic" or "/wrong.js" => "ETag: \"v1\"",
            "/aged.js" => "Age: 300",
            "/zero.js" => "Cache-Control: max-age=0",
            "/expired.js" => "Expires: Thu, 01 Jan 1970 00:00:00 GMT",
            "/short.js" => "Cache-Control: public, max-age=1",
            "/nocache.js" => "Cache-Control: no-cache, max-age=300",
            "/stale.js" => "Cache-Control: max-age=300\r\nAge: 300",
            "/app.js" => "Cache-Control: max-age=600\r\nAge: 247",
            "/style.css" => $"Expires: {DateTimeOffset.UtcNow.AddMinutes(5):R}",
            "/pixel.PNG" => "Cache-Control: s-maxage=3153600, max-age=0",
            "/shared-zero.svg" => "Cache-Control: max-age=3600, s-maxage=0",
            "/shared-stale.svg" => "Cache-Control: s-maxage=60, max-age=3600\r\nAge: 60",
            "/shared-private.svg" => "Cache-Control: private, s-maxage=3600, max-age=0",
            "/image.svg" => imageHeaders,
            "/cdn.svg" => imageHeaders + "\r\nX-CCDN-CacheTTL: 31536000\r\nAge: 26347",
            "/expired.svg" => imageHeaders + "\r\nX-CCDN-CacheTTL: 31536000\r\nCache-Control: max-age=0",
            "/private.svg" => imageHeaders + "\r\nX-CCDN-CacheTTL: 31536000\r\nCache-Control: private",
            "/unsigned.svg" => "X-CCDN-CacheTTL: 31536000",
            _ => "Cache-Control: no-store"
        };
        var data = path == "/pixel.PNG"
            ? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")
            : Encoding.UTF8.GetBytes(body);
        if (path == "/app.js")
        {
            using var stream = new MemoryStream();
            using (var zip = new GZipStream(stream, CompressionLevel.Fastest, true)) zip.Write(data);
            data = stream.ToArray();
            policy += "\r\nContent-Encoding: gzip\r\nVary: Accept-Encoding";
        }
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\n{policy}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(head), .. data];
    }
}
