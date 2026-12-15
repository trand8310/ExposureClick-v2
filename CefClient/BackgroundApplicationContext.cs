using CefClient.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharedCommunication;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CefClient
{
    // Message-only HWND keeps the existing WM_COPYDATA protocol without a MainForm.
    internal sealed class BackgroundApplicationContext : ApplicationContext
    {
        private readonly IntPtr mainWindow;
        private readonly string clientId;
        private readonly string jobError;
        private readonly BrowserSessionManager sessions = new BrowserSessionManager();
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private readonly SynchronizationContext ui;
        private readonly MessageWindow window;
        private readonly CefLogSender logSender;
        private readonly object statusGate = new object();
        private readonly Dictionary<string, Queue<StatusMessage>> statusQueues = new Dictionary<string, Queue<StatusMessage>>();
        private sealed class StatusMessage
        {
            public string Payload, Status, Error;
        }

        public BackgroundApplicationContext(IntPtr mainWindow, string clientId, string jobError)
        {
            this.mainWindow = mainWindow;
            logSender = new CefLogSender(mainWindow);
            this.clientId = clientId;
            this.jobError = jobError;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            window = new MessageWindow(OnMessage);
            sessions.Status += SendStatus;
            sessions.Log += SendLog;
            ui.Post(_ => Register(), null);
        }
        private void Register()
        {
            string payload;
            using (var process = Process.GetCurrentProcess())
                payload = JsonConvert.SerializeObject(new { Msg = "REG", WindowHandle = window.Handle.ToInt64(), ClientId = clientId, JobError = jobError, ProcessId = process.Id, ProcessPath = process.MainModule.FileName, PvProtocol = 1 });
            var token = stopping.Token;
            Task.Run(async () =>
            {
                int failures = 0;
                while (!token.IsCancellationRequested)
                {
                    var result = CopyDataMessage.SendDetailed(mainWindow, payload);
                    if (result.Status == CopyDataSendStatus.Delivered) return;
                    failures++;
                    if (failures == 1 || failures % 60 == 0) SendLog($"注册回传失败 ClientId={clientId} 结果={result.Status} Win32错误={result.Win32Error} 次数={failures}");
                    try { await Task.Delay(500, token); } catch (OperationCanceledException) { break; }
                }
            });
        }
        private void OnMessage(string payload)
        {
            var receivedTicks = Stopwatch.GetTimestamp();
            // Return from WM_COPYDATA promptly; browser creation runs later on the UI loop.
            ui.Post(_ =>
            {
                try
                {
                    var message = JObject.Parse(payload);
                    switch ((string)message["Msg"])
                    {
                        case "LOAD": sessions.Start((string)message["TaskId"], message["Data"] as JObject, false, receivedTicks, (long?)message["SentAtTicks"] ?? 0, (long?)message["ClockFrequency"] ?? 0); break;
                        case "CANCEL_GROUP": sessions.CancelProxyGroup((string)message["GroupId"], "主进程通知代理失效"); break;
                        case "END_GROUP": sessions.EndProxyGroup((string)message["GroupId"]); break;
                        case "STOP": ExitThread(); break;
                    }
                }
                catch (Exception ex) { SendLog("处理主进程消息失败: " + ex.Message); }
            }, null);
        }
        private void Send(string payload) { CopyDataMessage.Send(mainWindow, payload); }
        private void SendLog(string message)
        {
            var payload = JsonConvert.SerializeObject(new { ClientId = clientId, Msg = "OnTaskLogHandler", Data = new { Message = message } });
            logSender.Enqueue(payload);
        }
        private void SendStatus(string taskId, string status, string error, BrowserStartupTiming timing, bool windowClosed)
        {
            if (string.IsNullOrEmpty(taskId) || stopping.IsCancellationRequested) return;
            var transmittedError = error != null && error.Length > 8192 ? error.Substring(0, 8192) : error;
            var item = new StatusMessage
            {
                Status = status,
                Error = error,
                Payload = JsonConvert.SerializeObject(new { Msg = "TASK_STATUS", ClientId = clientId, TaskId = taskId, Status = status, Error = transmittedError, Timing = timing, WindowClosed = windowClosed })
            };
            Queue<StatusMessage> queue;
            bool startWorker = false;
            lock (statusGate)
            {
                if (stopping.IsCancellationRequested) return;
                if (!statusQueues.TryGetValue(taskId, out queue))
                {
                    statusQueues.Add(taskId, queue = new Queue<StatusMessage>());
                    startWorker = true;
                }
                queue.Enqueue(item);
            }
            // 每个任务最多一个发送流程；不同任务互不阻塞，同一任务保持状态顺序。
            if (startWorker) Task.Run(() => SendStatusesAsync(taskId, queue, stopping.Token));
        }
        private async Task SendStatusesAsync(string taskId, Queue<StatusMessage> queue, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                StatusMessage item;
                lock (statusGate)
                {
                    if (queue.Count == 0)
                    {
                        statusQueues.Remove(taskId);
                        return;
                    }
                    item = queue.Peek();
                }
                int failures = 0;
                while (!token.IsCancellationRequested)
                {
                    CopyDataSendResult result;
                    try { result = CopyDataMessage.SendDetailed(mainWindow, item.Payload); }
                    catch (Exception ex) { SendLog($"任务状态发送异常 TaskId={taskId} Status={item.Status} 错误={ex.Message}"); break; }
                    if (result.Status == CopyDataSendStatus.Delivered) break;
                    failures++;
                    if (failures == 1 || failures % 30 == 0)
                        SendLog($"任务状态回传失败 TaskId={taskId} Status={item.Status} 结果={result.Status} Win32错误={result.Win32Error} 次数={failures}");
                    try { await Task.Delay(1000, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
                lock (statusGate) { if (queue.Count > 0) queue.Dequeue(); }
            }
        }
        protected override void ExitThreadCore()
        {
            sessions.CloseAll();
            stopping.Cancel();
            logSender.Dispose();
            window.DestroyHandle();
            base.ExitThreadCore();
        }
        private sealed class MessageWindow : NativeWindow
        {
            private readonly Action<string> received;
            public MessageWindow(Action<string> received)
            {
                this.received = received;
                CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "CefClient IPC" });
            }
            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x004A)
                {
                    string payload;
                    if (CopyDataMessage.TryRead(message.LParam, out payload)) { received(payload); message.Result = (IntPtr)1; }
                    return;
                }
                base.WndProc(ref message);
            }
        }
    }
}
