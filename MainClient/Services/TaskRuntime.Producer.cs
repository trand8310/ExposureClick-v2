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

        private async Task ProduceTasksAsync(BlockingCollection<JToken> queue, CancellationToken token)
        {
            try
            {
                if (restoredHandoff != null)
                {
                    foreach (var saved in restoredHandoff.Snapshot())
                    {
                        if (!RestartHandoff.IsCurrentHour(saved, DateTime.Now)) { restoredHandoff.Complete(saved); continue; }
                        restoredIds.TryAdd((string)saved["__restart_id"], 0);
                        queue.Add(saved, token);
                    }
                    restoredHandoff.DeleteIfEmpty();
                }
                while (!token.IsCancellationRequested)
                {
                    if (applicationstop || applicationrestart)
                    {
                        LogWriteLine("停止获取任务");
                        break;
                    }
                    var taskItems = taskApi.ReadBatch();
                    if (taskItems != null && taskItems.Count > 0)
                    {
                        try
                        {
                            var receivedAt = DateTime.Now;
                            if (setting.Multiple > 1)
                            {
                                for (int i = 0; i < setting.Multiple; i++)
                                {
                                    if (token.IsCancellationRequested) break;
                                    foreach (var task in taskItems)
                                    {
                                        if (token.IsCancellationRequested) break;
                                        queue.Add(RestartHandoff.Tag(task, receivedAt), token);
                                        await Task.Delay(setting.MultipleInterval, token);
                                    }
                                }
                            }
                            else
                            {
                                foreach (var task in taskItems)
                                {
                                    queue.Add(RestartHandoff.Tag(task, receivedAt), token);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(ex.Message);
                        }
                    }
                    if (!applicationrestart)
                    {
                        using var wait = new SemaphoreSlim(0, 1);
                        lock (handoffGate) pollWait = wait;
                        try { await wait.WaitAsync(setting.GetTaskInterval, token); }
                        finally { lock (handoffGate) pollWait = null; }
                    }
                }
            }
            finally { producerFinished.TrySetResult(true); }
        }
    }
}
