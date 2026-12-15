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
        private PageActivity globalPages;
        private BrowserStartupGate browserStartupGate = new BrowserStartupGate(0);
        private ConcurrentDictionary<string, ProcessItem> processOfList = new();
        private ConcurrentDictionary<int, Process> ownedProcesses = new ConcurrentDictionary<int, Process>();
        private readonly object processStartGate = new object();
        private volatile bool shuttingDown;
        private const string ManualClearReason = "用户清理进程";

        private bool ShouldContinueAfterExit(ProcessItem client, BlockingCollection<JToken> queue)
        {
            return !applicationstop && !applicationrestart && !shuttingDown && queue == taskOfList &&
                client != null && client.ClientWindowHandle != IntPtr.Zero &&
                (client.ExitReason == null || client.ExitReason == ManualClearReason);
        }

        public void Dispose()
        {
            lock (processStartGate)
            {
                if (shuttingDown) return;
                shuttingDown = true;
                applicationstop = true;
                if (runtimeDiagnostics != null) runtimeDiagnostics.Dispose();
                if (taskManager != null) taskManager.Cancel();
                StopOwnedProcesses();
                if (processOfList != null) foreach (var item in processOfList.Values) FailProcessTasks(item);
                cacheService.Dispose();
                Inbox.Dispose();
                if (taskMetrics != null) taskMetrics.Dispose();
            }
        }
        private void FailProcessTasks(ProcessItem process)
        {
            var count = process.FailAll();
            if (count > 0 && taskMetrics != null) taskMetrics.Interrupted(count);
        }

        private void StopOwnedProcesses()
        {
            var processes = ownedProcesses.Values.ToArray();
            var reason = shuttingDown ? "MainClient 关闭" : applicationrestart ? "主程序计划重启" : taskRunStopping ? "用户停止任务" : ManualClearReason;
            var records = processOfList == null ? new ProcessItem[0] : processOfList.Values.ToArray();
            foreach (var process in processes)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        var record = records.FirstOrDefault(item => item.ProcessId == process.Id);
                        if (record != null) record.MarkExitReason(reason);
                        process.Kill();
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception ex) { logger.Warning(ex, "结束本轮 CefClient 进程失败"); }
                catch (Exception ex) { logger.Warning(ex, "结束本轮 CefClient 进程失败"); }
            }
            var deadline = Stopwatch.StartNew();
            foreach (var process in processes)
            {
                try { if (!process.HasExited && deadline.ElapsedMilliseconds < 5000) process.WaitForExit((int)(5000 - deadline.ElapsedMilliseconds)); }
                catch (Exception ex) { logger.Warning(ex, "等待 CefClient 退出失败"); }
            }
        }

        private Process CreateNewProcess(string filePath, IntPtr hWnd, string clientId, int consumerId)
        {
            try
            {
                ProcessStartInfo processInfo = new ProcessStartInfo();
                processInfo.FileName = filePath;
                processInfo.WorkingDirectory = Path.GetDirectoryName(filePath);
                using (var owner = Process.GetCurrentProcess())
                    processInfo.Arguments = $"hwnd={hWnd} isHiddenMode={setting.IsHiddenMode} clientId={clientId} --consumer-id={consumerId} --owner-pid={owner.Id} --owner-start-ticks={owner.StartTime.ToUniversalTime().Ticks}";
                processInfo.UseShellExecute = false;
                processInfo.CreateNoWindow = true;
                cacheService.ConfigureWorker(processInfo);
                Process process = new Process();
                process.EnableRaisingEvents = true;
                process.StartInfo = processInfo;
                var processesInThisRun = ownedProcesses;
                var clientsInThisRun = processOfList;
                var queue = taskOfList;
                var visible = !setting.IsHiddenMode;
                ProcessItem processRecord;
                clientsInThisRun.TryGetValue(clientId, out processRecord);
                int startedProcessId = 0;
                process.Exited += (a, b) =>
                {
                    var exitedId = Volatile.Read(ref startedProcessId);
                    if (exitedId == 0) { try { exitedId = process.Id; } catch (InvalidOperationException) { } }
                    Process ignored;
                    if (exitedId != 0) processesInThisRun.TryRemove(exitedId, out ignored);
                    int? exitCode = null;
                    try { exitCode = process.ExitCode; } catch (Exception ex) { logger.Debug(ex, "读取 CefClient 退出码失败"); }
                    var reason = processRecord == null ? null : processRecord.ExitReason;
                    logger.Information("CefClient 进程退出 ClientId={ClientId} 进程={ProcessId} 退出码={ExitCode} 结束来源={ExitReason}", clientId, exitedId, exitCode, reason ?? "未记录，可能为自行退出或外部结束");
                    var resume = visible && ShouldContinueAfterExit(processRecord, queue);
                    if (clientsInThisRun.TryRemove(clientId, out var value))
                    {
                        // 先中断投递，再归还名额，避免唤醒正在等待旧进程的下一条任务。
                        if (value.InterruptDispatch() && resume) RequestNextTask(queue);
                        FailProcessTasks(value);
                    }
                    LogWriteLine(resume ? $"CefClient 进程 {exitedId} 已退出，继续下一条任务" : $"CefClient 进程 {exitedId} 已退出");
                };
                lock (processStartGate)
                {
                    if (shuttingDown || applicationstop) { process.Dispose(); return null; }
                    process.Start();
                    var pid = process.Id;
                    if (processRecord != null) processRecord.ProcessId = pid;
                    Volatile.Write(ref startedProcessId, pid);
                    processesInThisRun[pid] = process;
                    // 进程可能在登记前退出；再次检查，避免遗留无效对象。
                    if (process.HasExited) { Process ignored; processesInThisRun.TryRemove(pid, out ignored); }
                    return process;
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "启动 CefClient 失败 ClientId={ClientId} 消费者={ConsumerId}", clientId, consumerId);
            }
            return null;

        }

        private IntPtr selfWndHandle = IntPtr.Zero;
        public async Task ClearAsync()
        {
            // 仅清理本实例及本部署目录中的残留进程，允许其他版本并行运行。
            await Task.Run(() =>
            {
                CommonHelper.ClearErrorMsgDialog("CefClient.exe - 应用程序错误");
                CommonHelper.ClearErrorMsgDialog("CefSharp.BrowserSubprocess.exe - 应用程序错误");
                StopOwnedProcesses();
                CefProcessCleanup.ClearOrphans(AppContext.BaseDirectory);
            });
        }
    }
}
