using MainClient.Common;
using MainClient.Models;
using MainClient.TaskManagement;
using Newtonsoft.Json.Linq;
using SharedCommunication;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using System.Net;
using System.Text.RegularExpressions;

namespace MainClient.Services
{
    internal sealed partial class TaskRuntime
    {
        private sealed class ProcessTerminationException(string message) : InvalidOperationException(message);
        private static readonly char[] delimiters = { '\r', '\n' };
        private bool PrepareCache(ProcessItem client, string taskId, int processIndex, int uv)
        {
            if (!useLocalCache) return false;
            if (!client.TryReserveCache(taskId, uv, out var needsCleanup)) return false;
            if (!needsCleanup) return true;
            var path = Path.Combine(AppContext.BaseDirectory, "User Data", processIndex.ToString(), $"s{uv}");
            var result = CefStartupStorageCleaner.CleanDirectory(path);
            if (!result.Success) throw new IOException(string.Join(Environment.NewLine, result.Errors));
            return true;
        }

        internal static (OSType Os, JObject Device, string Error) GetLocalDeviceForUv(
            DevHelper helper, IReadOnlyDictionary<int, List<string>> agents, int uaIndex, bool systemDevices, CancellationToken token)
        {
            // 3 是专用 iPad 列表。改用同属 iOS 的 iPhone 列表，不能在纯平板列表中反复抽取。
            int source = uaIndex == 3 ? 4 : uaIndex;
            if (!agents.TryGetValue(source, out var values) || values.Count == 0)
                return (OSType.OTHER, null, $"UA列表 {source} 为空");

            int start = Random.Shared.Next(values.Count);
            for (int i = 0; i < Math.Min(values.Count, 32); i++)
            {
                token.ThrowIfCancellationRequested();
                string ua = values[(start + i) % values.Count];
                if (string.IsNullOrWhiteSpace(ua)) continue;
                var os = systemDevices ? DevMan.GetOS(ua) : OSType.ANDROID;
                var screen = helper.GetDevScreen(ua, systemDevices ? DevHelper.DeviceScreenType.Auto : DevHelper.DeviceScreenType.Android);
                var dev = systemDevices ? new JObject() : helper.GetRandomDevByOS(os);
                dev["os"] = (int)os;
                dev["ua"] = ua;
                dev["sw"] = screen.Width;
                dev["sh"] = screen.Height;
                dev["devicePixelRatio"] = screen.DevicePixelRatio;
                if (MobileDeviceFilter.RejectionReason(os, dev) == null) return (os, dev, null);
            }
            return (OSType.OTHER, null, "本地未取得合适的设备");
        }

        private async Task WatchBrowserStartupAsync(Process process, ProcessItem client, string clientId, string taskId, BrowserStartupLease lease, CancellationToken token)
        {
            try
            {
                var timeout = RuntimeOptions.Read("CefBrowserStartTimeoutMs", 90000, 600000);
                var watch = Stopwatch.StartNew();
                Task completed;
                using (var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    completed = await Task.WhenAny(lease.Completion, Task.Delay(timeout, timeoutCancellation.Token)).ConfigureAwait(false);
                    timeoutCancellation.Cancel();
                }
                if (completed == lease.Completion)
                {
                    if (await lease.Completion.ConfigureAwait(false) && watch.ElapsedMilliseconds >= 5000)
                        logger.Information("浏览器初始化较慢 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 初始化耗时毫秒={ElapsedMs}", clientId, client.ProcessId, taskId, watch.ElapsedMilliseconds);
                    return;
                }
                if (token.IsCancellationRequested || !lease.TryExpire()) return;
                client.MarkExitReason("浏览器初始化超时");
                logger.Warning("浏览器初始化长时间未返回 READY，将结束 CefClient ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 超时毫秒={TimeoutMs} 未结束任务={Pending}", clientId, client.ProcessId, taskId, timeout, client.Pending.Count);
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) { logger.Error(ex, "结束初始化超时的 CefClient 失败 ClientId={ClientId}", clientId); }
                if (process.HasExited) FailProcessTasks(client);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.Warning(ex, "浏览器初始化监测失败 ClientId={ClientId} TaskId={TaskId}", clientId, taskId); }
        }

