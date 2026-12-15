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

namespace MainClient.Services
{
    internal sealed partial class TaskRuntime
    {
        private void StartWatchdog()
        {
            int detected_lock = 0;
            var watchdogToken = taskManager.Token;

            var defends = Task.Factory.StartNew(async () =>
            {
                int appRandomSeek = setting.MainResetInterval * 60 + new Random(Guid.NewGuid().GetHashCode()).Next(-30, 30);
                while (!watchdogToken.IsCancellationRequested && !applicationstop)
                {
                    using var process = Process.GetCurrentProcess();
                    var totalSeconds = (int)(((TimeSpan)(System.DateTime.Now - process.StartTime)).TotalSeconds);
                    if (setting.MainResetInterval > 0 && totalSeconds > appRandomSeek)
                    {
                        applicationrestart = true;
                        LogWriteLine("将重启应用程序");
                        detected_lock = 1;
                        break;
                    }
                    CommonHelper.ClearErrorMsgDialog("CefClient.exe - 应用程序错误");
                    CommonHelper.ClearErrorMsgDialog("CefSharp.BrowserSubprocess.exe - 应用程序错误");
                    await Task.Delay(1000, watchdogToken);
                }

                // A user stop is not an automatic restart. Exit the watchdog
                // instead of spinning on the cancelled token or restarting.
                if (watchdogToken.IsCancellationRequested || applicationstop || !applicationrestart)
                    return;

                if (setting.SendSms)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            while (!watchdogToken.IsCancellationRequested)
                            {
                                detected_lock++;
                                await Task.Delay(1000, watchdogToken);
                                if (detected_lock > setting.SendSmsTimeout * 60)
                                {
                                    detected_lock = 1;
                                    notifications.SendSms(setting.SmsName, setting.SmsPhone);
                                    LogWriteLine("检测到超时,发送短信");
                                    await Task.Delay(TimeSpan.FromMinutes(30), watchdogToken);
                                }
                            }
                        }
                        catch (OperationCanceledException) { }
                    });
                }

                // 生产者可能已取到一整批任务且被有界队列阻塞；保持消费者运行直到整批入队。
                await producerFinished.Task;
                string handoffToken = Guid.NewGuid().ToString("N");
                RestartHandoff handoff;
                try
                {
                    lock (handoffGate)
                    {
                        handoff = RestartHandoff.Create(handoffToken, taskOfList.ToArray());
                        handoffPaused = true;
                    }
                }
                catch (Exception ex)
                {
                    logger.Error(ex, "保存自动重启交接失败，取消本次重启并恢复获取任务");
                    applicationrestart = false;
                    producerFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var resumedProducer = Task.Run(() => ProduceTasksAsync(taskOfList, watchdogToken));
                    _ = resumedProducer.ContinueWith(t => logger.Error(t.Exception, "恢复任务生产者失败"), TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
                logger.Information("自动重启交接已保存，等待已领取任务及页面结束，队列任务={Count}", taskOfList.Count);
                while (Volatile.Read(ref activeJobs) > 0 || processOfList.Values.Any(x => !x.Pending.IsEmpty))
                    await Task.Delay(200, watchdogToken);
                if (applicationstop || watchdogToken.IsCancellationRequested) return;
                StopOwnedProcesses();
                processOfList.Clear();
                post(() =>
                {
                    if (applicationstop || watchdogToken.IsCancellationRequested || !applicationrestart) return;
                    try
                    {
                        using var next = Process.Start(new ProcessStartInfo(ClientPaths.ExecutablePath, "restart handoff=" + handoffToken)
                        {
                            WorkingDirectory = AppContext.BaseDirectory
                        });
                        if (next == null) throw new InvalidOperationException("无法启动新实例");
                        RestartRequested?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        logger.Error(ex, "启动新实例失败，交接文件已保留");
                        LogWriteLine("重启失败，停止后重新开始可恢复交接任务");
                        restartHandoffToken = handoffToken;
                        applicationrestart = false;
                    }
                });
            }, watchdogToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            TrackRunTask(defends, "守护任务");
        }
    }
}
