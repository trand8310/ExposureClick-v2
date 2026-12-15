using CefClient;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharedCommunication;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    private static int result = 1;
    private static readonly ConcurrentQueue<JObject> messages = new ConcurrentQueue<JObject>();
    private static int hits;
    private static int normalLogs;
    private static int slowPvCount;
    private static readonly ConcurrentQueue<string> proxyEvents = new ConcurrentQueue<string>();
    private static readonly ConcurrentQueue<string> cookieChecks = new ConcurrentQueue<string>();
    private static readonly ConcurrentQueue<string> consentResults = new ConcurrentQueue<string>();
    private static readonly ConcurrentQueue<string> randomLinkHits = new ConcurrentQueue<string>();
    private static int randomLinkDestinations;
    private static int rejectFirstStatus;
    private const int ConsentDelayMilliseconds = 2200;
    private const string ConsentFramePage = @"<!doctype html><iframe name='cookieFrame' src='/consent-page?early'
style='position:fixed;left:25px;top:40px;width:520px;height:400px;border:5px solid'></iframe>";

    private const string RandomLinksPage = @"<!doctype html><main>
<a href='#section'>Same-page anchor</a>
<a href='/random-link-destination' target='_blank'>New window</a>
<a href='/random-link-destination' download>Download</a>
<a href='/random-link-destination' aria-disabled='true'>Disabled</a>
<a href='http://['>Invalid URL</a>
<section id='section' style='padding-top:3000px;text-align:right'>
<a id='one' href='/random-link-destination?id=one'>Link 1</a>
<a id='two' href='/random-link-destination?id=two'>Link 2</a>
<a id='three' href='/random-link-destination?id=three'>Link 3</a>
<a id='four' href='/random-link-destination?id=four'>Link 4</a>
</section></main>
<script>
if (location.search === '?empty') document.querySelector('section').hidden = true;
let pointerType = '';
window.addEventListener('pointerdown', event => {
    if (event.isTrusted) pointerType = event.pointerType;
});
window.addEventListener('click', event => {
    const link = event.target.closest('a');
    if (!link) {
        navigator.sendBeacon('/random-link-hit?miss,' + [event.target.tagName, event.clientX, event.clientY, scrollY].join(','));
        return;
    }
    const hit = [link.id || 'excluded', event.isTrusted, scrollY > 0, pointerType].join(',');
    navigator.sendBeacon('/random-link-hit?' + hit);
    if (!location.search.startsWith('?jump') || !event.isTrusted || !link.id || scrollY <= 0)
        event.preventDefault();
});
</script>";

    private const string ConsentPage = @"<!doctype html><body style='min-height:2000px'>
