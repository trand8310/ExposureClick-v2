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
using System.Net.Http;

namespace MainClient.Services
{
    internal sealed partial class TaskRuntime : IDisposable
    {
        private readonly AppSetting setting;
        private readonly RunLog log;
        private readonly ProxyProvider proxyProvider;
        private readonly TaskApiService taskApi;
        private readonly NotificationService notifications;
        private Action<Action> post;
        public CefInbox Inbox { get; }
        public event Action RestartRequested;
        public bool IsRunning => taskRunActive;
        public bool IsRestarting => applicationrestart;

        private TaskManager<JToken> taskManager;
        private readonly DevHelper _devHelper;
        private readonly ProxyTester _proxyTester;
        private static readonly Serilog.ILogger logger = Serilog.Log.ForContext<TaskRuntime>();
        /// <summary>
        /// 标记应用程序是否重启
        /// </summary>
        private volatile bool applicationrestart = false;
        private volatile bool applicationstop = false;
        /// <summary>
        /// 已提交的 UV 任务数量。
        /// </summary>
        private int TotalUVCount = 0;
        private long totalReadyUv;
        private long totalPageViews;
        private int pvProtocolWarnings, pvMessagesReceived, pvMessagesIgnored;
        private Stopwatch sw = new Stopwatch();
        private readonly List<Task> runTasks = new List<Task>();
        private bool taskRunActive;
        private bool taskRunStopping;
        // 手动停止时，已提交的页面可以继续运行到宽限期结束。
        private Task manualStopGrace;
        private void TrackRunTask(Task task, string name)
        {
            runTasks.Add(task);
            var owner = taskManager;
            task.ContinueWith(t =>
            {
                logger.Error(t.Exception, "后台任务 {TaskName} 异常结束", name);
                if (shuttingDown) return;
                post(async () =>
                {
                    if (owner != taskManager || shuttingDown || taskRunStopping) return;
                    LogWriteLine($"{name}异常结束，正在停止本轮任务，请检查日志");
                    try { await StopAsync(); }
                    catch (Exception ex) { logger.Error(ex, "后台故障后停止任务失败"); }
                });
            },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        private RuntimeDiagnostics runtimeDiagnostics;
        private TaskThroughputMetrics taskMetrics;
        private BlockingCollection<JToken> taskOfList = null;
        private readonly object handoffGate = new object();
        private bool handoffPaused;
        private int activeJobs;
        private RestartPause restartPause;
        private RestartHandoff restoredHandoff;
        private readonly ConcurrentDictionary<string, byte> restoredIds = new ConcurrentDictionary<string, byte>();
        private string restartHandoffToken;

        public TaskRuntime(AppSetting setting, RunLog log, ProxyProvider proxyProvider, TaskApiService taskApi,
            NotificationService notifications, IHttpClientFactory httpClientFactory, ProxyTester proxyTester)
        {
            this.setting = setting;
            this.log = log;
            this.proxyProvider = proxyProvider;
            this.taskApi = taskApi;
            this.notifications = notifications;
            _proxyTester = proxyTester;
            _devHelper = new DevHelper(setting, httpClientFactory);
            Inbox = new CefInbox(ResolveMessage);
            bool throughputEnabled;
            if (!bool.TryParse(System.Configuration.ConfigurationManager.AppSettings["TaskThroughputMetricsEnabled"], out throughputEnabled)) throughputEnabled = true;
            if (throughputEnabled)
            {
                var seconds = RuntimeOptions.Read("TaskThroughputMetricsIntervalSeconds", 60, 3600);
                taskMetrics = new TaskThroughputMetrics(logger, TimeSpan.FromSeconds(seconds));
            }
            userAgentsLoaded = LoadUserAgentDataAsync();
        }

        // 主窗口初始化和 DPI 变化时更新，后台工作者只读取缓存。
        private double scaleFactor = 1.0;
        internal void UpdateScaleFactor(double value) => Volatile.Write(ref scaleFactor, value);

        public void Attach(IntPtr handle, Action<Action> postToOwner, string handoff)
        {
            selfWndHandle = handle;
            UpdateScaleFactor(DpiHelper.GetScaleFactor(handle));
            post = postToOwner;
            restartHandoffToken = handoff;
            bool diagnosticsEnabled;
            if (!bool.TryParse(System.Configuration.ConfigurationManager.AppSettings["RuntimeDiagnosticsEnabled"], out diagnosticsEnabled)) diagnosticsEnabled = true;
            if (diagnosticsEnabled)
            {
                int interval = RuntimeOptions.Read("RuntimeDiagnosticsIntervalSeconds", 30, 3600);
                if (interval < 5) interval = 5;
                int maxGpu;
                if (!int.TryParse(System.Configuration.ConfigurationManager.AppSettings["RuntimeDiagnosticsMaxGpuCounters"], out maxGpu) || maxGpu < 0 || maxGpu > 256) maxGpu = 0;
                int maxProcesses = RuntimeOptions.Read("RuntimeDiagnosticsMaxProcesses", 96, 10000);
                int maxSampleMs = RuntimeOptions.Read("RuntimeDiagnosticsMaxSampleMs", 2000, 60000);
                runtimeDiagnostics = new RuntimeDiagnostics(ReadDiagnosticCounts, post, logger, TimeSpan.FromSeconds(interval), maxGpu, maxProcesses, maxSampleMs);
            }
        }

        public (int Submitted, long Uv, long Pv, int Minutes, int Processes) Statistics =>
            (Volatile.Read(ref TotalUVCount), Interlocked.Read(ref totalReadyUv), Interlocked.Read(ref totalPageViews),
                (int)sw.Elapsed.TotalMinutes, processOfList.Count);

        private void LogWriteLine(string message) { if (!shuttingDown) log.Write(message); }
        private void LogInfo(string message) => LogWriteLine("[详细] " + message);

        private DiagnosticCounts ReadDiagnosticCounts()
        {
            var processes = processOfList;
            int critical, logCount;
            Inbox.GetCounts(out critical, out logCount);
            return new DiagnosticCounts
            {
                CefProcessIds = ownedProcesses.Keys.ToArray(),
                BrowserStartsActive = browserStartupGate.Active,
                BrowserStartsWaiting = browserStartupGate.Waiting,
                BrowserStartsLimit = browserStartupGate.Limit,
                ActivePages = processes == null ? 0 : processes.Values.Sum(item => item.Pending.Count),
                CriticalQueue = critical,
                LogQueue = logCount,
                UiQueue = log.Pending,
                DroppedLogs = Inbox.Dropped,
                DroppedUiLogs = log.Dropped
            };
        }

        private readonly Task userAgentsLoaded;
        private Dictionary<int, List<string>> ua_dic = new Dictionary<int, List<string>>();
        private Task LoadUserAgentDataAsync()
        {
            return Task.Run(() =>
            {
                for (int uaIndex = 1; uaIndex < 10; uaIndex++)
                {
                    var filePath = Path.Combine(AppContext.BaseDirectory, "Data", $"ua_{uaIndex}.txt");
                    if (System.IO.File.Exists(filePath))
                    {
                        var values = System.IO.File.ReadAllLines(filePath).ToList();
                        ua_dic.Add(uaIndex, values);
                    }
                }
            });
        }
        /// <summary>
        /// 获取有效的UserAgent
        /// </summary>
        /// <param name="uaIndex"></param>
        /// <returns></returns>
        private string GetUserAgent(int uaIndex)
        {
            //1:ANDROID
            //2: 移动安桌微信
            //3:移动IPAD
            //4:移动Iphone
            //5:PC火狐
            //6:PCIE
            //7:PC谷歌
            //8:PC苹果
            //9:移动苹果微信
            List<string> values;
            if (ua_dic.TryGetValue(uaIndex, out values))
            {
                return values[new Random().Next(0, values.Count() - 1)];
            }
            values = ua_dic[new Random().Next(1, ua_dic.Count())];
            return values[new Random().Next(0, values.Count() - 1)];
        }

        public async Task StopAsync()
        {
            if (!taskRunActive || taskRunStopping) return;
            applicationrestart = false;
            applicationstop = true;
            taskRunStopping = true;
            var grace = Task.Delay(TimeSpan.FromSeconds(5));
            Volatile.Write(ref manualStopGrace, grace);
            taskManager.Cancel();
            sw.Stop();
            try
            {
                await grace;
                await Task.Run((Action)StopOwnedProcesses);
                try { await Task.WhenAll(runTasks.ToArray()); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { logger.Error(ex, "停止任务时后台任务发生异常"); }
                await Task.Run((Action)StopOwnedProcesses);
            }
            finally
            {
                foreach (var item in processOfList.Values) FailProcessTasks(item);
                processOfList.Clear();
                foreach (var process in ownedProcesses.Values) process.Dispose();
                runTasks.Clear();
                taskManager.Dispose();
                taskManager = null;
                Volatile.Write(ref manualStopGrace, null);
                taskOfList = null;
                taskRunActive = false;
                taskRunStopping = false;
            }
        }

        public async Task StartAsync()
        {
            if (shuttingDown || taskRunActive || taskRunStopping) return;
            if (selfWndHandle == IntPtr.Zero) throw new InvalidOperationException("主窗口尚未就绪");
            taskRunStopping = true;
            try
            {
                await userAgentsLoaded;
                await Task.Run(() => CefProcessCleanup.ClearOrphans(AppContext.BaseDirectory));
            }
            finally { taskRunStopping = false; }
            if (shuttingDown) return;

            // 高级设置通过替换配置文件保存。只在新一轮开始前刷新，避免运行中的工作者混用两套参数。
            System.Configuration.ConfigurationManager.RefreshSection("appSettings");
            applicationrestart = false;
            applicationstop = false;

            Interlocked.Exchange(ref TotalUVCount, 0);
            Interlocked.Exchange(ref totalReadyUv, 0);
            Interlocked.Exchange(ref totalPageViews, 0);
            Interlocked.Exchange(ref pvProtocolWarnings, 0);
            Interlocked.Exchange(ref pvMessagesReceived, 0);
            Interlocked.Exchange(ref pvMessagesIgnored, 0);

            handoffPaused = false;
            activeJobs = 0;
            restartPause = null;
            restoredIds.Clear();
            restoredHandoff = null;
            if (!string.IsNullOrEmpty(restartHandoffToken))
            {
                try { restoredHandoff = RestartHandoff.Load(restartHandoffToken); }
                catch (Exception ex) { logger.Error(ex, "无法加载自动重启交接文件，停止启动以避免丢失任务"); throw; }
                restartHandoffToken = null;
            }
            // 每个消费者会提前创建独立的 CEF 进程，避免为等待全局名额的任务预建大量空进程。
            var globalLimit = RuntimeOptions.Read("CefMaxActivePages", 20, 10000);
            taskManager = new TaskManager<JToken>(
                new TaskManagerOptions { QueueCapacity = setting.Multiple > 1 ? 3 + setting.Multiple : 3, ConsumerCount = Math.Min(setting.MaxParallel, globalLimit) },
                ProduceTasksAsync, ConsumeTasksAsync,
                (name, error) => logger.Error(error, "后台任务 {TaskName} 异常结束", name));
            taskOfList = taskManager.Queue;

            processOfList = new System.Collections.Concurrent.ConcurrentDictionary<string, ProcessItem>();
            this.ownedProcesses = new ConcurrentDictionary<int, Process>();
            int maxBrowserStarts;
            if (!int.TryParse(System.Configuration.ConfigurationManager.AppSettings["CefMaxConcurrentBrowserStarts"], out maxBrowserStarts) || maxBrowserStarts < 0 || maxBrowserStarts > 10000) maxBrowserStarts = 4;
            browserStartupGate = new BrowserStartupGate(maxBrowserStarts);
            globalPageSlots = new SemaphoreSlim(globalLimit, globalLimit);
            sw.Reset();
            sw.Start();
            runTasks.Clear();
            taskRunActive = true;

            taskManager.Start();
            TrackRunTask(taskManager.Completion, "任务管理器");
            StartWatchdog();
        }
    }
}