        private async Task ConsumeTasksAsync(int index, BlockingCollection<JToken> queue, CancellationToken token)
        {
            var processIndex = Convert.ToInt32(index);
            // 旧配置缺少开关时也等待任务结束，只有明确配置为 false 才提前取下一条。
            var waitForTaskCompletion = !bool.TryParse(System.Configuration.ConfigurationManager.AppSettings["WaitForTaskCompletion"],
                out var configuredWait) || configuredWait;
            bool.TryParse(System.Configuration.ConfigurationManager.AppSettings["WaitForUvCompletion"],
                out var waitForUvCompletion);
            var uvInterval = setting.UVInterval;
            var maxPages = RuntimeOptions.Read("CefMaxPagesPerProcess", RuntimeOptions.MaxPagesPerProcess, RuntimeOptions.MaxPagesPerProcess);
            if (index == 1)
            {
                var taskMode = waitForTaskCompletion ? "任务结束后取下一条" : "投递完取下一条";
                var uvMode = waitForUvCompletion ? "前一个 UV 结束后继续" : $"UV 执行间隔 {uvInterval} 毫秒";
                LogWriteLine($"本轮设置：{taskMode}，{uvMode}，每进程最多 {maxPages} 页，全局达到 {globalPages.Threshold} 页时暂停取新任务");
            }
            int jobTimeRandomSeed = setting.SubResetInterval * 60 + new Random(Guid.NewGuid().GetHashCode()).Next(-30, 30);

            bool jobFirst = true;
            ProcessItem client = null;
            Process process = null;
            int consecutiveUncertainFailures = 0;
            string currentClientId = null;
            int idleSeconds, stalledSeconds;
            if (!int.TryParse(System.Configuration.ConfigurationManager.AppSettings["CefIdleTimeoutSeconds"], out idleSeconds) || idleSeconds < 0) idleSeconds = 300;
            if (!int.TryParse(System.Configuration.ConfigurationManager.AppSettings["CefQueueStallTimeoutSeconds"], out stalledSeconds) || stalledSeconds < 0) stalledSeconds = 180;
            int pageTimeout = RuntimeOptions.Read("CefPageTimeoutSeconds", 600, 86400);
            int consentTimeout = RuntimeOptions.Read("CefConsentTimeoutSeconds", 30, 3600);
            var hardLimit = TimeSpan.FromSeconds(pageTimeout + 15);
            long lastProgress = Stopwatch.GetTimestamp();
            long idleSince = 0;
            using (var watchdogStop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var watchdog = Task.Run(async () =>
                {
                    long backlogSince = 0;
                    while (!watchdogStop.IsCancellationRequested)
                    {
                        try { await Task.Delay(1000, watchdogStop.Token); }
                        catch (OperationCanceledException) { break; }
                        var now = Stopwatch.GetTimestamp();
                        // 队列为空或正在交接时也要回收超时且无法自行关闭的页面。
                        var watchedProcess = process;
                        var watchedClient = client;
                        try
                        {
                            if (watchedProcess != null && watchedClient != null &&
                                watchedClient.HasOverduePage(hardLimit) &&
                                watchedClient.Terminate(watchedProcess, "页面超时且未返回终态"))
                                logger.Warning("页面超过总期限和关闭宽限期，结束 CefClient 进程={ProcessId} 未结束任务={Pending}",
                                    watchedClient.ProcessId, watchedClient.Pending.Count);
                        }
                        catch (Exception ex) { logger.Warning(ex, "回收超时页面失败 消费者={Consumer}", processIndex); }
                        if (applicationrestart || queue.Count == 0) { backlogSince = 0; continue; }
                        if (backlogSince == 0) backlogSince = now;
                        var progress = Interlocked.Read(ref lastProgress);
                        if (stalledSeconds == 0 || (now - Math.Max(backlogSince, progress)) / (double)Stopwatch.Frequency < stalledSeconds) continue;
                        // 排队可能是正常等待页面名额、设备或初始化。积压只告警，超时由各阶段独立处理。
                        logger.Warning("队列持续积压 消费者={Consumer} 队列={Count} 未结束页面={Pending} 全局活动页={ActivePages} 取任务阈值={PageThreshold}",
                            processIndex, queue.Count, watchedClient?.Pending.Count ?? 0, globalPages.Active, globalPages.Threshold);
                        backlogSince = now;
                    }
                });
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (process != null && client != null && client.TerminationRequested && !process.HasExited)
                        {
                            var exitDeadline = DateTime.UtcNow.AddSeconds(5);
                            while (!process.HasExited && DateTime.UtcNow < exitDeadline) await Task.Delay(100, token);
                            if (!process.HasExited) throw new InvalidOperationException("无法结束 CefClient，停止该消费者以避免重复进程。");
                        }
                        JToken job = null;
                        bool paused;
                        lock (handoffGate)
                        {
                            // 只有领取新任务才看全局页数。已领取的任务和未发送的进程重试不再经过此处。
                            paused = handoffPaused || globalPages.PauseIntake;
                            if (!paused && queue.TryTake(out job)) Interlocked.Increment(ref activeJobs);
                        }
                        if (paused) { await Task.Delay(200, token); continue; }
                        if (job == null && process == null) { await Task.Delay(200, token); continue; }
                        if (job == null)
                        {
                            await Task.Delay(200, token);
                            if (queue.IsCompleted) break;
                            if (!process.HasExited)
                            {
                                if (queue.Count == 0 && client.Pending.IsEmpty)
                                {
                                    var now = Stopwatch.GetTimestamp();
                                    if (idleSince == 0) idleSince = now;
                                    if (idleSeconds > 0 && (now - idleSince) / (double)Stopwatch.Frequency >= idleSeconds)
                                    {
                                        if (client.Terminate(process, "队列为空且进程空闲超时"))
                                            logger.Information("CefClient 空闲超时，结束进程 消费者={Consumer} 进程={ProcessId}", processIndex, process.Id);
                                        if (!process.WaitForExit(5000)) throw new InvalidOperationException("无法结束空闲的 CefClient，停止该消费者以避免重复进程。");
                                        process = null;
                                        client = null;
                                        jobFirst = true;
                                        idleSince = 0;
                                    }
                                }
                                else idleSince = 0;
                                continue;
                            }
                            // 两种模式都只在下一条任务到达时重建已退出的进程。
                            process = null;
                            client = null;
                            jobFirst = true;
                            continue;
                        }
                    retry_unsent:
                        if (job != null) { Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp()); idleSince = 0; }
                        ProcessItem dispatchOwner = null;
                        var workToken = token;
                        bool sentAny = false;
                        bool retryUnsent = false;
                        bool handlingJob = false;
                        try
                        {
                            if (job != null && restoredIds.ContainsKey((string)job["__restart_id"]) && !RestartHandoff.IsCurrentHour(job, DateTime.Now))
                            {
                                restoredHandoff.Complete(job);
                                restoredHandoff.DeleteIfEmpty();
                                byte ignoredId; restoredIds.TryRemove((string)job["__restart_id"], out ignoredId);
                                continue;
                            }
                        retry_start:
                            token.ThrowIfCancellationRequested();
                            if (process != null && process.HasExited) jobFirst = true;
                            if (jobFirst)
                            {
                                LogInfo($"创建进程:开始");
                                jobFirst = false;
                                jobTimeRandomSeed = setting.SubResetInterval * 60 + new Random(Guid.NewGuid().GetHashCode()).Next(-30, 30);
                                var clientId = Guid.NewGuid().ToString("N");
                                currentClientId = clientId;
                                var destFileName = Path.Combine(AppContext.BaseDirectory, "CefClient", "CefClient.exe");
                                if (!System.IO.File.Exists(destFileName)) throw new FileNotFoundException("找不到 CefClient 程序", destFileName);
                                client = new ProcessItem { ProcessId = 0, ClientWindowHandle = IntPtr.Zero, ProcessPath = destFileName, time = DateTime.Now, GlobalPages = globalPages, PageSlots = new SemaphoreSlim(maxPages, maxPages) };
                                process = null;
                                processOfList.TryAdd(clientId, client);
                                while (process == null && !token.IsCancellationRequested)
                                {
                                    process = CreateNewProcess(destFileName, this.selfWndHandle, clientId, processIndex);
                                    if (process == null)
                                    {
                                        consecutiveUncertainFailures++;
                                        var delay = CefTaskAcknowledgement.BackoffMilliseconds(consecutiveUncertainFailures, RuntimeOptions.Read("CefProcessRetryMaxMs", 30000, 600000));
                                        logger.Warning("CefClient 启动失败，{DelayMs} 毫秒后重试 ClientId={ClientId} 消费者={Consumer}", delay, clientId, processIndex);
                                        await Task.Delay(delay, token);
                                    }
                                }
                                token.ThrowIfCancellationRequested();
                                client.ProcessId = process.Id;
                                var registrationDeadline = DateTime.UtcNow.AddSeconds(30);
                                while (client.ClientWindowHandle == IntPtr.Zero && !process.HasExited && DateTime.UtcNow < registrationDeadline)
                                    await Task.Delay(100, token);
                                token.ThrowIfCancellationRequested();
                                if (client.ClientWindowHandle == IntPtr.Zero || process.HasExited)
                                {
                                    var exitedBeforeRegistration = process.HasExited;
                                    logger.Warning("CefClient 未成功注册 ClientId={ClientId} 进程={ProcessId} 消费者={Consumer} 进程已退出={Exited}", clientId, process.Id, processIndex, exitedBeforeRegistration);
                                    ProcessItem ignored;
                                    processOfList.TryRemove(clientId, out ignored);
                                    if (!exitedBeforeRegistration) client.MarkExitReason("进程注册超时");
                                    try { if (!exitedBeforeRegistration) process.Kill(); } catch (Exception ex) { logger.Warning(ex, "结束未注册的 CefClient 失败"); }
                                    var exitDeadline = DateTime.UtcNow.AddSeconds(5);
                                    while (!process.HasExited && DateTime.UtcNow < exitDeadline) await Task.Delay(100, token);
                                    if (!process.HasExited) throw new InvalidOperationException("无法结束未注册的 CefClient，停止该消费者以避免重复进程。");
                                    process = null;
                                    jobFirst = true;
                                    consecutiveUncertainFailures++;
                                    var delay = CefTaskAcknowledgement.BackoffMilliseconds(consecutiveUncertainFailures, RuntimeOptions.Read("CefProcessRetryMaxMs", 30000, 600000));
                                    logger.Warning("CefClient 注册失败，{DelayMs} 毫秒后重试 ClientId={ClientId}", delay, clientId);
                                    await Task.Delay(delay, token);
                                    goto retry_start;
                                }
                                try
                                {
                                    LogInfo($"创建进程:完成{process.MainModule.FileName}");
                                }
                                catch (Exception ex)
                                {
                                    Debug.WriteLine(ex.Message);
                                }

                                await Task.Delay(new Random().Next(500, 1000), token);
                            }

                            if (process.HasExited) { jobFirst = true; goto retry_start; }

                            // 两种模式都要中断旧进程上的等待。只有未进入跨进程发送的任务才能重试。
                            dispatchOwner = client;
                            workToken = client.BeginDispatch(token);

                            bool ProcessExited()
                            {
                                if (!process.HasExited) return false;
                                client.InterruptDispatch();
                                return true;
                            }

                            handlingJob = true;
                            var task = job as JObject;
                            if (ProcessExited()) workToken.ThrowIfCancellationRequested();
                            var title = task["title"].ToString();
                            var device_brands = task["device_brands"]?.ToString();
                            bool huichuanip = task["huichuanip"]?.ToString().Equals("on") ?? false;

                            int totalUv = Convert.ToInt32(task["uv"].ToString());
                            bool useProxy = setting.IsProxyMode;

                        redo_getip:
                            string proxy_server = string.Empty;
                            long proxyDeadlineTimestamp = 0;
                            string realIp = string.Empty;

                            workToken.ThrowIfCancellationRequested();
                            if (useProxy)
                            {
                                var proxyJSON = await proxyProvider.GetIPs(task, 1, workToken);
                                // 单调时钟与 CefClient 共用；从 API 返回时开始计算有效期。
                                proxyDeadlineTimestamp = setting.IpValiditySeconds > 0
                                    ? Stopwatch.GetTimestamp() + (long)setting.IpValiditySeconds * Stopwatch.Frequency : 0;

                                if (string.IsNullOrWhiteSpace(proxyJSON) || !proxyJSON.Contains(":") || proxyJSON.Contains("频繁") || proxyJSON.Contains("频率") || proxyJSON.Contains("错误") || proxyJSON.Contains("余额不足"))
                                {
                                    LogWriteLine("IP异常:" + proxyJSON);
                                    logger.Error("任务[{TaskId}]:,地区:{Address},IP异常{ProxyResponse}", task["id"]?.ToString(), task["address"]?.ToString(), proxyJSON);
                                    if (!string.IsNullOrWhiteSpace(proxyJSON) && (proxyJSON.Contains("错误") || proxyJSON.Contains("余额不足")))
                                    {
                                        await Task.Delay(new Random().Next(5000, 10000), workToken);
                                    }
                                    await Task.Delay(new Random().Next(100, 200), workToken);
                                    goto redo_getip;
                                }

                                JObject ipData = null;
                                string task_province = string.Empty;
                                string task_city = string.Empty;
                                if (proxyJSON.Contains("serialNo") && proxyJSON.Contains("realIp"))
                                {
                                    var jo = (JObject)JsonConvert.DeserializeObject(proxyJSON);
                                    if (jo["data"] is JArray)
                                    {
                                        proxy_server = $"{jo["data"].FirstOrDefault()["ip"]}:{jo["data"].FirstOrDefault()["port"]}";
                                        realIp = jo["data"].FirstOrDefault()["realIp"].ToString();
                                    }
                                    else
                                    {
                                        var _jo = (JObject)JsonConvert.DeserializeObject(jo["data"].ToString());
                                        proxy_server = $"{_jo["data"].FirstOrDefault()["ip"]}:{_jo["data"].FirstOrDefault()["port"]}";
                                        realIp = _jo["data"].FirstOrDefault()["realIp"].ToString();
                                    }
                                }
                                else if (proxyJSON.Contains("rip"))
                                {
                                    var jo = (JObject)JsonConvert.DeserializeObject(proxyJSON);
                                    if (jo["data"] is JArray)
                                    {
                                        proxy_server = $"{jo["data"].FirstOrDefault()["ip"]}:{jo["data"].FirstOrDefault()["port"]}";
                                        realIp = jo["data"].FirstOrDefault()["rip"].ToString();
                                    }
                                    else
                                    {
                                        var _jo = (JObject)JsonConvert.DeserializeObject(jo["data"].ToString());
                                        proxy_server = $"{_jo["data"].FirstOrDefault()["ip"]}:{_jo["data"].FirstOrDefault()["port"]}";
                                        realIp = _jo["data"].FirstOrDefault()["rip"].ToString();
                                    }
                                }
                                else
                                {
                                    ipData = (JObject)JsonConvert.DeserializeObject(proxyJSON);
                                    task_province = ipData["p"].ToString().Trim();
                                    task_city = ipData["c"].ToString().Trim();

                                    if (proxyJSON.Contains("data") && proxyJSON.Contains("success") && proxyJSON.Contains("province") && proxyJSON.Contains("city"))
                                    {
                                        ipData = (JObject)JsonConvert.DeserializeObject(ipData["data"].ToString());
                                        if (ipData["data"].Count() == 0)
                                        {
                                            LogWriteLine($"IP异常,{proxyJSON}");
                                            logger.Error("任务[{TaskId}]:,地区:{Address},IP异常{ProxyResponse}", task["id"]?.ToString(), task["address"]?.ToString(), proxyJSON);
                                            await Task.Delay(new Random().Next(50, 100), workToken);
                                            goto redo_getip;
                                        }
                                        var ipItem = ipData["data"].FirstOrDefault();
                                        proxyJSON = $"{ipItem["ip"].ToString().Trim()}:{ipItem["port"].ToString().Trim()}";
                                    }
                                    else
                                    {
                                        proxyJSON = ipData["data"].ToString().Trim();
                                    }
                                    string pattern = @"(?:(?:[0,1]?\d?\d|2[0-4]\d|25[0-5])\.){3}(?:[0,1]?\d?\d|2[0-4]\d|25[0-5]):\d{0,5}";
                                    if (!Regex.IsMatch(proxyJSON, pattern))
                                    {
                                        LogWriteLine($"IP异常,{proxyJSON}");
                                        logger.Error("任务[{TaskId}]:,地区:{Address},IP异常{ProxyResponse}", task["id"]?.ToString(), task["address"]?.ToString(), proxyJSON);
                                        await Task.Delay(new Random().Next(100, 200), workToken);
                                        goto redo_getip;
                                    }
                                    proxy_server = proxyJSON.Trim();
                                }

                                logger.Information("任务[{TaskId}]:{Title},IP:{RealIp},地区:{Address}", task["id"]?.ToString(), title, realIp, task["address"]?.ToString());
                                if (string.IsNullOrWhiteSpace(proxy_server) || !proxy_server.Contains(":"))
                                {
                                    LogWriteLine($"IP无效,{proxyJSON}");
                                    await Task.Delay(new Random().Next(200, 300), workToken);
                                    goto redo_getip;
                                }

                                if (setting.RealIp && string.IsNullOrWhiteSpace(realIp))
                                {
                                    realIp = await _proxyTester.GetIpInfo(proxy_server, cancellationToken: workToken, protocol: "http");
                                    if (string.IsNullOrWhiteSpace(realIp))
                                    {
                                        LogWriteLine("IP异常:" + proxyJSON);
                                        await Task.Delay(new Random().Next(200, 300), workToken);
                                        goto redo_getip;

                                    }
                                }
                            }
                            if (huichuanip && string.IsNullOrWhiteSpace(realIp))
                            {
                                realIp = await _proxyTester.GetIpInfo(null, cancellationToken: workToken, protocol: "http");
                                if (string.IsNullOrWhiteSpace(realIp))
                                {
                                    LogWriteLine("IP异常");
                                    await Task.Delay(new Random().Next(1000, 2000), workToken);
                                    goto redo_getip;
                                }
                            }

                            int abl = 100;
                            if (task.ContainsKey("abl") && int.TryParse(task["abl"].ToString(), out int ablr))
                            {
                                abl = ablr;
                            }

                            var clients = task["client"].ToString().Split(new string[] { "|" }, StringSplitOptions.RemoveEmptyEntries);
                            var uadict = new Dictionary<int, int>();
                            foreach (var ua in clients)
                            {
                                uadict.TryAdd(Convert.ToInt32(ua), 0);
                            }
                            List<string> urls = new List<string>();
                            List<string> referers = new List<string>();
                            if (task.ContainsKey("url") && !string.IsNullOrWhiteSpace(task["url"].ToString()))
                                urls = task["url"].ToString().Split(delimiters, StringSplitOptions.RemoveEmptyEntries).ToList();
                            if (task.ContainsKey("referer") && !string.IsNullOrWhiteSpace(task["referer"].ToString()))
                                referers = task["referer"].ToString().Split(delimiters, StringSplitOptions.RemoveEmptyEntries).ToList();

                            decimal all_click_num = 0;
                            if (task.ContainsKey("all-num"))
                            {
                                all_click_num = Convert.ToDecimal(task["all-num"].ToString());
                            }
                            decimal click_num = 0;
                            if (task.ContainsKey("click-num"))
                            {
                                click_num = Convert.ToDecimal(task["click-num"].ToString());
                            }

                            int click_rate = 0;
                            if (task.ContainsKey("click_rate"))
                            {
                                click_rate = Convert.ToInt32(task["click_rate"].ToString());
                            }

                            ProxyTaskGroup proxyGroup = null;
                            if (useProxy)
                            {
                                var groupId = Guid.NewGuid().ToString("N");
                                var groupClient = client;
                                proxyGroup = new ProxyTaskGroup(groupId, null, null,
                                    () => CopyDataMessage.Send(groupClient.ClientWindowHandle, JsonConvert.SerializeObject(new { Msg = "END_GROUP", GroupId = groupId })));
                            }
                            try
                            {
                                for (int uv = 1; uv <= totalUv; uv++)
                                {
                                    workToken.ThrowIfCancellationRequested();
                                    if (restoredIds.ContainsKey((string)job["__restart_id"]) && !RestartHandoff.IsCurrentHour(job, DateTime.Now))
                                    {
                                        logger.Information("自动重启恢复任务已跨小时，停止投递 TaskId={TaskId}", task["id"]?.ToString());
                                        break;
                                    }
                                    if ((proxyGroup != null && proxyGroup.IsStopped) || (proxyDeadlineTimestamp > 0 && Stopwatch.GetTimestamp() >= proxyDeadlineTimestamp))
                                    {
                                        LogWriteLine($"任务[{task["id"]}]代理IP已失效或超过有效时长 {setting.IpValiditySeconds} 秒，停止后续UV投递");
                                        break;
                                    }
                                    if (ProcessExited())
                                    {
                                        jobFirst = true;
                                        break;
                                    }
                                    #region 设备信息
                                    JObject dev;
                                    OSType os;
                                    void SkipDevice(string reason, Exception error = null)
                                    {
                                        logger.Warning(error, "任务[{TaskId}]跳过UV 消费者={Consumer} UV={Uv} 原因={Reason}",
                                            task["id"]?.ToString(), processIndex, uv, reason);
                                        LogWriteLine($"任务[{task["id"]}] {reason}，跳过 UV {uv}/{totalUv}");
                                    }
                                    try
                                    {
                                        bool systemDevices = setting.UsingSystemDevs;
                                        int uaIndex = 1;
                                        if (systemDevices)
                                        {
                                            uaIndex = uadict
                                                .OrderBy(x => x.Value / (x.Key == 1 ? abl / 100.0 : (100 - abl) / 100.0))
                                                .First().Key;
                                            uadict[uaIndex]++;
                                        }
                                        string error;
                                        if (systemDevices && uaIndex is 1 or 4 or 7)
                                        {
                                            os = uaIndex switch { 4 => OSType.IOS, 7 => OSType.WINDOWS, _ => OSType.ANDROID };
                                            // 补取设备沿用当前 UV 的系统、品牌和代理截止时间。
                                            using var request = proxyGroup == null ? null :
                                                CancellationTokenSource.CreateLinkedTokenSource(workToken, proxyGroup.Token);
                                            if (request != null && proxyDeadlineTimestamp > 0)
                                            {
                                                long remaining = proxyDeadlineTimestamp - Stopwatch.GetTimestamp();
                                                if (remaining <= 0) request.Cancel();
                                                else request.CancelAfter(TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency));
                                            }
                                            (dev, error) = await _devHelper.FetchDeviceAsync(os, device_brands, request?.Token ?? workToken);
                                        }
                                        else
                                        {
                                            (os, dev, error) = GetLocalDeviceForUv(_devHelper, ua_dic, uaIndex, systemDevices, workToken);
                                        }
                                        if (dev == null) { SkipDevice(error); continue; }
                                    }
                                    catch (OperationCanceledException) when (workToken.IsCancellationRequested) { throw; }
                                    catch (OperationCanceledException) when (proxyGroup != null)
                                    {
                                        LogWriteLine($"任务[{task["id"]}]获取设备期间代理已失效，停止后续UV投递");
                                        break;
                                    }
                                    catch (Exception ex)
                                    {
                                        SkipDevice(ex.Message, ex);
                                        continue;
                                    }
                                    #endregion

                                    #region 网址处理
                                    // 模板属于任务；每个 UV 都必须用自己的设备重新替换。
                                    var uvReferers = UrlHelper.FormatUrlTexts(referers, realIp, task, os, dev);
                                    var uvUrls = UrlHelper.FormatUrlTexts(urls, realIp, task, os, dev);
                                    #endregion

                                    var click_jump = false;
                                    if (click_rate > 0)
                                    {
                                        if (click_num == 0)
                                        {
                                            click_jump = true;
                                        }
                                        else
                                        {
                                            if (click_rate > 0 && all_click_num > 0 && (int)((click_num / all_click_num) * 100) < click_rate)
                                            {
                                                click_jump = true;
                                            }
                                        }
                                    }
                                    var args = new JObject();
                                    args["task"] = task;
                                    args["dev"] = dev;
                                    args["isProxyMode"] = useProxy;
                                    args["isHiddenMode"] = setting.IsHiddenMode;
                                    args["proxy_server"] = proxy_server;
                                    if (proxyGroup != null) args["proxyGroupId"] = proxyGroup.Id;
                                    if (proxyDeadlineTimestamp > 0) args["proxyDeadlineTimestamp"] = proxyDeadlineTimestamp;
                                    args["url"] = JArray.FromObject(uvUrls);
                                    args["referer"] = JArray.FromObject(uvReferers);
                                    args["click_jump"] = click_jump;
                                    args["onceClick"] = setting.OnceClick;
                                    args["os"] = (int)os;
                                    args["uv"] = uv;
                                    args["consumer_id"] = processIndex;
                                    args["pageTimeoutSeconds"] = pageTimeout;
                                    args["consentTimeoutSeconds"] = consentTimeout;

                                    var pageWaitWatch = Stopwatch.StartNew();
                                    var gateWaitWatch = new Stopwatch();
                                    BrowserStartupLease startupLease = null;
                                    bool pageSlotAcquired = false;
                                    using (var waitCancellation = proxyGroup == null ? CancellationTokenSource.CreateLinkedTokenSource(workToken) : CancellationTokenSource.CreateLinkedTokenSource(workToken, proxyGroup.Token))
                                    {
                                        if (proxyDeadlineTimestamp > 0)
                                        {
                                            double remainingMs = (proxyDeadlineTimestamp - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency;
                                            if (remainingMs <= 0) waitCancellation.Cancel();
                                            else waitCancellation.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(remainingMs, int.MaxValue)));
                                        }
                                        try
                                        {
                                            await client.AcquirePageAsync(waitCancellation.Token);
                                            pageSlotAcquired = true;
                                            pageWaitWatch.Stop();
                                            if (ProcessExited())
                                            {
                                                if (pageSlotAcquired) client.ReleasePage();
                                                jobFirst = true;
                                                break;
                                            }
                                            gateWaitWatch.Start();
                                            startupLease = await browserStartupGate.AcquireAsync(waitCancellation.Token);
                                            gateWaitWatch.Stop();
                                            waitCancellation.Token.ThrowIfCancellationRequested();
                                        }
                                        catch (OperationCanceledException) when (!workToken.IsCancellationRequested && ((proxyGroup != null && proxyGroup.IsStopped) || proxyDeadlineTimestamp > 0))
                                        {
                                            if (startupLease != null) startupLease.Dispose();
                                            if (pageSlotAcquired) client.ReleasePage();
                                            LogWriteLine($"任务[{task["id"]}]代理IP已过期，停止后续UV投递");
                                            break;
                                        }
                                        catch
                                        {
                                            if (startupLease != null) startupLease.Dispose();
                                            if (pageSlotAcquired) client.ReleasePage();
                                            throw;
                                        }
                                    }
                                    if (ProcessExited())
                                    {
                                        if (startupLease != null) startupLease.Dispose();
                                        if (pageSlotAcquired) client.ReleasePage();
                                        jobFirst = true;
                                        break;
                                    }
                                    if (proxyDeadlineTimestamp > 0 && Stopwatch.GetTimestamp() >= proxyDeadlineTimestamp)
                                    {
                                        if (startupLease != null) startupLease.Dispose();
                                        if (pageSlotAcquired) client.ReleasePage();
                                        LogWriteLine($"任务[{task["id"]}]代理IP已过期，停止后续UV投递");
                                        break;
                                    }
                                    if (restoredIds.ContainsKey((string)job["__restart_id"]) && !RestartHandoff.IsCurrentHour(job, DateTime.Now))
                                    {
                                        if (startupLease != null) startupLease.Dispose();
                                        if (pageSlotAcquired) client.ReleasePage();
                                        break;
                                    }
                                    var taskId = Guid.NewGuid().ToString("N");
                                    if (!client.RegisterProxyTask(taskId, proxyGroup))
                                    {
                                        if (startupLease != null) startupLease.Dispose();
                                        if (pageSlotAcquired) client.ReleasePage();
                                        break;
                                    }
                                    var acknowledgement = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                    client.MarkStartup(taskId, pageWaitWatch.Elapsed.TotalMilliseconds, gateWaitWatch.Elapsed.TotalMilliseconds);
                                    client.Pending.TryAdd(taskId, acknowledgement);
                                    if (!client.TrackStartup(taskId, startupLease))
                                    {
                                        startupLease.Dispose();
                                        client.Complete(taskId, false, true);
                                        throw new InvalidOperationException("无法登记浏览器初始化槽位。");
                                    }
                                    // 退出与登记可能并发；再次检查，确保不会遗留等待项。
                                    if (ProcessExited())
                                    {
                                        FailProcessTasks(client);
                                        jobFirst = true;
                                        break;
                                    }
                                    try
                                    {
                                        args["enableCache"] = PrepareCache(client, taskId, processIndex, uv);
                                    }
                                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                    {
                                        client.QuarantineCache(taskId);
                                        logger.Warning(ex, "缓存目录清理失败，本进程隔离该目录并改用内存缓存 UV={Uv}", uv);
                                        LogWriteLine($"缓存目录清理失败，UV {uv} 改用内存缓存");
                                        args["enableCache"] = false;
                                    }
                                    catch
                                    {
                                        client.Complete(taskId, false, true);
                                        throw;
                                    }
                                    dispatchOwner.TrackDispatchPage(taskId);
                                    _ = WatchBrowserStartupAsync(process, client, currentClientId, taskId, startupLease, token);
                                    var dispatchWatch = Stopwatch.StartNew();
                                    var sentResult = await Task.Run(() =>
                                    {
                                        if (ProcessExited() || workToken.IsCancellationRequested || (proxyGroup != null && proxyGroup.IsStopped) ||
                                            (proxyDeadlineTimestamp > 0 && Stopwatch.GetTimestamp() >= proxyDeadlineTimestamp)) return (CopyDataSendResult?)null;
                                        args["scaleFactor"] = Volatile.Read(ref scaleFactor);
                                        // 进入跨进程发送后无法证明对方没有接收，此后不再重发本条任务。
                                        sentAny = true;
                                        Interlocked.Increment(ref TotalUVCount);

                                        return SendCefLoadMessage(client, args, taskId);
                                    });
                                    if (!sentResult.HasValue)
                                    {
                                        client.Complete(taskId, false, true);
                                        workToken.ThrowIfCancellationRequested();
                                        LogWriteLine($"任务[{task["id"]}]代理IP已过期，停止后续UV投递");
                                        break;
                                    }
                                    var sent = sentResult.Value;
                                    int ackTimeout = RuntimeOptions.Read("CefTaskAcknowledgementTimeoutMs", 10000, 600000);
                                    int graceTimeout = RuntimeOptions.Read("CefTaskRecoveryGraceMs", 30000, 600000);
                                    var outcome = await CefTaskAcknowledgement.WaitAsync(sent, acknowledgement.Task, ackTimeout, graceTimeout, workToken,
                                        () => logger.Warning("CefClient 等待任务确认超时，进入恢复等待 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 传输结果={Transport} Win32错误={Error} 已等待毫秒={ElapsedMs} 未结束任务={Pending}", currentClientId, process.Id, taskId, sent.Status, sent.Win32Error, dispatchWatch.ElapsedMilliseconds, client.Pending.Count));
                                    if (outcome == CefAcknowledgementOutcome.Rejected)
                                    {
                                        if (client.Complete(taskId, false, true) && taskMetrics != null) taskMetrics.Rejected();
                                        logger.Warning("CefClient 任务消息被接收方拒绝；任务未提交 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 耗时毫秒={ElapsedMs}", currentClientId, process.Id, taskId, dispatchWatch.ElapsedMilliseconds);
                                        continue;
                                    }
                                    if (outcome == CefAcknowledgementOutcome.Accepted)
                                    {
                                        if (dispatchWatch.ElapsedMilliseconds >= ackTimeout || sent.Status != CopyDataSendStatus.Delivered)
                                            logger.Information("CefClient 任务延迟确认成功 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 传输结果={Transport} Win32错误={Error} 耗时毫秒={ElapsedMs}", currentClientId, process.Id, taskId, sent.Status, sent.Win32Error, dispatchWatch.ElapsedMilliseconds);
                                        consecutiveUncertainFailures = 0;
                                        Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                                    }
                                    else if (outcome == CefAcknowledgementOutcome.PageFailed && !process.HasExited)
                                    {
                                        logger.Warning("CefClient 页面在确认前失败 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 传输结果={Transport} 耗时毫秒={ElapsedMs}", currentClientId, process.Id, taskId, sent.Status, dispatchWatch.ElapsedMilliseconds);
                                        continue;
                                    }
                                    else
                                    {
                                        bool exited = process.HasExited;
                                        logger.Warning("CefClient 任务状态仍不确定 ClientId={ClientId} 进程={ProcessId} 任务={TaskId} 传输结果={Transport} Win32错误={Error} 进程已退出={Exited} 等待毫秒={ElapsedMs} 未结束任务={Pending}", currentClientId, process.Id, taskId, sent.Status, sent.Win32Error, exited, dispatchWatch.ElapsedMilliseconds, client.Pending.Count);
                                        if (!exited) client.MarkExitReason("任务确认状态不明");
                                        try { if (!exited && !process.HasExited) process.Kill(); } catch (Exception ex) { logger.Warning(ex, "结束状态不明的 CefClient 失败"); }
                                        if (!process.HasExited)
                                        {
                                            var exitDeadline = DateTime.UtcNow.AddSeconds(5);
                                            while (!process.HasExited && DateTime.UtcNow < exitDeadline) await Task.Delay(100, workToken);
                                            if (!process.HasExited) throw new ProcessTerminationException("无法结束状态不明的 CefClient，停止该消费者以避免重复进程。");
                                        }
                                        FailProcessTasks(client);
                                        jobFirst = true;
                                        consecutiveUncertainFailures++;
                                        var backoffMs = CefTaskAcknowledgement.BackoffMilliseconds(consecutiveUncertainFailures, RuntimeOptions.Read("CefProcessRetryMaxMs", 30000, 600000));
                                        logger.Warning("CefClient 重建退避 {DelayMs} 毫秒；不自动重发状态不明的任务 {TaskId}", backoffMs, taskId);
                                        await Task.Delay(backoffMs, workToken);
                                        break;
                                    }
                                    if (taskMetrics != null) taskMetrics.Accepted();

                                    if (click_rate > 0)
                                    {
                                        await taskApi.UpdateTaskAllNum(task["id"].ToString(), workToken);
                                        all_click_num++;
                                        if (click_jump)
                                        {
                                            click_num++;
                                            await taskApi.UpdateTaskClickNum(task["id"].ToString(), workToken);
                                        }
                                    }

                                    LogWriteLine($"提交任务[{task["id"]}]:{task["title"]},process=[{processIndex}],{(string.IsNullOrWhiteSpace(proxy_server) ? "no_proxy" : proxy_server)},{click_jump},{uv}/{totalUv}");

                                    // 最后一个 UV 之后由任务级开关决定是否等待，任务间隔在循环外统一处理。
                                    if (uv == totalUv) break;
                                    if (waitForUvCompletion)
                                    {
                                        await dispatchOwner.WaitForDispatchCompletionAsync(workToken);
                                    }
                                    else
                                    {
                                        var delayMs = uvInterval;
                                        if (proxyDeadlineTimestamp > 0)
                                        {
                                            var remainingMs = (proxyDeadlineTimestamp - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency;
                                            delayMs = (int)Math.Min(delayMs, Math.Max(0, Math.Ceiling(remainingMs)));
                                        }
                                        try
                                        {
                                            using (var delayCancellation = proxyGroup == null ? CancellationTokenSource.CreateLinkedTokenSource(workToken) : CancellationTokenSource.CreateLinkedTokenSource(workToken, proxyGroup.Token))
                                                await Task.Delay(delayMs, delayCancellation.Token);
                                        }
                                        catch (OperationCanceledException) when (!workToken.IsCancellationRequested && proxyGroup != null && proxyGroup.IsStopped) { break; }
                                    }
                                }
                            }
                            finally { if (proxyGroup != null) proxyGroup.EndDispatch(); }

                            workToken.ThrowIfCancellationRequested();
                            if (!waitForUvCompletion) await Task.Delay(uvInterval, workToken);

                            if (job != null && restoredIds.ContainsKey((string)job["__restart_id"]))
                            {
                                while (client != null && !client.Pending.IsEmpty && !process.HasExited) await Task.Delay(200, token);
                                if (process != null && !process.HasExited)
                                {
                                    restoredHandoff.Complete(job);
                                    restoredHandoff.DeleteIfEmpty();
                                    byte ignoredId; restoredIds.TryRemove((string)job["__restart_id"], out ignoredId);
                                }
                                else logger.Warning("恢复任务执行期间进程退出，保留交接记录以便排查 TaskId={TaskId}", task["id"]?.ToString());
                            }
                            handlingJob = false;
                            #region 清理代码
                            if (!jobFirst && !applicationrestart)
                            {
                                if (process != null && !process.HasExited && setting.SubResetInterval > 0 && ((TimeSpan)(System.DateTime.Now - process.StartTime)).TotalSeconds > jobTimeRandomSeed)
                                {
                                    jobFirst = true;
                                    if (process != null && !process.HasExited && client.BeginScheduledRestart())
                                    {
                                        try
                                        {
                                            LogInfo($"清理进程:开始{client.ProcessPath}");
                                            int graceSeconds;
                                            if (!int.TryParse(System.Configuration.ConfigurationManager.AppSettings["CefProcessRestartGraceSeconds"], out graceSeconds) || graceSeconds < 0) graceSeconds = 120;
                                            var deadline = DateTime.UtcNow.AddSeconds(graceSeconds);
                                            while (client.Pending.Count > 0 && !process.HasExited && DateTime.UtcNow < deadline)
                                                await Task.Delay(500, token);
                                            if (client.Pending.Count > 0 && !process.HasExited) logger.Warning("CefClient 重启等待超时，仍有 {Count} 个页面未结束", client.Pending.Count);
                                            client.Terminate(process, "定时重启 CefClient", true);
                                        }
                                        finally { client.EndScheduledRestart(); }
                                    }
                                }
                            }
                            #endregion
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested && workToken.IsCancellationRequested)
                        {
                            // 上一条任务占满页面时，下一条可能已出队但尚未发送。保留它及 activeJobs 计数。
                            retryUnsent = !sentAny && !applicationstop && !shuttingDown;
                        }
                        catch (Exception ex) when (handlingJob && !token.IsCancellationRequested &&
                            ex is not OutOfMemoryException && ex is not ProcessTerminationException)
                        {
                            // 输入、代理和统计接口失败只结束当前任务，已发送的页面按原协议等待终态。
                            logger.Error(ex, "任务处理失败，继续下一条 TaskId={TaskId} 已尝试发送={Sent}", job["id"], sentAny);
                            LogWriteLine($"任务[{job["id"]}]处理失败，继续下一条：{ex.Message}");
                        }
                        finally
                        {
                            try
                            {
                                // 关闭一个窗口会取消当前投递，但其他已投递页面仍需等待。只有整轮停止才能跳过等待。
                                if (waitForTaskCompletion && sentAny && !token.IsCancellationRequested)
                                    await dispatchOwner.WaitForDispatchCompletionAsync(token);
                            }
                            finally
                            {
                                dispatchOwner?.EndDispatch();
                                if (!setting.IsHiddenMode && sentAny && workToken.IsCancellationRequested && !token.IsCancellationRequested)
                                    RequestNextTask(queue);
                                if (job != null && !retryUnsent) Interlocked.Decrement(ref activeJobs);
                            }
                        }
                        if (retryUnsent) goto retry_unsent;
                    }
                }
                finally
                {
                    watchdogStop.Cancel();
                    try { await watchdog; } catch (OperationCanceledException) { }
                    // 手动停止期间不要提前结束 CefClient；关闭程序时仍立即清理。
                    var grace = Volatile.Read(ref manualStopGrace);
                    if (grace != null && !shuttingDown) await grace;
                    try
                    {
                        if (process != null && !process.HasExited)
                        {
                            if (client != null) client.MarkExitReason(token.IsCancellationRequested ? "消费者取消" : "消费者结束");
                            process.Kill();
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex)
                    {
                        logger.Warning(ex, "清理本轮 CefClient 进程失败");
                    }
                }
            }
        }
    }
}