<dialog><button id='acceptCookies'>Accept cookies</button></dialog>
<script>
const dialog = document.querySelector('dialog');
const button = document.querySelector('#acceptCookies');
let phase = 'waiting';
let openedAt = 0;
let firstWheelAt = 0;
let clickDelay = 0;
let prematureWheels = 0;
let mouseDown = false;
let mouseUp = false;
let nativeClick = false;
function openPopup() {
    openedAt = performance.now();
    phase = 'visible';
    dialog.showModal();
}
window.addEventListener('wheel', () => {
    if (!firstWheelAt) firstWheelAt = Math.round(performance.now());
    if (phase === 'waiting') {
        openPopup();
    } else if (phase === 'visible' || phase === 'closing') {
        prematureWheels++;
    }
});
button.addEventListener('mousedown', event => { mouseDown = event.isTrusted; });
button.addEventListener('mouseup', event => { mouseUp = event.isTrusted; });
button.addEventListener('click', event => {
    nativeClick = event.isTrusted && mouseDown && mouseUp;
    clickDelay = Math.round(performance.now() - openedAt);
    phase = 'closing';
    button.remove();
    setTimeout(() => { dialog.close(); phase = 'closed'; }, 750);
});
window.reportConsentTest = () => {
    fetch('/consent-result?' + [phase, clickDelay, prematureWheels, firstWheelAt, nativeClick].join(','));
    return null;
};
if (location.search === '?early') openPopup();
</script>";
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "owner") {
            var owner = Process.GetCurrentProcess();
            var argument = "hwnd=" + args[2] + " clientId=parent-crash --consumer-id=" + args[3] + " --owner-pid=" + owner.Id + " --owner-start-ticks=" + owner.StartTime.ToUniversalTime().Ticks;
            var cef = Process.Start(new ProcessStartInfo(args[1], argument) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(args[1]) });
            Console.WriteLine(cef.Id); Console.Out.Flush(); Thread.Sleep(60000); return 0;
        }
        if (args.Length != 1 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Pass the path to the built CefClient.exe.");
            return 1;
        }
        args[0] = Path.GetFullPath(args[0]);
        TestBrowserHostSizing();
        var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var stopping = new CancellationTokenSource();
        Task.Run(async () => {
            while (!stopping.IsCancellationRequested) {
                TcpClient client;
                try { client = await server.AcceptTcpClientAsync(); } catch { break; }
                _ = Task.Run(async () => { using (client) { try {
                    var stream = client.GetStream(); var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    string first = reader.ReadLine(); string line; string cookie = "";
                    while (!string.IsNullOrEmpty(line = reader.ReadLine())) if (line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) cookie = line.Substring(7).Trim();
                    // BrowserSession 的导航超时为 30 秒。此请求不应在超时前返回 200。
                    if (first != null && first.StartsWith("GET /hang ", StringComparison.Ordinal))
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, stopping.Token);
                        return;
                    }
                    if (first != null && first.Contains("/page")) Interlocked.Increment(ref hits);
                    var match = System.Text.RegularExpressions.Regex.Match(first ?? "", @"/(page|cookie-check)\?id=([0-2])(?:\s|&)");
                    string bodyText = "<html><body>local fixture</body></html>", cookieHeader = "";
                    if (first != null && first.StartsWith("GET /consent-page?", StringComparison.Ordinal))
                        bodyText = ConsentPage;
                    else if (first != null && first.StartsWith("GET /persistent-consent ", StringComparison.Ordinal))
                        bodyText = "<button id='acceptCookies'>OK</button>";
                    else if (first != null && first.StartsWith("GET /consent-frame ", StringComparison.Ordinal))
                        bodyText = ConsentFramePage;
                    else if (first != null && first.StartsWith("GET /consent-result?", StringComparison.Ordinal))
                        consentResults.Enqueue(first.Split(' ')[1].Substring("/consent-result?".Length));
                    else if (first != null && first.StartsWith("GET /random-links?", StringComparison.Ordinal))
                        bodyText = RandomLinksPage;
                    else if (first != null && first.StartsWith("POST /random-link-hit?", StringComparison.Ordinal))
                        randomLinkHits.Enqueue(first.Split(' ')[1].Substring("/random-link-hit?".Length));
                    else if (first != null && first.StartsWith("GET /random-link-destination?", StringComparison.Ordinal))
                        Interlocked.Increment(ref randomLinkDestinations);
                    else if (match.Success)
                    {
                        var id = match.Groups[2].Value;
                        if (match.Groups[1].Value == "page")
                        {
                            cookieChecks.Enqueue("page:" + id + ":" + cookie);
                            cookieHeader = "Set-Cookie: uv=" + id + "; Path=/\r\n";
                            bodyText = "<html><body><script>fetch('/cookie-check?id=" + id + "')</script></body></html>";
                        }
                        else cookieChecks.Enqueue("check:" + id + ":" + cookie);
                    }
                    byte[] body = Encoding.UTF8.GetBytes(bodyText);
                    byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n" + cookieHeader + "Content-Length: " + body.Length + "\r\n\r\n");
                    stream.Write(headers, 0, headers.Length); stream.Write(body, 0, body.Length);
                } catch { } } });
            }
        });
        using (var parent = new Receiver()) {
            parent.Shown += async (sender, e) => {
                Process child = null;
                var consumerId = "runtime-test-" + Guid.NewGuid().ToString("N");
                var cachePath = Path.Combine(Directory.GetParent(Path.GetDirectoryName(args[0])).FullName, "User Data", consumerId);
                try {
                    child = Process.Start(new ProcessStartInfo(args[0], "hwnd=" + parent.Handle.ToInt64() + " clientId=runtime-test isHiddenMode=False --consumer-id=" + consumerId) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(args[0]) });
                    var reg = await WaitFor(m => (string)m["Msg"] == "REG", 30000);
                    Assert((int?)reg["ProcessId"] == child.Id &&
                        string.Equals((string)reg["ProcessPath"], Path.GetFullPath(args[0]), StringComparison.OrdinalIgnoreCase),
                        "registration did not identify the launched CefClient apphost");
                    Assert(string.IsNullOrEmpty((string)reg["JobError"]), "child job initialization failed: " + (string)reg["JobError"]);
                    Assert((int?)reg["PvProtocol"] == 1, "PV protocol capability missing");
                    var hwnd = new IntPtr((long)reg["WindowHandle"]);
                    Assert(hwnd != IntPtr.Zero, "missing IPC window");
                    Console.WriteLine("IPC hwnd=" + hwnd + " main hwnd=" + child.MainWindowHandle);

                    for (int i = 0; i < 3; i++) {
                        var payload = new { Msg = "LOAD", TaskId = "task-" + i, SentAtTicks = Stopwatch.GetTimestamp(), ClockFrequency = Stopwatch.Frequency, Data = new { task = new { sleep = i == 0 ? "1-2" : "4-5", pv = 1 }, dev = new { ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/116.0.0.0 Safari/537.36", sw = 800, sh = 600, devicePixelRatio = 1 }, os = 4, isHiddenMode = true, isProxyMode = false, url = new[] { "http://127.0.0.1:" + port + "/page?id=" + i }, referer = new string[0], onceClick = false, click_jump = false } };
                        var json = JsonConvert.SerializeObject(payload);
                        Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, json)), "LOAD delivery failed");
                    }
                    var bad = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "bad", Data = new { isHiddenMode = true, os = 4, dev = new { ua = "test", sw = 800, sh = 600 } } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, bad)), "bad LOAD delivery failed");
                    int accepted = 0, completed = 0, ready = 0; bool overlap = true, failed = false, inspected = false;
                    var taskStages = new Dictionary<string, int>();
                    var taskPageViews = new HashSet<string>();
                    var until = DateTime.UtcNow.AddSeconds(45);
                    while ((completed < 3 || ready < 3 || !failed) && DateTime.UtcNow < until) {
                        JObject message;
                        while (messages.TryDequeue(out message)) {
                            if ((string)message["Msg"] == "OnTaskLogHandler") Console.WriteLine((string)message["Data"]["Message"]);
                            if ((string)message["Msg"] != "TASK_STATUS") continue;
                            var status = (string)message["Status"];
                            Console.WriteLine((string)message["TaskId"] + " " + status);
                            if ((string)message["TaskId"] == "bad") { if (status == "FAILED") { failed = true; Assert(!string.IsNullOrEmpty((string)message["Error"]), "failure reason missing"); } continue; }
                            if (status == "FAILED") throw new Exception($"browser task failed: {message["TaskId"]} {message["Error"]}");
                            var id = (string)message["TaskId"];
                            int stage; taskStages.TryGetValue(id, out stage);
                            if (status == "ACCEPTED") { Assert(stage == 0, "ACCEPTED out of order"); taskStages[id] = 1; }
                            if (status == "READY") { Assert(stage == 1, "READY out of order"); taskStages[id] = 2; }
                            if (status == "PV:1") { Assert(stage == 2 && taskPageViews.Add(id), "PV status missing or duplicated"); }
                            if (status == "COMPLETED") { Assert(stage == 2 && taskPageViews.Contains(id), "COMPLETED before PV"); taskStages[id] = 3; }
                            if (status == "ACCEPTED") accepted++;
                            if (status == "READY") { AssertTiming(message["Timing"] as JObject); ready++; }
                            if (status == "COMPLETED") { if (accepted < 3) overlap = false; completed++; }
                        }
                        if (!inspected && accepted >= 3) { AssertHiddenHosts(child.Id); inspected = true; }
                        if (child.HasExited) throw new Exception("child exited prematurely: " + child.ExitCode);
                        await Task.Delay(50);
                    }
                    Assert(accepted == 3 && ready == 3 && completed == 3 && overlap && failed && inspected, "overlapping browser sessions or failure isolation failed");
                    Assert(hits >= 3, "local fixture did not receive all three page requests: " + hits);
                    Assert(Volatile.Read(ref normalLogs) > 0, "ordinary CefClient logs were not returned to the parent");
                    var cookieDeadline = DateTime.UtcNow.AddSeconds(5);
                    while (cookieChecks.Count < 6 && DateTime.UtcNow < cookieDeadline) await Task.Delay(50);
                    var observedCookies = cookieChecks.ToArray();
                    for (int i = 0; i < 3; i++)
                    {
                        Assert(observedCookies.Contains("page:" + i + ":"), "new UV received another UV's cookie");
                        Assert(observedCookies.Contains("check:" + i + ":uv=" + i), "concurrent UV cookie was not isolated");
                    }
                    Console.WriteLine("Concurrent UV request contexts retain isolated cookies.");
                    await TestRandomLinksAsync(hwnd, port, "jump", 1, "随机链接跳转成功");
                    await TestRandomLinksAsync(hwnd, port, "jump-mobile", 1, "随机链接跳转成功", os: 1);
                    await TestRandomLinksAsync(hwnd, port, "retry", 3, "点击 3 次后未检测到跳转");
                    await TestRandomLinksAsync(hwnd, port, "empty", 0, "未找到可点击的页面链接");
                    Assert(Volatile.Read(ref randomLinkDestinations) == 2, "expected one link navigation per browser mode");
                    await TestCookieConsentAsync(hwnd, port, onceClick: false);
                    await TestCookieConsentAsync(hwnd, port, onceClick: true);
                    var persistent = JsonConvert.SerializeObject(new
                    {
                        Msg = "LOAD", TaskId = "persistent",
                        Data = new
                        {
                            task = new { sleep = "1", pv = 1, gdpr_delay = 500,
                                gdpr_js = Uri.EscapeDataString("document.querySelector('#acceptCookies')") },
                            dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 },
                            os = 4, isHiddenMode = true, isProxyMode = false, onceClick = true, consentTimeoutSeconds = 4,
                            url = new[] { "http://127.0.0.1:" + port + "/persistent-consent" }, referer = Array.Empty<string>()
                        }
                    });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, persistent)), "persistent dialog request");
                    var timedOut = await WaitFor(m => (string)m["TaskId"] == "persistent" && (string)m["Status"] == "FAILED", 20000);
                    Assert(((string)timedOut["Error"]).Contains("Cookie 弹窗等待关闭超过"), "wrong dialog failure");
                    Console.WriteLine("Persistent cookie dialog closed at the consent deadline.");
                    var proxyGroupId = "proxy-group-" + Guid.NewGuid().ToString("N");
                    var sibling = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "proxy-sibling", Data = new { proxyGroupId = proxyGroupId, task = new { sleep = "100-101", pv = 1 }, dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 }, os = 4, isHiddenMode = true, isProxyMode = false, url = new[] { "http://127.0.0.1:" + port + "/page?sibling" }, referer = new string[0], onceClick = false, click_jump = false } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, sibling)), "proxy sibling LOAD delivery failed");
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "proxy-sibling" && (string)m["Status"] == "READY", 10000);
                    var closedListener = new TcpListener(IPAddress.Loopback, 0); closedListener.Start();
                    var unavailablePort = ((IPEndPoint)closedListener.LocalEndpoint).Port; closedListener.Stop();
                    var proxyFailure = JObject.Parse(sibling);
                    proxyFailure["TaskId"] = "proxy-failure";
                    proxyFailure["Data"]["isProxyMode"] = true;
                    proxyFailure["Data"]["proxy_server"] = "127.0.0.1:" + unavailablePort;
                    proxyFailure["Data"]["url"] = JArray.FromObject(new[] { "http://proxy-test.invalid/" });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, proxyFailure.ToString(Formatting.None))), "proxy failure LOAD delivery failed");
                    var proxyDeadline = DateTime.UtcNow.AddSeconds(25);
                    while (DateTime.UtcNow < proxyDeadline && !(proxyEvents.Contains("proxy-failure:PROXY_FAILED") && proxyEvents.Contains("proxy-sibling:FAILED"))) await Task.Delay(50);
                    Assert(proxyEvents.Contains("proxy-failure:PROXY_FAILED") && proxyEvents.Contains("proxy-sibling:FAILED"), "proxy failure did not cancel sibling");
                    Console.WriteLine("Real proxy failure cancels sibling sessions in the same group.");
                    var expired = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "expired-proxy", Data = new { proxyDeadlineTimestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency, task = new { sleep = "1-2", pv = 1 }, dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 }, os = 4, isHiddenMode = true, isProxyMode = true, proxy_server = "", url = new[] { "http://127.0.0.1:" + port + "/page?expired" }, referer = new string[0], onceClick = false, click_jump = false } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, expired)), "expired proxy LOAD delivery failed");
                    var expiredStatus = await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "expired-proxy" && (string)m["Status"] == "FAILED", 10000);
                    Assert(((string)expiredStatus["Error"]).Contains("代理IP已到期"), "expired proxy reason missing");
                    var expiring = JObject.Parse(expired);
                    expiring["TaskId"] = "expiring-proxy";
                    expiring["Data"]["proxyDeadlineTimestamp"] = Stopwatch.GetTimestamp() + 6 * Stopwatch.Frequency;
                    expiring["Data"]["task"]["sleep"] = "100-101";
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, expiring.ToString(Formatting.None))), "expiring proxy LOAD delivery failed");
                    var expiringStatus = await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "expiring-proxy" && (string)m["Status"] == "FAILED", 15000);
                    Assert(((string)expiringStatus["Error"]).Contains("代理IP已到期"), "running session was not closed on proxy expiry");
                    Console.WriteLine("Expired proxy rejects new sessions and closes an active session.");
                    var slow = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "slow-task", Data = new { task = new { sleep = "1-2", pv = 1 }, dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 }, os = 4, isHiddenMode = true, isProxyMode = false, url = new[] { "http://127.0.0.1:" + port + "/hang" }, referer = new string[0], onceClick = false, click_jump = false } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, slow)), "slow LOAD delivery failed");
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "slow-task" && (string)m["Status"] == "READY", 10000);
                    var slowWatch = Stopwatch.StartNew();
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "slow-task" && (string)m["Status"] == "COMPLETED", 40000);
                    Assert(slowWatch.ElapsedMilliseconds >= 29000, "slow navigation was incorrectly reported as completed");
                    Assert(Volatile.Read(ref slowPvCount) == 0, "timed-out navigation incorrectly reported a PV");
                    Console.WriteLine("Slow navigation waits for the configured timeout and recovers.");
                    var refererTask = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "referer-task", Data = new { task = new { sleep = "1-2", pv = 1 }, dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 }, os = 4, isHiddenMode = true, isProxyMode = false, url = new[] { "http://127.0.0.1:" + port + "/page?target" }, referer = new[] { "http://127.0.0.1:" + port + "/page?referer" }, onceClick = false, click_jump = false } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, refererTask)), "referer LOAD delivery failed");
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "referer-task" && (string)m["Status"] == "PV:1", 20000);
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "referer-task" && (string)m["Status"] == "COMPLETED", 10000);
                    Console.WriteLine("Real browser source-page navigation and JS redirect completed.");
                    var active = JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = "stop-task", Data = new { task = new { sleep = "100-101", pv = 1 }, dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 }, os = 4, isHiddenMode = false, isProxyMode = false, url = new[] { "http://127.0.0.1:" + port + "/page?stop" }, referer = new string[0], onceClick = false, click_jump = false } });
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, active)), "active LOAD delivery failed");
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "stop-task" && (string)m["Status"] == "ACCEPTED", 10000);
                    AssertVisibleBrowser(child.Id);
                    var fallbackTask = JObject.Parse(active);
                    fallbackTask["TaskId"] = "fallback-test";
                    fallbackTask["Data"]["isHiddenMode"] = true;
                    Interlocked.Exchange(ref rejectFirstStatus, 1);
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, fallbackTask.ToString(Formatting.None))), "fallback-test LOAD delivery failed");
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "fallback-test" && (string)m["Status"] == "ACCEPTED", 10000);
                    await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "fallback-test" && (string)m["Status"] == "READY", 10000);
                    Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, "{\"Msg\":\"STOP\"}")), "STOP delivery failed");
                    var stopDeadline = DateTime.UtcNow.AddSeconds(20);
                    while (!child.HasExited && DateTime.UtcNow < stopDeadline) await Task.Delay(100);
                    Assert(child.HasExited && child.ExitCode == 0, "child did not stop cleanly");
                    child.Dispose(); child = null;
                    // 不传 hwnd/clientId，启动独立调试窗，使用测试专属的浏览器配置目录。
                    child = Process.Start(new ProcessStartInfo(args[0], "--consumer-id=" + consumerId + "-debug") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(args[0]) });
                    IntPtr debugWindow = IntPtr.Zero;
                    var debugDeadline = DateTime.UtcNow.AddSeconds(30);
                    while (debugWindow == IntPtr.Zero && DateTime.UtcNow < debugDeadline) { debugWindow = FindWindowByTitle(child.Id, "曝光浏览器"); await Task.Delay(100); }
                    Assert(debugWindow != IntPtr.Zero, "direct startup did not show the debug MainForm");
                    PostMessage(debugWindow, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    var closeDeadline = DateTime.UtcNow.AddSeconds(20);
                    while (!child.HasExited && DateTime.UtcNow < closeDeadline) await Task.Delay(100);
                    Assert(child.HasExited && child.ExitCode == 0, "debug process did not close cleanly");
                    child.Dispose(); child = null;
                    var hostPath = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
                    var ownerInfo = new ProcessStartInfo(hostPath, "owner \"" + args[0] + "\" " + parent.Handle.ToInt64() + " " + consumerId + "-crash") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                    using (var owner = Process.Start(ownerInfo)) {
                        var childLine = await owner.StandardOutput.ReadLineAsync();
                        using (var ownedCef = Process.GetProcessById(int.Parse(childLine))) {
                            var crashReg = await WaitFor(m => (string)m["Msg"] == "REG" && (string)m["ClientId"] == "parent-crash", 30000);
                            Assert(string.IsNullOrEmpty((string)crashReg["JobError"]), "crash-case job initialization failed");
                            var crashHwnd = new IntPtr((long)crashReg["WindowHandle"]);
                            Assert(await Task.Run(() => CopyDataMessage.Send(crashHwnd, active)), "crash-case LOAD delivery failed");
                            await WaitFor(m => (string)m["Msg"] == "TASK_STATUS" && (string)m["TaskId"] == "stop-task" && (string)m["Status"] == "ACCEPTED", 10000);
                            var childProcesses = new List<Process>();
                            var subprocessDeadline = DateTime.UtcNow.AddSeconds(15);
                            while (childProcesses.Count == 0 && DateTime.UtcNow < subprocessDeadline) {
                                using (var search = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE Name='CefSharp.BrowserSubprocess.exe' AND ParentProcessId=" + ownedCef.Id))
                                using (var rows = search.Get()) foreach (ManagementObject row in rows) using (row) { try { childProcesses.Add(Process.GetProcessById(Convert.ToInt32(row["ProcessId"]))); } catch (ArgumentException) { } }
                                if (childProcesses.Count == 0) await Task.Delay(100);
                            }
                            Assert(childProcesses.Count > 0, "no Chromium subprocess found for crash test");
                            owner.Kill(); owner.WaitForExit();
                            Assert(ownedCef.WaitForExit(10000), "CefClient survived owner crash");
                            foreach (var sub in childProcesses) { using (sub) Assert(sub.WaitForExit(10000), "Chromium subprocess survived owner crash"); }
                        }
                    }
                    Console.WriteLine("Owner crash exited CefClient and its Chromium subprocesses.");
                    Console.WriteLine("Real CefClient: background windows, three overlapping browsers, failure isolation, local loads, shutdown and direct debug UI passed.");
                    result = 0;
                } catch (Exception ex) { Console.WriteLine(ex); }
                finally
                {
                    if (child != null) { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } child.Dispose(); }
                    foreach (var profile in new[] { cachePath, cachePath + "-debug", cachePath + "-crash" })
                    {
                        try { if (Directory.Exists(profile)) Directory.Delete(profile, true); }
                        catch (IOException ex) { Console.Error.WriteLine(ex.Message); }
                    }
                    parent.Close();
                }
            };
            Application.Run(parent);
        }
        stopping.Cancel(); server.Stop(); return result;
    }
    private static void AssertTiming(JObject timing)
    {
        Assert(timing != null && (long)timing["ClockFrequency"] == Stopwatch.Frequency, "READY timing or frequency missing");
        string[] names = { "ParentSentTicks", "CefReceivedTicks", "CefUiStartTicks", "HostCreatedTicks", "BrowserCreatedTicks", "AttachStartedTicks", "AttachFinishedTicks", "ShowStartedTicks", "HostShownTicks", "WorkerStartedTicks", "HandlersReadyTicks", "BrowserReadyTicks" };
        long previous = 0;
        foreach (var name in names)
        {
            long value = (long)timing[name];
            Assert(value > 0 && value >= previous, "invalid READY timing order: " + name);
            previous = value;
        }
        Assert(Stopwatch.GetTimestamp() >= previous, "READY timing is ahead of parent clock");
    }
    private static void TestBrowserHostSizing()
    {
        var secondary = new System.Drawing.Rectangle(-1280, 32, 1280, 688);
        var oversized = new System.Drawing.Rectangle(-1500, 0, 1920, 1080);
        Assert(SharedUi.WindowLayout.Constrain(oversized, secondary) == secondary, "working area clamp failed");
        foreach (bool hidden in new[] { false, true })
        foreach (bool mobile in new[] { false, true })
        using (var host = new BrowserHostWindow(hidden))
        using (var browser = new Panel { Size = new System.Drawing.Size(200, 100) })
        {
            var viewport = mobile ? new System.Drawing.Size(360, 640) : new System.Drawing.Size(800, 600);
            var firstBounds = System.Drawing.Rectangle.Empty;
            host.VisibleChanged += (_, _) =>
            {
                if (host.Visible && firstBounds.IsEmpty) firstBounds = host.Bounds;
            };
            host.AttachBrowser(browser);
            host.ShowBrowser(viewport, mobile, 1.25f);
            Application.DoEvents();
            Assert(firstBounds == host.Bounds && browser.Width > 300, "host resized after its first appearance");
            Assert(SystemInformation.VirtualScreen.IntersectsWith(firstBounds) != hidden, "unexpected first host position");
            AssertHostSize(host, browser, hidden);
            host.Close();
        }
        foreach (bool hidden in new[] { true, false })
        using (var host = new BrowserHostWindow(hidden))
        using (var browser = new Panel { Size = new System.Drawing.Size(320, 480) })
        {
            host.AttachBrowser(browser);
            host.Show();
            Application.DoEvents();
            AssertHostSize(host, browser, hidden);
            browser.Size = new System.Drawing.Size(800, 600);
            Application.DoEvents();
            AssertHostSize(host, browser, hidden);
            browser.Size = new System.Drawing.Size(375, 667);
            Application.DoEvents();
            AssertHostSize(host, browser, hidden);
            var mobile = new System.Drawing.Size(390, 844);
            host.SetViewport(mobile, true);
            Application.DoEvents();
            AssertHostSize(host, browser, hidden);
            if (hidden)
                Assert(browser.Width == host.LogicalToDeviceUnits(mobile.Width), "host DPI was not used");
            else
            {
                var area = Screen.FromControl(host).WorkingArea;
                host.SetViewport(new System.Drawing.Size(area.Width * 2, area.Height * 2), false);
                Application.DoEvents();
                Assert(area.Contains(host.Bounds), "browser window outside working area");
                host.Size = new System.Drawing.Size(420, 380);
                Application.DoEvents();
                AssertHostSize(host, browser, false);
            }
            host.Close();
        }
        Console.WriteLine("Browser host follows control size after show and resize.");
    }
    private static void AssertHostSize(BrowserHostWindow host, Control browser, bool hidden)
    {
        Label label = null;
        foreach (Control control in host.Controls) if (control is Label) label = (Label)control;
        Assert(hidden ? label == null : label != null, "unexpected address bar for host mode");
        if (hidden) Assert(!SystemInformation.VirtualScreen.IntersectsWith(host.Bounds), "hidden host overlaps desktop");
        Assert(browser.Left == 0 && browser.Top == (label == null ? 0 : label.Bottom), "browser position incorrect");
        Assert(host.ClientSize.Width == browser.Right && host.ClientSize.Height == browser.Bottom, "host client area does not fit browser control");
    }
    private static async Task TestRandomLinksAsync(IntPtr hwnd, int port, string mode, int expectedClicks, string expectedLog, int os = 4)
    {
        var taskId = "random-links-" + mode;
        var request = JsonConvert.SerializeObject(new
        {
            Msg = "LOAD",
            TaskId = taskId,
            Data = new
            {
                task = new { sleep = "1", pv = 1 },
                dev = new
                {
                    ua = os == 1 ? "Mozilla/5.0 (Linux; Android 13) AppleWebKit/537.36 Chrome/116.0.0.0 Mobile Safari/537.36" : "Mozilla/5.0 Windows",
                    sw = os == 1 ? 1080 : 800,
                    sh = os == 1 ? 2400 : 600,
                    osv = "13.0.0"
                },
                os,
                isHiddenMode = true,
                isProxyMode = false,
                url = new[] { "http://127.0.0.1:" + port + "/random-links?" + mode },
                referer = new string[0],
                onceClick = false,
                click_jump = true
            }
        });

        Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, request)), "random link LOAD delivery failed");
        var sawLog = false;
        var outcomes = new List<string>();
        var status = await WaitFor(m =>
        {
            if ((string)m["Msg"] == "OnTaskLogHandler")
            {
                var log = (string)m["Data"]["Message"];
                if (log.Contains(expectedLog)) sawLog = true;
                if (log.StartsWith("随机链接", StringComparison.Ordinal)) outcomes.Add(log);
            }
            return (string)m["TaskId"] == taskId &&
                ((string)m["Status"] == "COMPLETED" || (string)m["Status"] == "FAILED");
        }, 25000);
        Assert((string)status["Status"] == "COMPLETED", "random link task failed: " + (string)status["Error"]);
        var details = string.Join(" | ", outcomes) + " => " + string.Join(" | ", randomLinkHits);
        Assert(sawLog, "missing random link outcome for " + mode + ": " + details);

        var linksClicked = new HashSet<string>();
        int clicks = 0;
        while (randomLinkHits.TryDequeue(out var hit))
        {
            var fields = hit.Split(',');
            Assert(fields.Length == 4 && fields[0] != "excluded" && fields[1] == "true" &&
                fields[2] == "true" && fields[3] == (os == 1 ? "touch" : "mouse"),
                "random link click was not a native click on a link scrolled into view: " + hit);
            Assert(linksClicked.Add(fields[0]), "random link was retried on the same destination: " + hit);
            clicks++;
        }
        Assert(clicks == expectedClicks, mode + " got " + clicks + " random link clicks: " + details);
        Console.WriteLine("Random links " + mode + " finished after " + clicks + " click(s).");
    }

    private static async Task TestCookieConsentAsync(IntPtr hwnd, int port, bool onceClick)
    {
        var taskId = onceClick ? "cookie-consent-early" : "cookie-consent-late";
        var request = JsonConvert.SerializeObject(new
        {
            Msg = "LOAD",
            TaskId = taskId,
            Data = new
            {
                task = new
                {
                    sleep = "1",
                    pv = 1,
                    gdpr_delay = ConsentDelayMilliseconds,
                    gdpr_js = Uri.EscapeDataString("document.querySelector('#acceptCookies')"),
                    jstext = Uri.EscapeDataString("window.reportConsentTest?.() ?? null")
                },
                dev = new { ua = "Mozilla/5.0 Windows", sw = 800, sh = 600 },
                os = 4,
                isHiddenMode = true,
                isProxyMode = false,
                url = new[] { "http://127.0.0.1:" + port + (onceClick ? "/consent-frame" : "/consent-page?late") },
                referer = new string[0],
                onceClick,
                click_jump = !onceClick
            }
        });

        Assert(await Task.Run(() => CopyDataMessage.Send(hwnd, request)), "cookie consent LOAD delivery failed");
        var consentLogs = new List<string>();
        var status = await WaitFor(m =>
        {
            if ((string)m["Msg"] == "OnTaskLogHandler")
            {
                var text = (string)m["Data"]["Message"];
                if (text.StartsWith("Cookie 确认", StringComparison.Ordinal))
                    consentLogs.Add(text);
            }
            return (string)m["TaskId"] == taskId &&
                ((string)m["Status"] == "COMPLETED" || (string)m["Status"] == "FAILED");
        }, 30000);
        Assert((string)status["Status"] == "COMPLETED", "cookie consent task failed: " + (string)status["Error"]);
        Assert(consentResults.TryDequeue(out var result), "browser action did not resume after the cookie dialog closed");
        var fields = result.Split(',');
        Assert(fields.Length == 5 && fields[0] == "closed" && fields[2] == "0", "browser actions ran while the dialog was visible: " + result);
        Assert(fields[4] == "true", "cookie consent did not receive a trusted mouse down, mouse up and click: " + result);
        Assert(consentLogs.SequenceEqual(new[] { "Cookie 确认按钮已找到", "Cookie 确认点击成功，弹窗已关闭" }),
            "cookie consent logs were not delivered in order: " + string.Join(", ", consentLogs));
        Assert(int.TryParse(fields[3], out var firstWheel) && firstWheel >= ConsentDelayMilliseconds - 25,
            "browser actions started before gdpr_delay elapsed: " + result);
        var minimumClickDelay = onceClick ? ConsentDelayMilliseconds + 1999 : 1999;
        Assert(int.TryParse(fields[1], out var delay) && delay >= minimumClickDelay && delay < minimumClickDelay + 1500,
            "cookie consent click was mistimed: " + result);
        Console.WriteLine(taskId + " clicked after " + delay + " ms. Browser actions waited for it to close.");
    }

    private static async Task<JObject> WaitFor(Func<JObject, bool> predicate, int timeout)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        while (DateTime.UtcNow < deadline) {
            JObject message; while (messages.TryDequeue(out message)) if (predicate(message)) return message;
            await Task.Delay(50);
        }
        throw new Exception("message timed out");
    }
    private delegate bool WindowCallback(IntPtr hwnd, IntPtr value);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr value);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maximum);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maximum);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    private static IntPtr FindWindowByTitle(int processId, string expected) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, value) => { uint owner; GetWindowThreadProcessId(window, out owner); if (owner == processId && IsWindowVisible(window)) { var title = new StringBuilder(256); GetWindowText(window, title, 256); if (title.ToString() == expected) found = window; } return true; }, IntPtr.Zero);
        return found;
    }
    private static void AssertVisibleBrowser(int processId) {
        int visible = 0;
        EnumWindows((window, value) => {
            uint owner; GetWindowThreadProcessId(window, out owner);
            if (owner == processId && IsWindowVisible(window)) {
                var cls = new StringBuilder(256); GetClassName(window, cls, 256);
                if (cls.ToString().StartsWith("WindowsForms10.Window.")) {
                    uint key, flags; byte alpha;
                    if (!GetLayeredWindowAttributes(window, out key, out alpha, out flags) || alpha > 0) visible++;
                }
            }
            return true;
        }, IntPtr.Zero);
        Assert(visible > 0, "visible mode did not show a browser window");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    private static void AssertHiddenHosts(int processId) {
        int browserWindows = 0;
        EnumWindows((window, value) => {
            uint owner; GetWindowThreadProcessId(window, out owner);
            if (owner == processId && IsWindowVisible(window)) {
                var title = new StringBuilder(256); GetWindowText(window, title, 256);
                if (title.ToString() == "曝光浏览器") throw new Exception("managed child showed debug MainForm");
                if (title.ToString() == "BrowserHostWindow") {
                    uint key, flags; byte alpha;
                    Assert(GetLayeredWindowAttributes(window, out key, out alpha, out flags) && alpha == 0, "browser host is not transparent");
                    Assert(GetWindowRect(window, out var rect) && !SystemInformation.VirtualScreen.IntersectsWith(
                        System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)), "transparent browser overlaps desktop");
                    browserWindows++;
                }
            }
            return true;
        }, IntPtr.Zero);
        Assert(browserWindows >= 2, "expected overlapping transparent WinForms browser hosts");
    }
    private static void Assert(bool condition, string text) { if (!condition) throw new Exception(text); }
    private sealed class Receiver : Form
    {
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x4a) { string text; if (CopyDataMessage.TryRead(m.LParam, out text)) { var parsed = JObject.Parse(text); if ((string)parsed["Msg"] == "TASK_STATUS" && ((string)parsed["TaskId"] == "proxy-failure" || (string)parsed["TaskId"] == "proxy-sibling")) proxyEvents.Enqueue((string)parsed["TaskId"] + ":" + (string)parsed["Status"]); if ((string)parsed["Msg"] == "OnTaskLogHandler") Interlocked.Increment(ref normalLogs); if ((string)parsed["TaskId"] == "slow-task" && (string)parsed["Status"] == "PV:1") Interlocked.Increment(ref slowPvCount); if ((string)parsed["Msg"] == "TASK_STATUS" && (string)parsed["TaskId"] == "fallback-test" && Interlocked.Exchange(ref rejectFirstStatus, 0) == 1) return; messages.Enqueue(parsed); m.Result = (IntPtr)1; } return; }
            base.WndProc(ref m);
        }
    }
}
