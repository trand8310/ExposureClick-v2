using SharedCommunication;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace CefClient.Common
{
    // 普通日志允许在拥塞时丢弃，避免每条日志创建线程池任务或无限累积。
    internal sealed class CefLogSender : IDisposable
    {
        private const int MaxCount = 2048;
        private const long MaxBytes = 8L * 1024 * 1024;
        private readonly IntPtr target;
        private readonly object gate = new object();
        private readonly Queue<string> messages = new Queue<string>();
        private readonly AutoResetEvent available = new AutoResetEvent(false);
        private readonly Thread worker;
        private long bytes;
        private int dropped, reportedDropped;
        private bool running = true;
        public CefLogSender(IntPtr target)
        {
            this.target = target;
            worker = new Thread(Run) { IsBackground = true, Name = "CefClient log sender" };
            worker.Start();
        }
        public void Enqueue(string payload)
        {
            lock (gate)
            {
                long size = (long)payload.Length * sizeof(char);
                if (!running) return;
                if (messages.Count >= MaxCount || bytes + size > MaxBytes)
                {
                    if ((++dropped & 1023) == 1) Trace.TraceWarning("CefClient 发送日志队列已满，累计丢弃 {0} 条", dropped);
                    return;
                }
                messages.Enqueue(payload);
                bytes += size;
                available.Set();
            }
        }
        private void Run()
        {
            while (true)
            {
                string payload = null;
                int lost;
                lock (gate)
                {
                    if (!running) return;
                    lost = dropped - reportedDropped;
                    reportedDropped = dropped;
                    if (messages.Count > 0) { payload = messages.Dequeue(); bytes -= (long)payload.Length * sizeof(char); }
                }
                if (lost > 0) Trace.TraceWarning("普通日志发送队列溢出，本次丢弃={0} 累计丢弃={1}", lost, reportedDropped);
                if (payload == null) { available.WaitOne(); continue; }
                try
                {
                    var result = CopyDataMessage.SendDetailed(target, payload, messageType: CopyDataMessage.LogMessage);
                    if (result.Status != CopyDataSendStatus.Delivered) Trace.TraceWarning("普通日志回传失败 结果={0} Win32错误={1}", result.Status, result.Win32Error);
                }
                catch (Exception ex) { Trace.TraceWarning("普通日志回传异常: " + ex.Message); }
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (!running) return;
                running = false;
                messages.Clear(); bytes = 0;
                available.Set();
            }
            if (worker.Join(100)) available.Dispose();
        }
    }
}
