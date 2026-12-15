using System;
using System.Collections.Generic;
using System.Threading;

namespace MainClient.Common
{
    // 窗口线程只入队；单个后台消费者优先处理任务状态和注册消息。
    internal sealed class CefMessageQueue : IDisposable
    {
        private readonly object gate = new object();
        private readonly Queue<string> critical = new Queue<string>();
        private readonly Queue<string> logs = new Queue<string>();
        private readonly AutoResetEvent ready = new AutoResetEvent(false);
        private readonly Action<string> consume;
        private readonly Action<Exception> error;
        private readonly int criticalLimit, logLimit;
        private readonly long byteLimit;
        private long criticalBytes, logBytes;
        private bool accepting = true;
        private readonly Thread worker;

        public CefMessageQueue(Action<string> consume, Action<Exception> error, int criticalLimit, int logLimit, long byteLimit)
        {
            if (consume == null || error == null || criticalLimit < 1 || logLimit < 1 || byteLimit < 1) throw new ArgumentException("Invalid queue configuration");
            this.consume = consume; this.error = error; this.criticalLimit = criticalLimit; this.logLimit = logLimit; this.byteLimit = byteLimit;
            worker = new Thread(Run) { IsBackground = true, Name = "CefClient message consumer" };
            worker.Start();
        }
        public bool TryEnqueue(string message, bool isLog)
        {
            if (string.IsNullOrEmpty(message)) return false;
            long bytes = (long)message.Length * sizeof(char);
            lock (gate)
            {
                var queue = isLog ? logs : critical;
                var currentBytes = isLog ? logBytes : criticalBytes;
                if (!accepting || queue.Count >= (isLog ? logLimit : criticalLimit) || currentBytes + bytes > byteLimit) return false;
                queue.Enqueue(message);
                if (isLog) logBytes += bytes; else criticalBytes += bytes;
                ready.Set();
                return true;
            }
        }
        public void GetCounts(out int criticalCount, out int logCount)
        {
            lock (gate) { criticalCount = critical.Count; logCount = logs.Count; }
        }
        private void Run()
        {
            while (true)
            {
                string message = null;
                lock (gate)
                {
                    if (!accepting) return;
                    if (critical.Count > 0) { message = critical.Dequeue(); criticalBytes -= (long)message.Length * sizeof(char); }
                    else if (logs.Count > 0) { message = logs.Dequeue(); logBytes -= (long)message.Length * sizeof(char); }
                }
                if (message == null) { ready.WaitOne(); continue; }
                try { consume(message); } catch (Exception ex) { try { error(ex); } catch { } }
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (!accepting) return;
                accepting = false;
                critical.Clear(); logs.Clear(); criticalBytes = logBytes = 0;
                ready.Set();
            }
            if (Thread.CurrentThread != worker && worker.Join(2000)) ready.Dispose();
        }
    }
}
