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
        private SemaphoreSlim pollWait;

        private void RequestNextTask(BlockingCollection<JToken> queue)
        {
            // 只提前结束本次轮询间隔。已有排队任务、正在获取或已停止时不另起请求。
            lock (handoffGate)
            {
                if (applicationstop || applicationrestart || shuttingDown || queue == null ||
                    queue != taskOfList || pollWait == null || queue.Count != 0) return;
                pollWait.Release();
                pollWait = null;
            }
        }

        internal static bool ValidJob(JToken item)
        {
            if (item is not JObject job || string.IsNullOrWhiteSpace(job["title"]?.ToString()) ||
                !int.TryParse(job["uv"]?.ToString(), out int uv) || uv <= 0 || uv == int.MaxValue)
                return false;
            var clients = job["client"]?.ToString().Split('|', StringSplitOptions.RemoveEmptyEntries);
            return clients != null && clients.Length > 0 && clients.All(x => int.TryParse(x, out _));
        }

        private bool AcceptJob(JToken item)
        {
            if (ValidJob(item)) return true;
            var id = (item as JObject)?["id"]?.ToString();
            logger.Warning("跳过无效任务 TaskId={TaskId}，请检查 title、client 和 uv", id);
            LogWriteLine($"跳过无效任务[{id}]，请检查 title、client 和 uv");
            return false;
        }

        private async Task ProduceTasksAsync(BlockingCollection<JToken> queue, CancellationToken token)
        {
            if (restoredHandoff != null)
            {
                foreach (var saved in restoredHandoff.Snapshot())
                {
                    if (!AcceptJob(saved) || !RestartHandoff.IsCurrentHour(saved, DateTime.Now)) { restoredHandoff.Complete(saved); continue; }
                    restoredIds.TryAdd((string)saved["__restart_id"], 0);
                    queue.Add(saved, token);
                }
                restoredHandoff.DeleteIfEmpty();
            }
            while (!token.IsCancellationRequested)
            {
                if (applicationstop) return;
                RestartPause pause;
                lock (handoffGate) pause = restartPause;
                if (pause != null)
                {
                    // 只在整批入队后确认暂停。交接超时仍由原生产者继续，避免重新投递。
                    pause.Paused.TrySetResult();
                    await pause.Resume.Task.WaitAsync(token);
                    continue;
                }
                // 拉取前检查，已返回的一批任务照常入队。每次重查前仍处理停止和重启交接。
                if (globalPages.PauseIntake)
                {
                    await Task.Delay(200, token);
                    continue;
                }
                var taskItems = taskApi.ReadBatch();
                if (taskItems != null && taskItems.Count > 0)
                {
                    var receivedAt = DateTime.Now;
                    var valid = taskItems.Where(AcceptJob).ToArray();
                    int repeats = Math.Max(1, setting.Multiple);
                    for (int i = 0; i < repeats; i++)
                    {
                        foreach (var item in valid)
                        {
                            queue.Add(RestartHandoff.Tag(item, receivedAt), token);
                            if (repeats > 1) await Task.Delay(Math.Max(0, setting.MultipleInterval), token);
                        }
                    }
                }
                if (!applicationrestart)
                {
                    using var wait = new SemaphoreSlim(0, 1);
                    lock (handoffGate)
                    {
                        if (restartPause != null) continue;
                        pollWait = wait;
                    }
                    try { await wait.WaitAsync(setting.GetTaskInterval, token); }
                    finally { lock (handoffGate) pollWait = null; }
                }
            }
        }
    }
}
