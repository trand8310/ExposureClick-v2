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
using Newtonsoft.Json;

namespace MainClient.Services
{
    internal sealed partial class TaskRuntime
    {
        private void ResolveMessage(string value)
        {
            var message = (JObject)JsonConvert.DeserializeObject(value);
            var name = message["Msg"].ToString();
            if (name.Equals("REG"))
            {
                var clientId = message["ClientId"].ToString();
                var jobError = (string)message["JobError"];
                if (((int?)message["PvProtocol"] ?? 0) != 1 && Interlocked.Increment(ref pvProtocolWarnings) == 1)
                {
                    logger.Warning("CefClient 不支持PV回传协议，可能是旧版本；实际程序路径={ProcessPath} ClientId={ClientId}，请同时更新 MainClient 和 CefClient", (string)message["ProcessPath"], clientId);
                    LogWriteLine("CefClient 版本不支持PV回传，请检查实际启动程序: " + (string)message["ProcessPath"]);
                }
                if (!string.IsNullOrEmpty(jobError)) logger.Warning("CefClient 子进程作业初始化失败，将使用残留进程清理兜底: {Error}", jobError);
                var windowHandle = new IntPtr(Convert.ToInt64(message["WindowHandle"].ToString()));
                if (processOfList.TryGetValue(clientId, out var client))
                {
                    client.ClientWindowHandle = windowHandle;
                }
            }
            else if (name.Equals("TASK_STATUS"))
            {
                ProcessItem client;
                if (processOfList.TryGetValue((string)message["ClientId"], out client))
                {
                    var status = (string)message["Status"];
                    var taskId = (string)message["TaskId"];
                    int pvSequence;
                    if (!string.IsNullOrEmpty(taskId) && status != null && status.StartsWith("PV:", StringComparison.Ordinal) && int.TryParse(status.Substring(3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out pvSequence))
                    {
                        var added = client.RecordPageViews(taskId, pvSequence);
                        if (added > 0)
                        {
                            Interlocked.Add(ref totalPageViews, added);
                            var received = Interlocked.Increment(ref pvMessagesReceived);
                            if (received == 1) logger.Information("已收到首条PV回传 ClientId={ClientId} TaskId={TaskId} 当前任务累计={Count}", (string)message["ClientId"], taskId, pvSequence);
                        }
                        else if (Interlocked.Increment(ref pvMessagesIgnored) == 1)
                            logger.Warning("PV回传未累计，任务可能已结束或消息重复 ClientId={ClientId} TaskId={TaskId} 当前任务累计={Count}", (string)message["ClientId"], taskId, pvSequence);
                    }
                    else if (!string.IsNullOrEmpty(taskId) && status == "PROXY_FAILED")
                    {
                        logger.Warning("代理连接失效，停止同组会话 ClientId={ClientId} TaskId={TaskId} 原因={Error}", (string)message["ClientId"], taskId, (string)message["Error"]);
                        client.ProxyFailed(taskId);
                    }
                    else if (!string.IsNullOrEmpty(taskId) && status == "READY")
                    {
                        var receivedTicks = Stopwatch.GetTimestamp();
                        var measurement = client.FinishStartupDetailed(taskId, true);
                        if (measurement != null)
                        {
                            Interlocked.Increment(ref totalReadyUv);

                        }
                        if (measurement != null && taskMetrics != null)
                        {
                            BrowserStartupTiming timing = null;
                            try { if (message["Timing"] is JObject timingObject) timing = timingObject.ToObject<BrowserStartupTiming>(); }
                            catch (Exception ex) { logger.Debug(ex, "浏览器初始化阶段数据不可用 TaskId={TaskId}", taskId); }
                            taskMetrics.Ready(measurement.TotalMilliseconds, BrowserStartupPhaseSample.Create(measurement, timing, receivedTicks));
                        }
                    }
                    else if (!string.IsNullOrEmpty(taskId) && (status == "ACCEPTED" || status == "COMPLETED" || status == "FAILED"))
                    {
                        var windowClosed = status == "FAILED" && (bool?)message["WindowClosed"] == true &&
                            !setting.IsHiddenMode && !applicationstop && !applicationrestart && !shuttingDown;
                        if (windowClosed && client.InterruptVisibleJob(taskId)) RequestNextTask(taskOfList);
                        var removed = client.Complete(taskId, status != "FAILED", status != "ACCEPTED");
                        if (windowClosed && removed) LogWriteLine($"CefClient 窗口已关闭，进程 {client.ProcessId} 可继续执行任务");
                        if (removed && taskMetrics != null) { if (status == "COMPLETED") taskMetrics.Completed(); else if (status == "FAILED") taskMetrics.Failed(); }
                        if (status == "FAILED") logger.Warning("CefClient 页面任务失败 ClientId={ClientId} 任务={TaskId} 原因={Error}", (string)message["ClientId"], taskId, (string)message["Error"] ?? "未提供");
                    }
                }
            }
            else if (name.Equals("OnTaskLogHandler"))
            {
                var logMessage = (string)message.SelectToken("Data.Message");
                if (logMessage != null) LogWriteLine(logMessage);
            }
        }

        private static CopyDataSendResult SendCefLoadMessage(ProcessItem clientProcess, JObject args, string taskId)
        {
            return CopyDataMessage.SendDetailed(clientProcess.ClientWindowHandle, JsonConvert.SerializeObject(new { Msg = "LOAD", TaskId = taskId, Data = args, SentAtTicks = Stopwatch.GetTimestamp(), ClockFrequency = Stopwatch.Frequency }));
        }
    }
}
