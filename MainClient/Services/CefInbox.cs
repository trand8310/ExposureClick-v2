using System;
using System.Threading;
using MainClient.Common;
using SharedCommunication;

namespace MainClient.Services
{
    internal sealed class CefInbox : IDisposable
    {
        private readonly CefMessageQueue queue;
        private int dropped;

        public CefInbox(Action<string> resolve)
        {
            var criticalCapacity = RuntimeOptions.Read("CefCriticalMessageQueueCapacity", 4096, 1000000);
            var logCapacity = RuntimeOptions.Read("CefLogMessageQueueCapacity", 8192, 1000000);
            var memoryMB = RuntimeOptions.Read("CefMessageQueueMemoryMB", 32, 1024);
            queue = new CefMessageQueue(resolve, ex => Serilog.Log.Warning(ex, "处理 CefClient 消息失败"),
                criticalCapacity, logCapacity, (long)memoryMB * 1024 * 1024);
        }

        public int Dropped => Volatile.Read(ref dropped);
        public void GetCounts(out int critical, out int logs) => queue.GetCounts(out critical, out logs);

        // 在窗口消息返回前复制载荷。只在队列接受消息后确认，业务处理留给后台线程。
        public bool Receive(IntPtr address)
        {
            if (!CopyDataMessage.TryRead(address, out var payload, out var type)) return false;
            bool isLog = type == CopyDataMessage.LogMessage;
            if (queue.TryEnqueue(payload, isLog)) return true;
            if (isLog && (Interlocked.Increment(ref dropped) & 1023) == 1)
                Serilog.Log.Warning("CefClient 消息日志队列已满，累计丢弃 {Count} 条日志", Dropped);
            return false;
        }

        public void Dispose() => queue.Dispose();
    }
}
