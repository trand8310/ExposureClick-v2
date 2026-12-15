using Newtonsoft.Json.Linq;
using SharedCommunication;
using System.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CefClient
{
    // Accessed only on the WinForms thread. Each task owns a separate browser and host.
    internal sealed class BrowserSessionManager
    {
        private readonly Dictionary<string, BrowserSession> sessions = new Dictionary<string, BrowserSession>();
        private readonly HashSet<string> failedProxyGroups = new HashSet<string>();
        public event Action<string> Log;
        public delegate void StatusHandler(string taskId, string status, string error, BrowserStartupTiming timing, bool windowClosed = false);
        public event StatusHandler Status;

        public void Start(string taskId, JObject args, bool forceHidden, long receivedTicks = 0, long parentSentTicks = 0, long parentFrequency = 0)
        {
            string key = string.IsNullOrEmpty(taskId) ? Guid.NewGuid().ToString("N") : taskId;
            var groupId = (string)args?["proxyGroupId"];
            if (!string.IsNullOrEmpty(groupId) && failedProxyGroups.Contains(groupId)) { Status?.Invoke(taskId, "FAILED", "代理IP已失效", null); return; }
            if (sessions.ContainsKey(key)) { Log?.Invoke("忽略重复的浏览器任务: " + key); Status?.Invoke(taskId, "ACCEPTED", null, null); return; }
            BrowserSession session = null;
            try
            {
                var timing = new BrowserStartupTiming { ClockFrequency = Stopwatch.Frequency, CefReceivedTicks = receivedTicks, CefUiStartTicks = Stopwatch.GetTimestamp() };
                if (parentFrequency == Stopwatch.Frequency) timing.ParentSentTicks = parentSentTicks;
                session = new BrowserSession(args, forceHidden, timing);
                session.Log += message => Log?.Invoke(message);
                var statusGate = new object();
                bool accepted = false;
                BrowserStartupTiming pendingReady = null;
                session.Ready += ready =>
                {
                    lock (statusGate)
                    {
                        if (!accepted) pendingReady = ready.StartupTiming;
                        else Status?.Invoke(taskId, "READY", null, ready.StartupTiming);
                    }
                };
                session.ProxyFailed += (failed, error) =>
                {
                    Status?.Invoke(taskId, "PROXY_FAILED", error, null);
                    CancelProxyGroup(failed.ProxyGroupId, error);
                };
                session.TargetUrlLoaded += count => Status?.Invoke(taskId, "PV:" + count.ToString(System.Globalization.CultureInfo.InvariantCulture), null, null);
                session.Closed += closed =>
                {
                    if (sessions.Remove(key))
                        Status?.Invoke(taskId, closed.TaskSucceeded ? "COMPLETED" : "FAILED",
                            closed.TaskSucceeded ? null : (closed.TaskError ?? "页面提前关闭或任务被取消"), null, closed.WindowClosedByUser);
                };
                sessions.Add(key, session);
                session.Start();
                lock (statusGate)
                {
                    Status?.Invoke(taskId, "ACCEPTED", null, null);
                    accepted = true;
                    if (pendingReady != null) Status?.Invoke(taskId, "READY", null, pendingReady);
                }
            }
            catch (Exception ex)
            {
                Log?.Invoke("创建浏览器页面失败: " + ex.Message);
                if (sessions.Remove(key))
                {
                    if (session != null) session.Close();
                    Status?.Invoke(taskId, "FAILED", ex.ToString(), null);
                }
                else if (session == null) Status?.Invoke(taskId, "FAILED", ex.ToString(), null);
            }
        }
        public void CancelProxyGroup(string id, string reason)
        {
            if (string.IsNullOrEmpty(id)) return;
            failedProxyGroups.Add(id);
            foreach (var session in sessions.Values.Where(item => item.ProxyGroupId == id).ToArray())
                session.CancelProxy("代理IP已失效: " + reason);
        }
        public void EndProxyGroup(string id) { if (!string.IsNullOrEmpty(id)) failedProxyGroups.Remove(id); }
        public void CloseAll()
        {
            foreach (var session in sessions.Values.ToArray()) session.Close();
        }
    }
}
