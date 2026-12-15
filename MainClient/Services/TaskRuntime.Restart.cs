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
        private sealed class RestartPause
        {
            internal readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private void StartWatchdog() => TrackRunTask(Task.Run(() => WatchRunAsync(taskManager.Token)), "守护任务");

        private async Task WatchRunAsync(CancellationToken token)
        {
            using var process = Process.GetCurrentProcess();
            var interval = setting.MainResetInterval * 60 + Random.Shared.Next(-30, 30);
            var nextAttempt = process.StartTime.AddSeconds(interval);
            while (!token.IsCancellationRequested && !applicationstop)
            {
                if (setting.MainResetInterval > 0 && DateTime.Now >= nextAttempt)
                {
                    if (await TryRestartAsync(token)) return;
                    nextAttempt = DateTime.Now.AddMinutes(1);
                }
                CommonHelper.ClearErrorMsgDialog("CefClient.exe - 应用程序错误");
                CommonHelper.ClearErrorMsgDialog("CefSharp.BrowserSubprocess.exe - 应用程序错误");
                await Task.Delay(1000, token);
            }
        }

        private async Task<bool> TryRestartAsync(CancellationToken token)
        {
            var grace = TimeSpan.FromSeconds(RuntimeOptions.Read("MainRestartGraceSeconds", 120, 86400));
            var pause = new RestartPause();
            lock (handoffGate)
            {
                token.ThrowIfCancellationRequested();
                applicationrestart = true;
                restartPause = pause;
                pollWait?.Release();
                pollWait = null;
            }
            LogWriteLine("准备重启，等待当前批次入队");
            using var alerts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var watchdogToken = alerts.Token;
            bool restarting = false;
            string phase = "生产者暂停";
            try
            {
                int detected_lock = 0;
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

                await pause.Paused.Task.WaitAsync(grace, token);
                lock (handoffGate) handoffPaused = true;

                phase = "已领取任务和页面结束";
                var draining = Stopwatch.StartNew();
                while (Volatile.Read(ref activeJobs) > 0 || processOfList.Values.Any(x => !x.Pending.IsEmpty))
                {
                    if (draining.Elapsed >= grace) throw new TimeoutException();
                    await Task.Delay(200, token);
                }
                token.ThrowIfCancellationRequested();
                var handoffToken = Guid.NewGuid().ToString("N");
                var handoff = RestartHandoff.Create(handoffToken, taskOfList.ToArray());
                logger.Information("自动重启交接已保存，队列任务={Count}", taskOfList.Count);
                StopOwnedProcesses();
                var launched = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                post(() =>
                {
                    if (applicationstop || token.IsCancellationRequested || !applicationrestart)
                    {
                        launched.TrySetResult(false);
                        return;
                    }
                    try
                    {
                        using var next = Process.Start(new ProcessStartInfo(ClientPaths.ExecutablePath, "restart handoff=" + handoffToken)
                        {
                            WorkingDirectory = AppContext.BaseDirectory
                        });
                        if (next == null) throw new InvalidOperationException("无法启动新实例");
                        launched.TrySetResult(true);
                        RestartRequested?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        logger.Error(ex, "启动新实例失败");
                        launched.TrySetResult(false);
                    }
                });
                restarting = await launched.Task.WaitAsync(token);
                if (!restarting) handoff.Discard();
                return restarting;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (TimeoutException)
            {
                logger.Warning("自动重启等待{Phase}超过 {Grace} 秒，恢复原队列", phase, grace.TotalSeconds);
                LogWriteLine($"重启等待{phase}超时，继续运行，一分钟后再试");
                return false;
            }
            catch (Exception ex)
            {
                logger.Error(ex, "自动重启失败，恢复原队列");
                LogWriteLine("自动重启失败，继续运行，一分钟后再试");
                return false;
            }
            finally
            {
                alerts.Cancel();
                if (!restarting)
                {
                    lock (handoffGate)
                    {
                        handoffPaused = false;
                        restartPause = null;
                        applicationrestart = false;
                        pause.Resume.TrySetResult();
                    }
                }
            }
        }
    }
}
